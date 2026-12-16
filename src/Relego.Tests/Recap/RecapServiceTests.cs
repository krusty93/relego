using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Relego.Server.Data;
using Relego.Server.Infrastructure.Database;
using Relego.Server.Models;
using Relego.Server.Services;

namespace Relego.Tests.Recap;

public sealed class RecapServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly RecapRepository _recapRepository;
    private readonly UserRepository _userRepository;
    private readonly SettingsRepository _settingsRepository;
    private readonly HighlightSelectionService _selectionService;
    private readonly FakeMailDeliveryService _fakeMailService;
    private readonly RecapService _sut;
    private int _userId;

    private static readonly DateTimeOffset ScheduledFor = new(2026, 4, 15, 18, 0, 0, TimeSpan.Zero);

    static RecapServiceTests()
    {
        SqlMapper.AddTypeHandler(new DateTimeOffsetTypeHandler());
    }

    public RecapServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        _recapRepository = new RecapRepository(_connection);
        _userRepository = new UserRepository(_connection);
        _settingsRepository = new SettingsRepository(_connection);
        _selectionService = new HighlightSelectionService(_recapRepository, new AnnotationContextService(_connection));
        _fakeMailService = new FakeMailDeliveryService();

        _sut = new RecapService(
            _selectionService,
            _fakeMailService,
            _recapRepository,
            _userRepository,
            _settingsRepository,
            new AnnotationContextService(_connection),
            NullLogger<RecapService>.Instance);
    }

    public async Task InitializeAsync()
    {
        await new SchemaBootstrap().ApplyAsync(_connection);
        _userId = await _userRepository.EnsureUserAsync();
        await _connection.ExecuteAsync(
            "UPDATE users SET kindle_email = @Email WHERE id = @Id",
            new { Email = "test@kindle.com", Id = _userId });
        await _settingsRepository.UpsertAsync(new Settings { UserId = _userId, Count = 3 });
    }

    public Task DisposeAsync()
    {
        _connection.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ExecuteAsync_ImmediateSuccess_UpdatesJobAndHighlights()
    {
        await SeedHighlightsAsync(3);

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        Assert.Equal(1, _fakeMailService.SendCount);

        var job = await _recapRepository.GetJobBySlotAsync(_userId, ScheduledFor);
        Assert.NotNull(job);
        Assert.Equal("delivered", job.Status);
        Assert.Equal(1, job.AttemptCount);

        var highlights = await GetHighlightsAsync();
        Assert.All(highlights, h => Assert.Equal(1, h.DeliveryCount));
    }

    [Fact]
    public async Task ExecuteAsync_ChapterMarkers_TitleSectionsWithoutTakingDeliverySlots()
    {
        await SeedHighlightsAsync(4);
        await _settingsRepository.UpsertAsync(new Settings { UserId = _userId, Count = 4 });
        await _connection.ExecuteAsync(
            """
            UPDATE users SET delivery_email = 'reader@example.test' WHERE id = @UserId;
            UPDATE highlights
            SET source_position = CASE text
                WHEN 'Highlight 1' THEN 'Location 40'
                WHEN 'Highlight 2' THEN 'Location 5'
                WHEN 'Highlight 3' THEN 'Location 30'
                ELSE 'Location 60' END,
                weight = CASE text WHEN 'Highlight 4' THEN 5 WHEN 'Highlight 1' THEN 4 ELSE 1 END
            WHERE user_id = @UserId;

            INSERT INTO highlights (user_id, book_id, text, weight, excluded, delivery_count,
                                    source_position, heading_level, last_seen, created_at)
            SELECT @UserId, id, 'Part II & After', 5, 0, 0, 'Location 10', 1, NULL, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId
            UNION ALL
            SELECT @UserId, id, 'The <Foundation>', 5, 1, 7, 'Location 20', 2, '2026-04-01T00:00:00Z', CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId
            UNION ALL
            SELECT @UserId, id, 'Part III', 5, 0, 0, 'Location 50', 1, NULL, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId
            UNION ALL
            SELECT @UserId, id, 'An empty section', 5, 0, 0, 'Location 70', 1, NULL, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId;
            """,
            new { UserId = _userId });

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        var candidates = await _recapRepository.SelectCandidatesAsync(_userId);
        Assert.Equal(4, candidates.Count);
        Assert.All(candidates, candidate => Assert.StartsWith("Highlight ", candidate.Text));

        using var stream = new MemoryStream(Assert.IsType<byte[]>(_fakeMailService.EpubContent));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var content = archive.GetEntry("OEBPS/highlights.xhtml")!.Open();
        var document = XDocument.Load(content);
        XNamespace xhtml = "http://www.w3.org/1999/xhtml";
        const string chapterTitle = "Part II & After › The <Foundation>";
        Assert.Equal([chapterTitle, "Part III"], document.Descendants(xhtml + "h3").Select(element => element.Value));
        Assert.Equal(
            ["Highlight 2", "Highlight 3", "Highlight 1", "Highlight 4"],
            document.Descendants(xhtml + "blockquote").Select(element => element.Value));
        Assert.Equal(
            ["h2", "p", "ul", "h3", "ul", "h3", "ul"],
            document.Root!.Element(xhtml + "body")!.Elements().Skip(1).Select(element => element.Name.LocalName));

        var html = Assert.IsType<string>(_fakeMailService.HtmlBody);
        Assert.Matches("Highlight 2.*<h3[^>]*>Part II &amp; After › The &lt;Foundation&gt;</h3>.*Highlight 3.*Highlight 1.*<h3[^>]*>Part III</h3>.*Highlight 4", html);
        Assert.Equal(2, html.Split("<h3", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("An empty section", html);

        var plainText = Assert.IsType<string>(_fakeMailService.PlainTextBody);
        Assert.Matches($@"(?s)> Highlight 2.*\r?\n{Regex.Escape(chapterTitle)}\r?\n.*> Highlight 3.*> Highlight 1.*\r?\nPart III\r?\n.*> Highlight 4", plainText);
        Assert.DoesNotContain("> Part II", plainText);
        Assert.DoesNotContain("Unknown chapter", plainText);
        Assert.DoesNotContain("An empty section", plainText);

        var counts = await _connection.QueryAsync<int>(
            "SELECT delivery_count FROM highlights WHERE user_id = @UserId ORDER BY id",
            new { UserId = _userId });
        Assert.Equal([1, 1, 1, 1, 0, 7, 0, 0], counts);
        Assert.Equal(1, await _connection.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*) FROM highlights WHERE user_id = @UserId AND heading_level = 2
              AND weight = 5 AND excluded = 1 AND last_seen = '2026-04-01T00:00:00Z'
            """,
            new { UserId = _userId }));
    }

    [Fact]
    public async Task ExecuteAsync_StitchedPassage_DeliversOneQuoteAndMarksEveryFragment()
    {
        await SeedHighlightsAsync(1);
        await _connection.ExecuteAsync(
            """
            UPDATE users SET delivery_email = 'reader@example.test' WHERE id = @UserId;
            UPDATE highlights SET source_position = 'Location 90' WHERE user_id = @UserId;

            INSERT INTO highlights (user_id, book_id, text, note, stitch_level, source_position,
                                    weight, excluded, delivery_count, created_at)
            SELECT @UserId, id, 'Opening line', 'first thought', 1, 'Location 10', 3, 0, 0, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId
            UNION ALL
            SELECT @UserId, id, 'Left out', NULL, 2, 'Location 20', 3, 1, 0, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId
            UNION ALL
            SELECT @UserId, id, 'Closing line', 'second thought', 2, 'Location 30', 3, 0, 0, CURRENT_TIMESTAMP
            FROM books WHERE user_id = @UserId;
            """,
            new { UserId = _userId });

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        using var stream = new MemoryStream(Assert.IsType<byte[]>(_fakeMailService.EpubContent));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var content = archive.GetEntry("OEBPS/highlights.xhtml")!.Open();
        var document = XDocument.Load(content);
        XNamespace xhtml = "http://www.w3.org/1999/xhtml";
        Assert.Equal(
            ["Opening line … Closing line", "Highlight 1"],
            document.Descendants(xhtml + "blockquote").Select(element => element.Value));
        Assert.Equal(
            ["first thought … second thought"],
            document.Descendants(xhtml + "p").Where(element => (string?)element.Attribute("class") == "note").Select(element => element.Value));

        var html = Assert.IsType<string>(_fakeMailService.HtmlBody);
        Assert.Matches("Opening line … Closing line.*first thought … second thought.*Highlight 1", html);
        Assert.DoesNotContain("Left out", html);

        var counts = await _connection.QueryAsync<(string Text, int DeliveryCount, string? LastSeen)>(
            "SELECT text, delivery_count, last_seen FROM highlights WHERE user_id = @UserId ORDER BY id",
            new { UserId = _userId });
        Assert.Equal(
            [("Highlight 1", 1), ("Opening line", 1), ("Left out", 0), ("Closing line", 1)],
            counts.Select(row => (row.Text, row.DeliveryCount)));
        Assert.Equal([true, true, false, true], counts.Select(row => row.LastSeen is not null));
    }

    [Fact]
    public async Task ExecuteAsync_TransientFailureThenSuccess_RetriesAndDelivers()
    {
        await SeedHighlightsAsync(2);
        _fakeMailService.FailuresBeforeSuccess = 2; // Fail first 2 attempts, succeed on 3rd

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        Assert.Equal(3, _fakeMailService.SendCount);

        var job = await _recapRepository.GetJobBySlotAsync(_userId, ScheduledFor);
        Assert.NotNull(job);
        Assert.Equal("delivered", job.Status);
        Assert.Equal(3, job.AttemptCount);

        var highlights = await GetHighlightsAsync();
        Assert.All(highlights, h => Assert.Equal(1, h.DeliveryCount));
    }

    [Fact]
    public async Task ExecuteAsync_AllAttemptsFail_MarksJobFailedAndDoesNotUpdateHistory()
    {
        await SeedHighlightsAsync(2);
        _fakeMailService.FailuresBeforeSuccess = 10; // Always fail

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        // 3 kindle attempts = 1 initial + 2 retries
        Assert.Equal(3, _fakeMailService.SendCount);
        Assert.Equal(0, _fakeMailService.HtmlSendCount);

        var job = await _recapRepository.GetJobBySlotAsync(_userId, ScheduledFor);
        Assert.NotNull(job);
        Assert.Equal("failed", job.Status);
        // Total attempts: 3 kindle + 0 email
        Assert.Equal(3, job.AttemptCount);
        Assert.Contains("Kindle delivery failed", job.ErrorMessage);

        var highlights = await GetHighlightsAsync();
        Assert.All(highlights, h => Assert.Equal(0, h.DeliveryCount));
    }

    [Fact]
    public async Task ExecuteAsync_NoEligibleHighlights_SkipsDelivery()
    {
        // No highlights seeded

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        Assert.Equal(0, _fakeMailService.SendCount);

        var job = await _recapRepository.GetJobBySlotAsync(_userId, ScheduledFor);
        Assert.NotNull(job);
        Assert.Equal("failed", job.Status);
        Assert.Contains("No eligible highlights", job.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_NoEmailChannel_SkipsDelivery()
    {
        await _connection.ExecuteAsync(
            "UPDATE users SET kindle_email = '' WHERE id = @Id",
            new { Id = _userId });
        await SeedHighlightsAsync(2);

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        Assert.Equal(0, _fakeMailService.SendCount);
        Assert.Equal(0, _fakeMailService.HtmlSendCount);

        var job = await _recapRepository.GetJobBySlotAsync(_userId, ScheduledFor);
        Assert.NotNull(job);
        Assert.Equal("failed", job.Status);
        Assert.Contains("No delivery channel", job.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_SuccessOnRetry_UpdatesHistoryOnlyOnce()
    {
        await SeedHighlightsAsync(1);
        _fakeMailService.FailuresBeforeSuccess = 1; // Fail once, then succeed

        await _sut.ExecuteAsync(_userId, ScheduledFor);

        var highlights = await GetHighlightsAsync();
        // delivery_count should be exactly 1, not incremented per retry
        Assert.All(highlights, h => Assert.Equal(1, h.DeliveryCount));
    }

    private async Task SeedHighlightsAsync(int count)
    {
        var authorId = await _connection.QuerySingleAsync<int>(
            "INSERT INTO authors (name) VALUES ('Author A'); SELECT last_insert_rowid();");
        var bookId = await _connection.QuerySingleAsync<int>(
            "INSERT INTO books (user_id, author_id, title) VALUES (@UserId, @AuthorId, 'Test Book'); SELECT last_insert_rowid();",
            new { UserId = _userId, AuthorId = authorId });

        for (var i = 0; i < count; i++)
        {
            await _connection.ExecuteAsync(
                "INSERT INTO highlights (user_id, book_id, text, weight, excluded, delivery_count, created_at) VALUES (@UserId, @BookId, @Text, 3, 0, 0, @CreatedAt)",
                new { UserId = _userId, BookId = bookId, Text = $"Highlight {i + 1}", CreatedAt = DateTimeOffset.UtcNow.AddDays(-10).ToString("o") });
        }
    }

    private async Task<IReadOnlyList<HighlightRow>> GetHighlightsAsync()
    {
        var rows = await _connection.QueryAsync<HighlightRow>(
            "SELECT id AS Id, delivery_count AS DeliveryCount, last_seen AS LastSeen FROM highlights WHERE user_id = @UserId",
            new { UserId = _userId });
        return rows.ToList();
    }

    private sealed class HighlightRow
    {
        public int Id { get; set; }
        public int DeliveryCount { get; set; }
        public string? LastSeen { get; set; }
    }
}

internal sealed class FakeMailDeliveryService : IMailDeliveryService
{
    public int SendCount { get; private set; }
    public int FailuresBeforeSuccess { get; set; }
    public int HtmlSendCount { get; set; }
    public int HtmlFailuresBeforeSuccess { get; set; }
    public int NotificationSendCount { get; private set; }
    public byte[]? EpubContent { get; private set; }
    public string? HtmlBody { get; private set; }
    public string? PlainTextBody { get; private set; }

    public Task SendRecapAsync(string toAddress, byte[] epubContent, string fileName, CancellationToken cancellationToken = default)
    {
        SendCount++;
        EpubContent = epubContent;

        if (SendCount <= FailuresBeforeSuccess)
        {
            throw new IOException("Simulated transient SMTP failure");
        }

        return Task.CompletedTask;
    }

    public Task SendTestEmailAsync(string toAddress, CancellationToken cancellationToken = default, Relego.Server.Infrastructure.Smtp.SmtpSettings? smtpSettings = null)
        => Task.CompletedTask;

    public Task SendHtmlRecapAsync(string toAddress, string htmlBody, string plainTextBody, string subject = "Your Relego Recap", CancellationToken cancellationToken = default)
    {
        HtmlSendCount++;
        HtmlBody = htmlBody;
        PlainTextBody = plainTextBody;

        if (HtmlSendCount <= HtmlFailuresBeforeSuccess)
        {
            throw new IOException("Simulated transient HTML delivery failure");
        }

        return Task.CompletedTask;
    }

    public Task SendNotificationAsync(
        string toAddress,
        string subject,
        string htmlBody,
        string plainTextBody,
        CancellationToken cancellationToken = default)
    {
        NotificationSendCount++;

        return Task.CompletedTask;
    }
}
