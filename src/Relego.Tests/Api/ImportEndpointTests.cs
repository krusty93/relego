using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Relego.Core.Contracts;
using Relego.Server.Parsing;
using Relego.Server.Sources;
using Relego.Tests.Sources.Support;

namespace Relego.Tests.Api;

public sealed class ImportEndpointTests : IDisposable
{
    private readonly RelegoTestApplicationFactory _factory;
    private readonly HttpClient _client;

    public ImportEndpointTests()
    {
        _factory = new RelegoTestApplicationFactory();
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task PostParsedHighlights_IsNotAnImportRoute()
    {
        using var response = await _client.PostAsJsonAsync("/highlights/import", new { books = Array.Empty<object>() });

        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task PostImports_KindleClippings_ParsesAndStores()
    {
        var response = await UploadAsync(
            File.ReadAllBytes(TestFixtures.KindleFixturePath()),
            "renamed.sqlite");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal("kindle", result.Source);
        Assert.Equal("renamed.sqlite", result.FileName);
        Assert.Equal(5, result.BooksParsed);
        Assert.True(result.HighlightsParsed > 0);
        Assert.Equal(result.HighlightsParsed, result.NewHighlights);
        Assert.Equal(0, result.DuplicateHighlights);
        Assert.Equal(result.BooksParsed, result.NewBooks);
    }

    [Theory]
    [InlineData(" (Same Author)")]
    [InlineData("")]
    public async Task PostImports_NewBook_ReusesExistingAuthor(string author)
    {
        static byte[] Export(string title) => Encoding.UTF8.GetBytes($"""
            {title}
            - Your Highlight on Location 100 | Added on Thursday, January 1, 2026 12:00:00 AM

            Passage
            ==========
            """);

        using var first = await UploadAsync(Export("First" + author), "one.txt");
        using var second = await UploadAsync(Export("Second" + author), "two.txt");

        Assert.Equal(1, (await first.Content.ReadFromJsonAsync<ImportResponse>())!.NewAuthors);
        var result = await second.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal(0, result.NewAuthors);
        Assert.Equal(1, result.NewBooks);
        Assert.Equal(1, result.NewHighlights);
    }

    [Fact]
    public async Task PostImports_RegisteredReader_HandlesItsContentAndReleasesStagedFile()
    {
        var reader = new TestReader();
        using var factory = new RelegoTestApplicationFactory(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHighlightSource>(reader)));
        using var client = factory.CreateClient();
        using var content = new MultipartFormDataContent();
        using var file = new ByteArrayContent([0, 42]);
        content.Add(file, "file", "My Clippings.txt");

        using var response = await client.PostAsync("/imports", content);

        var result = await response.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.Equal("test", result!.Source);
        Assert.Equal(1, result.NewHighlights);
        Assert.NotNull(reader.Path);
        Assert.False(File.Exists(reader.Path));
    }

    [Fact]
    public async Task PostImports_ReaderWithBlankBookTitle_ReturnsActionableValidationError()
    {
        var reader = new TestReader(new ParseResult(
            [new ParsedBook("  ", null, [new ParsedHighlight("Passage", null, null)])],
            1,
            0));
        using var factory = new RelegoTestApplicationFactory(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHighlightSource>(reader)));
        using var client = factory.CreateClient();

        using var response = await UploadAsync(client, [0, 42], "import.bin");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("without a title", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostImports_ReaderWithBlankAnnotation_PreservesValidAnnotations()
    {
        var reader = new TestReader(new ParseResult(
            [new ParsedBook("A Book", null,
            [
                new ParsedHighlight("  ", null, null),
                new ParsedHighlight("Valid passage", null, null),
            ])],
            2,
            0));
        using var factory = new RelegoTestApplicationFactory(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHighlightSource>(reader)));
        using var client = factory.CreateClient();

        using var response = await UploadAsync(client, [0, 42], "import.bin");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal(1, result.HighlightsParsed);
        Assert.Equal(1, result.NewHighlights);
        Assert.Equal(1, result.EntriesSkipped);
        Assert.Equal("empty-annotation", Assert.Single(result.Diagnostics).Reason);
        AssertEveryEntryAccountedFor(result);
    }

    [Fact]
    public async Task PostImports_PassesImportingTimeZoneToReader()
    {
        var reader = new TestReader();
        using var factory = new RelegoTestApplicationFactory(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IHighlightSource>(reader)));
        using var client = factory.CreateClient();
        using var content = new MultipartFormDataContent();
        using var file = new ByteArrayContent([0, 42]);
        using var timeZone = new StringContent("UTC");
        content.Add(file, "file", "import.bin");
        content.Add(timeZone, "timeZoneId");

        using var response = await client.PostAsync("/imports", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeZoneInfo.Utc, reader.SourceTimeZone);
    }

