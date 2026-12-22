using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Relego.Cli.Import;
using Relego.Cli.Infrastructure;
using Relego.Cli.Sources;
using Relego.Tests.Sources.Support;
using RichardSzalay.MockHttp;

namespace Relego.Tests.Cli;

public sealed class ClippingsImportWorkflowTests : IDisposable
{
    private readonly MockHttpMessageHandler _handler = new();
    private readonly HttpClient _client;
    private readonly ClippingsImportWorkflow _workflow;

    public ClippingsImportWorkflowTests()
    {
        _client = _handler.ToHttpClient();
        _client.BaseAddress = new Uri("http://localhost:5000");
        _workflow = new ClippingsImportWorkflow(
            new RelegoImportHttpClient(_client),
            new HighlightSourceResolver([new KindleDetector(), new KoboDetector()]),
            NullLogger<ClippingsImportWorkflow>.Instance);
    }

    public void Dispose()
    {
        _client.Dispose();
        _handler.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_StreamsOriginalFileAndUsesServerSummary()
    {
        var path = TestFixtures.KoboFixturePath();
        _handler.Expect(HttpMethod.Post, "/imports").Respond(async request =>
        {
            var form = Assert.IsType<MultipartFormDataContent>(request.Content);
            Assert.Equal(2, form.Count());
            var file = Assert.IsType<StreamContent>(form.Single(content =>
                content.Headers.ContentDisposition!.Name!.Trim('"') == "file"));
            Assert.Equal("file", file.Headers.ContentDisposition!.Name!.Trim('"'));
            Assert.Equal(Path.GetFileName(path), file.Headers.ContentDisposition.FileName!.Trim('"'));
            Assert.Equal(await File.ReadAllBytesAsync(path), await file.ReadAsByteArrayAsync());
            var timeZone = form.Single(content =>
                content.Headers.ContentDisposition!.Name!.Trim('"') == "timeZoneId");
            var localTimeZoneId = TimeZoneInfo.Local.Id;
            var expectedTimeZoneId = TimeZoneInfo.TryConvertWindowsIdToIanaId(localTimeZoneId, out var ianaTimeZoneId)
                ? ianaTimeZoneId
                : localTimeZoneId;
            Assert.Equal(expectedTimeZoneId, await timeZone.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"source":"kobo","sourceName":"Kobo","highlightsParsed":17,"booksParsed":4,"newHighlights":5,"duplicateHighlights":12}
                    """)
            };
        });

        var outcome = await _workflow.ExecuteAsync(new ClippingsImportOptions { FilePath = path });

        _handler.VerifyNoOutstandingExpectation();
        Assert.Equal(ClippingsImportStatus.Succeeded, outcome.Status);
        Assert.Equal("Kobo", outcome.SourceName);
        Assert.Equal(17, outcome.Response!.HighlightsParsed);
        Assert.Equal(4, outcome.Response.BooksParsed);
        Assert.Equal(5, outcome.Response.NewHighlights);
    }

    [Fact]
    public async Task ExecuteAsync_DetectedKoboReportedAsKindle_IsInvalidResponse()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"relego-test-{Guid.NewGuid():N}");
        var koboDirectory = Directory.CreateDirectory(Path.Combine(directory, ".kobo"));
        var databasePath = Path.Combine(koboDirectory.FullName, "KoboReader.sqlite");
        await File.WriteAllTextAsync(databasePath, "this is not a sqlite database");
        try
        {
            _handler.Expect(HttpMethod.Post, "/imports")
                .Respond("application/json", """{"source":"kindle","sourceName":"Kindle","highlightsParsed":0}""");

            var outcome = await _workflow.ExecuteAsync(new ClippingsImportOptions { FilePath = directory });

            Assert.Equal(ClippingsImportStatus.InvalidResponse, outcome.Status);
            Assert.Contains("detected Kobo", outcome.Message);
            Assert.IsType<System.Text.Json.JsonException>(outcome.Error);
            _handler.VerifyNoOutstandingExpectation();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ExplicitFile_UsesServerDetectedSource()
    {
        _handler.Expect(HttpMethod.Post, "/imports")
            .Respond("application/json", """{"source":"kobo","sourceName":"Kobo","highlightsParsed":0}""");

        var outcome = await _workflow.ExecuteAsync(
            new ClippingsImportOptions { FilePath = TestFixtures.KindleFixturePath() });

        Assert.Equal(ClippingsImportStatus.NoHighlightsFound, outcome.Status);
        Assert.Equal("Kobo", outcome.SourceName);
        _handler.VerifyNoOutstandingExpectation();
    }

    [Fact]
    public async Task ExecuteAsync_ServerReportsNoHighlights_DoesNotInferCountsFromFile()
    {
        _handler.Expect(HttpMethod.Post, "/imports")
            .Respond("application/json", """{"sourceName":"Kindle","highlightsParsed":0}""");

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.NoHighlightsFound, outcome.Status);
        Assert.True(outcome.IsSuccessful);
        _handler.VerifyNoOutstandingExpectation();
    }

    [Fact]
    public async Task ExecuteAsync_WithResolverReturningMissingFile_ReturnsFileNotFound()
    {
        var outcome = await _workflow.ExecuteAsync(new ClippingsImportOptions
        {
            FilePath = "missing",
            ResolvePathAsync = (_, _) => ValueTask.FromResult<string?>("/missing/My Clippings.txt")
        });

        Assert.Equal(ClippingsImportStatus.FileNotFound, outcome.Status);
    }

    [Fact]
    public async Task ExecuteAsync_FileRejected_SurfacesValidationMessage()
    {
        _handler.Expect(HttpMethod.Post, "/imports").Respond(HttpStatusCode.UnprocessableEntity,
            "application/problem+json", """{"errors":{"file":["Choose a complete Kobo database."]}}""");

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.Rejected, outcome.Status);
        Assert.Contains("Choose a complete Kobo database.", outcome.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ProxyRejectsUpload_ExplainsLimitWithoutRequiringJson()
    {
        _handler.Expect(HttpMethod.Post, "/imports").Respond(HttpStatusCode.RequestEntityTooLarge, "text/html", "Too large");

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.Rejected, outcome.Status);
        Assert.Contains("64 MiB", outcome.Message);
        Assert.Contains("proxy", outcome.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ServerFailure_IsNotReportedAsBadFileOrConnectionFailure()
    {
        _handler.Expect(HttpMethod.Post, "/imports").Respond(HttpStatusCode.InternalServerError);

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.UploadFailed, outcome.Status);
        Assert.Contains("500", outcome.Message);
    }

    [Fact]
    public async Task ExecuteAsync_WhenServerIsUnreachable_ReturnsServerError()
    {
        _handler.Expect(HttpMethod.Post, "/imports").Throw(new HttpRequestException("Connection refused"));

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.ServerError, outcome.Status);
        Assert.Contains("Connection refused", outcome.Message);
    }

    [Fact]
    public async Task ExecuteAsync_MissingSummary_IsNotReportedAsAnEmptyImport()
    {
        _handler.Expect(HttpMethod.Post, "/imports").Respond("application/json", "{}");

        var outcome = await ImportAsync();

        Assert.Equal(ClippingsImportStatus.InvalidResponse, outcome.Status);
        Assert.False(outcome.IsSuccessful);
    }

    private Task<ClippingsImportOutcome> ImportAsync() =>
        _workflow.ExecuteAsync(new ClippingsImportOptions { FilePath = TestFixtures.KindleFixturePath() });
}