    [Fact]
    public async Task PostImports_KoboDatabase_IsDetectedByContentNotFileName()
    {
        // The file name is deliberately wrong: format detection reads the SQLite header.
        var response = await UploadAsync(
            File.ReadAllBytes(TestFixtures.KoboFixturePath()),
            "renamed-export.dat");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal("kobo", result.Source);
        Assert.True(result.HighlightsParsed > 0);
    }

    [Fact]
    public async Task PostImports_SameFileTwice_ReportsDuplicatesOnSecondRun()
    {
        var bytes = File.ReadAllBytes(TestFixtures.KindleFixturePath());

        var first = await (await UploadAsync(bytes, "My Clippings.txt")).Content.ReadFromJsonAsync<ImportResponse>();
        var second = await (await UploadAsync(bytes, "My Clippings.txt")).Content.ReadFromJsonAsync<ImportResponse>();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(0, second.NewHighlights);
        Assert.Equal(first.NewHighlights, second.DuplicateHighlights);
        Assert.Equal(0, second.NewBooks);
    }

    [Fact]
    public async Task PostImports_BinaryFileThatIsNotSqlite_Returns422()
    {
        var response = await UploadAsync([0x00, 0x01, 0x02, 0x03, 0x00], "photo.png");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var problem = await response.Content.ReadAsStringAsync();
        Assert.Contains("My Clippings.txt", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostImports_EmptyFile_Returns422()
    {
        var response = await UploadAsync([], "My Clippings.txt");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task PostImports_DamagedSqlite_ReturnsActionableFileError()
    {
        using var response = await UploadAsync("SQLite format 3\0broken"u8.ToArray(), "export.db");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Kobo", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostImports_Kestrel_Allows64MiBPlusFramingAndRejectsLargerFiles()
    {
        using var factory = new RelegoTestApplicationFactory();
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        const long maxBytes = 64L * 1024 * 1024;

        // Pad a real SQLite database rather than allocating a 64 MiB request in memory.
        await using var upload = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.Read, 4096, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await using var fixture = File.OpenRead(TestFixtures.KoboFixturePath());
        await fixture.CopyToAsync(upload);
        upload.SetLength(maxBytes);
        upload.Position = 0;
        using var content = new MultipartFormDataContent();
        using var file = new StreamContent(upload);
        content.Add(file, "file", "reader.db");

        using var accepted = await client.PostAsync("/imports", content);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("kobo", (await accepted.Content.ReadFromJsonAsync<ImportResponse>())!.Source);

        upload.SetLength(maxBytes + 1);
        upload.Position = 0;
        using var oversized = new MultipartFormDataContent();
        using var largerFile = new StreamContent(upload);
        oversized.Add(largerFile, "file", "reader.db");
        using var rejected = await client.PostAsync("/imports", oversized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
        Assert.Contains("64 MiB", await rejected.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("this file has no clipping separators at all")]
    [InlineData("Book (Author)\n- Xyzzy plugh 12 | frobnicate 3\n\nPassage\n==========\n")]
    public async Task PostImports_NoEntryCanBeRead_Returns422AndStoresNothing(string export)
    {
        using var response = await UploadAsync(Encoding.UTF8.GetBytes(export), "notes.txt");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadAsStringAsync();
        Assert.Contains("Nothing was imported from 'notes.txt'", problem, StringComparison.Ordinal);
        Assert.Contains("Kindle", problem, StringComparison.Ordinal);
        var books = await _client.GetFromJsonAsync<BooksResponse>("/books");
        Assert.Equal(0, books!.Total);
    }

    [Fact]
    public async Task PostImports_BookmarksOnly_IsAcceptedWithEveryEntryIgnored()
    {
        var export = """
            Book (Author)
            - Your Bookmark on Location 10 | Added on Thursday, January 1, 2026 12:00:00 AM


            ==========
            """;

        using var response = await UploadAsync(Encoding.UTF8.GetBytes(export), "bookmarks.txt");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.Equal(1, result!.EntriesProcessed);
        Assert.Equal(1, result.EntriesIgnored);
        Assert.Equal(0, result.EntriesSkipped);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task PostImports_AccountsForEveryEntryAndGroupsDiagnosticsWithoutContent()
    {
        static string Entry(string header, string body = "") =>
            $"Secret Title (Author)\n- {header}\n\n{body}\n==========\n";

        var export = Encoding.UTF8.GetBytes(
            Entry("Your Highlight on Location 100-102 | Added on Thursday, January 1, 2026 12:00:00 AM", "Private passage.")
            + Entry("Your Note on Location 100 | Added on Thursday, January 1, 2026 12:01:00 AM", "Private note.")
            + Entry("Your Highlight on Location 100-102 | Added on Thursday, January 1, 2026 12:02:00 AM", "Private passage.")
            + Entry("Your Bookmark on Location 300 | Added on Thursday, January 1, 2026 12:03:00 AM")
            + Entry("Your Clip on Location 50 | Added on Thursday, January 1, 2026 12:04:00 AM", "Unknown type.")
            + Entry("Your Clip on Location 60 | Added on Thursday, January 1, 2026 12:05:00 AM", "Unknown type.")
            + Entry("Your Highlight on Location 500 | Added on the first winter morning", "Second passage."));

        using var first = await UploadAsync(export, "My Clippings.txt");
        using var second = await UploadAsync(export, "My Clippings.txt");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await first.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Secret Title", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Private", body, StringComparison.Ordinal);

        var result = await first.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal(7, result.EntriesProcessed);
        Assert.Equal(2, result.NewHighlights);
        Assert.Equal(1, result.NotesAttached);
        Assert.Equal(1, result.DuplicatesInFile);
        Assert.Equal(1, result.EntriesIgnored);
        Assert.Equal(2, result.EntriesSkipped);
        Assert.Equal(1, result.Warnings);
        AssertEveryEntryAccountedFor(result);

        Assert.Collection(
            result.Diagnostics,
            skipped =>
            {
                Assert.Equal(("skipped", "unknown-entry-type", 2), (skipped.Outcome, skipped.Reason, skipped.Count));
                Assert.Equal([5, 6], skipped.Entries);
                Assert.False(string.IsNullOrWhiteSpace(skipped.Message));
            },
            warning =>
            {
                Assert.Equal(("warning", "date-unreadable", 1), (warning.Outcome, warning.Reason, warning.Count));
                Assert.Equal([7], warning.Entries);
            });

        var reimport = await second.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(reimport);
        Assert.Equal(0, reimport.NewHighlights);
        Assert.Equal(2, reimport.DuplicateHighlights);
        AssertEveryEntryAccountedFor(reimport);
    }

    [Theory]
    [InlineData("Xyzzy plugh 100 | frobnicate 1 2026", "header-unreadable")]
    [InlineData("Your Clip on Location 100 | Added on Thursday, January 1, 2026 12:01:00 AM", "unknown-entry-type")]
    public async Task PostImports_NoteEntryUnreadableOnReimport_KeepsTheStoredNoteOnlyInItsBook(
        string unreadableNote,
        string reason)
    {
        static string Entry(string book, string header, string body) =>
            $"{book} (Author)\n- {header}\n\n{body}\n==========\n";

        const string Highlight = "Your Highlight on Location 100-102 | Added on Thursday, January 1, 2026 12:00:00 AM";
        const string Note = "Your Note on Location 100 | Added on Thursday, January 1, 2026 12:01:00 AM";

        using var first = await UploadAsync(
            Encoding.UTF8.GetBytes(
                Entry("Kept", Highlight, "A kept passage.") + Entry("Kept", Note, ".prob A kept note.")
                + Entry("Cleared", Highlight, "A cleared passage.") + Entry("Cleared", Note, ".prob A cleared note.")),
            "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await UploadAsync(
            Encoding.UTF8.GetBytes(
                Entry("Kept", Highlight, "A kept passage.") + Entry("Kept", unreadableNote, ".prob A kept note.")
                + Entry("Cleared", Highlight, "A cleared passage.")),
            "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var reimport = await second.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.Equal(1, reimport!.EntriesSkipped);
        Assert.Equal(reason, Assert.Single(reimport.Diagnostics).Reason);

        var highlights = await _client.GetFromJsonAsync<HighlightsResponse>("/highlights");
        var kept = Assert.Single(highlights!.Items, item => item.BookTitle == "Kept");
        Assert.Equal("A kept note.", kept.Note);
        Assert.Equal(["prob"], kept.Tags);
        var cleared = Assert.Single(highlights.Items, item => item.BookTitle == "Cleared");
        Assert.Null(cleared.Note);
        Assert.Empty(cleared.Tags);
    }

    [Fact]
    public async Task PostImports_NotePositionUnreadableOnReimport_KeepsTheStoredNote()
    {
        static string Entry(string header, string body) =>
            $"Kept (Author)\n- {header}\n\n{body}\n==========\n";

        const string Highlight = "Your Highlight on page Cover | Location 100-102 | Added on Thursday, January 1, 2026 12:00:00 AM";
        const string Note = "Your Note on page Cover | Location 102 | Added on Thursday, January 1, 2026 12:01:00 AM";
        const string NoteWithoutLocation = "Your Note on page Cover | Added on Thursday, January 1, 2026 12:01:00 AM";

        using var first = await UploadAsync(
            Encoding.UTF8.GetBytes(Entry(Highlight, "A kept passage.") + Entry(Note, "A kept note.")),
            "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await UploadAsync(
            Encoding.UTF8.GetBytes(Entry(Highlight, "A kept passage.") + Entry(NoteWithoutLocation, "A kept note.")),
            "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var highlights = await _client.GetFromJsonAsync<HighlightsResponse>("/highlights");
        var kept = Assert.Single(highlights!.Items, item => item.Text == "A kept passage.");
        Assert.Equal("A kept note.", kept.Note);
    }

    [Fact]
    public async Task PostImports_NoteStoredAloneEarlier_MovesToItsPassageOnReimport()
    {
        static string Entry(string header, string body) =>
            $"A Book (Author)\n- {header}\n\n{body}\n==========\n";

        var note = Entry("Your Note on Location 102 | Added on Thursday, January 1, 2026 12:01:00 AM", ".prob A remark.");

        using var first = await UploadAsync(Encoding.UTF8.GetBytes(note), "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await UploadAsync(
            Encoding.UTF8.GetBytes(
                Entry("Your Highlight on Location 100-102 | Added on Thursday, January 1, 2026 12:00:00 AM", "The passage.")
                + note),
            "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var result = await second.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.Equal(1, result!.NotesAttached);
        Assert.Equal(1, result.NotesReattached);
        AssertEveryEntryAccountedFor(result);

        var highlights = await _client.GetFromJsonAsync<HighlightsResponse>("/highlights");
        var annotation = Assert.Single(highlights!.Items);
        Assert.Equal("The passage.", annotation.Text);
        Assert.Equal("A remark.", annotation.Note);
    }

    [Fact]
    public async Task PostImports_ItalianDeviceFile_StoresEveryPassageAndRecognizesThemOnReimport()
    {
        var export = File.ReadAllBytes(TestFixtures.KindleItalianFixturePath());

        using var first = await UploadAsync(export, "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var result = await first.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(result);
        Assert.Equal("kindle", result.Source);
        Assert.Equal((1, 1), (result.BooksParsed, result.NewBooks));
        Assert.Equal(4, result.EntriesProcessed);
        Assert.Equal(2, result.NewHighlights);
        Assert.Equal(1, result.NotesAttached);
        Assert.Equal(1, result.EntriesIgnored);
        Assert.Equal(0, result.EntriesSkipped);
        Assert.Empty(result.Diagnostics);
        AssertEveryEntryAccountedFor(result);

        var highlights = await _client.GetFromJsonAsync<HighlightsResponse>("/highlights");
        Assert.Equal(2, highlights!.Items.Count);
        Assert.All(highlights.Items, item =>
        {
            Assert.Equal(("Libro di Prova", "Autore Uno"), (item.BookTitle, item.AuthorName));
            Assert.NotNull(item.AddedOn);
        });
        var annotated = Assert.Single(highlights.Items, item => item.Text == "Un passaggio evidenziato.");
        Assert.Equal("pagina 12 | posizione 100-102", annotated.Position);
        Assert.Equal("una nota qualsiasi", annotated.Note);
        Assert.Equal(["tag"], annotated.Tags);
        var plain = Assert.Single(highlights.Items, item => item.Text == "Un altro passaggio.");
        Assert.Equal("posizione 200-202", plain.Position);
        Assert.Null(plain.Note);

        using var second = await UploadAsync(export, "My Clippings.txt");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var reimport = await second.Content.ReadFromJsonAsync<ImportResponse>();
        Assert.NotNull(reimport);
        Assert.Equal((0, 2), (reimport.NewHighlights, reimport.DuplicateHighlights));
        Assert.Equal(0, reimport.EntriesSkipped);
        AssertEveryEntryAccountedFor(reimport);
        var afterReimport = await _client.GetFromJsonAsync<HighlightsResponse>("/highlights");
        Assert.Equal(2, afterReimport!.Total);
    }

    private static void AssertEveryEntryAccountedFor(ImportResponse result)
        => Assert.Equal(
            result.EntriesProcessed,
            result.NewHighlights + result.DuplicateHighlights + result.NotesAttached
                + result.DuplicatesInFile + result.EntriesIgnored + result.EntriesSkipped);

    [Fact]
    public async Task PostImports_NoFileAttached_Returns422()
    {
        using var content = new MultipartFormDataContent();
        var response = await _client.PostAsync("/imports", content);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    private async Task<HttpResponseMessage> UploadAsync(byte[] bytes, string fileName)
        => await UploadAsync(_client, bytes, fileName);

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] bytes, string fileName)
    {
        using var content = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fileContent, "file", fileName);

        return await client.PostAsync("/imports", content);
    }

    private sealed class TestReader : IHighlightSource
    {
        private readonly ParseResult _result;

        public TestReader(ParseResult? result = null)
        {
            _result = result ?? new ParseResult(
                [new ParsedBook("Test", null, [new ParsedHighlight("Passage", null, null)])],
                1,
                0);
        }

        public SourceDescriptor Descriptor { get; } = new("test", "Test");
        public string? Path { get; private set; }

        public bool CanRead(ReadOnlySpan<byte> sample) => sample is [0, 42];

        public TimeZoneInfo? SourceTimeZone { get; private set; }

        public Task<ParseResult> ReadAsync(
            string path,
            ILogger? logger = null,
            CancellationToken cancellationToken = default,
            TimeZoneInfo? sourceTimeZone = null)
        {
            Path = path;
            SourceTimeZone = sourceTimeZone;
            return Task.FromResult(_result);
        }
    }
}

