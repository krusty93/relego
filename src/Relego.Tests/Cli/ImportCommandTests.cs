using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RichardSzalay.MockHttp;
using Spectre.Console;
using Spectre.Console.Cli;
using Relego.Cli.Commands;
using Relego.Cli.Infrastructure;
using Relego.Cli.Import;
using Relego.Cli.Sources;

namespace Relego.Tests.Cli;

[Collection(ConsoleOutputCollection.Name)]
public sealed class ImportCommandTests : IDisposable
{
    private readonly MockHttpMessageHandler _mockHttp = new();
    private readonly StringWriter _output = new();
    private readonly IAnsiConsole _previousConsole = AnsiConsole.Console;
    private readonly string _tempDir;

    public ImportCommandTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"relego-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output),
        });
        AnsiConsole.Console.Profile.Width = 200;
    }

    public void Dispose()
    {
        AnsiConsole.Console = _previousConsole;
        _mockHttp.Dispose();
        _output.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private string Output => _output.ToString();

    [Fact]
    public async Task Import_WithValidFile_ReturnsZero()
    {
        var filePath = CreateClippingsFile(SampleClippings);

        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """
                {"sourceName":"Kindle","highlightsParsed":5,"booksParsed":2,"newHighlights":3,"duplicateHighlights":2,"newBooks":2,"newAuthors":2}
                """);

        var exitCode = await RunImportCommand(filePath);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Import_WithRenamedTxtFile_ReturnsZero()
    {
        var filePath = CreateClippingsFile(SampleClippings, "kindle-export.txt");

        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """
                {"sourceName":"Kindle","highlightsParsed":5,"booksParsed":2,"newHighlights":3,"duplicateHighlights":2,"newBooks":2,"newAuthors":2}
                """);

        var exitCode = await RunImportCommand(filePath);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Import_WithoutHighlights_ReturnsZero()
    {
        var filePath = CreateClippingsFile("no highlights");
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """{"sourceName":"Kindle","highlightsParsed":0}""");

        var exitCode = await RunImportCommand(filePath);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Import_WithSkippedEntries_ListsReasonsAndEntryNumbersAndReturnsZero()
    {
        var filePath = CreateClippingsFile(SampleClippings);
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """
                {"sourceName":"Kindle","highlightsParsed":2,"booksParsed":1,"entriesProcessed":30,"newHighlights":2,
                 "notesAttached":1,"notesReattached":2,"duplicatesInFile":1,"entriesIgnored":1,"entriesSkipped":25,"warnings":1,
                 "diagnostics":[
                   {"outcome":"skipped","reason":"header-unreadable","message":"The header line is not in a recognized format.","count":24,
                    "entries":[5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24]},
                   {"outcome":"skipped","reason":"empty-highlight","message":"The highlight has no text.","count":1,"entries":[3]},
                   {"outcome":"warning","reason":"date-unreadable","message":"The date could not be read.","count":1,"entries":[30]}]}
                """);

        var exitCode = await RunImportCommand(filePath);

        Assert.Equal(0, exitCode);
        Assert.Contains("Import Complete, with warnings", Output, StringComparison.Ordinal);
        Assert.Contains("Read 30 entries: 2 highlights from 1 book", Output, StringComparison.Ordinal);
        Assert.Contains("1 note added to the highlight it annotates", Output, StringComparison.Ordinal);
        Assert.Contains("2 notes that an earlier import kept on their own moved to the highlights they annotate", Output, StringComparison.Ordinal);
        Assert.Contains("Ignored 1 repeated entry in the file and 1 entry with nothing to import", Output, StringComparison.Ordinal);
        Assert.Contains("25 entries could not be read and were skipped:", Output, StringComparison.Ordinal);
        Assert.Contains("The header line is not in a recognized format. (Entries 5, 6, 7", Output, StringComparison.Ordinal);
        Assert.Contains("24 and 4 more)", Output, StringComparison.Ordinal);
        Assert.Contains("The highlight has no text. (Entry 3)", Output, StringComparison.Ordinal);
        Assert.Contains("1 entry was imported with a caveat:", Output, StringComparison.Ordinal);
        Assert.Contains("The date could not be read. (Entry 30)", Output, StringComparison.Ordinal);
        Assert.Contains("report the device's language", Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_WithUnknownEntryTypes_AsksForTheDeviceLanguage()
    {
        var filePath = CreateClippingsFile(SampleClippings);
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """
                {"sourceName":"Kindle","highlightsParsed":1,"booksParsed":1,"entriesProcessed":2,"newHighlights":1,
                 "entriesSkipped":1,"diagnostics":[
                   {"outcome":"skipped","reason":"unknown-entry-type","message":"The entry type is unknown.","count":1,"entries":[2]}]}
                """);

        Assert.Equal(0, await RunImportCommand(filePath));
        Assert.Contains("The entry type is unknown. (Entry 2)", Output, StringComparison.Ordinal);
        Assert.Contains("report the device's language", Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_WhenEveryEntryIsRead_ShowsNoWarnings()
    {
        var filePath = CreateClippingsFile(SampleClippings);
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """
                {"sourceName":"Kindle","highlightsParsed":5,"booksParsed":2,"entriesProcessed":5,"newHighlights":5,"diagnostics":[]}
                """);

        Assert.Equal(0, await RunImportCommand(filePath));
        Assert.Contains("Import Complete", Output, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("skipped", Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_WhenNoEntryCanBeRead_ShowsTheServerGuidanceAndReturnsOne()
    {
        var filePath = CreateClippingsFile(SampleClippings);
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond(HttpStatusCode.UnprocessableEntity, "application/problem+json", """
                {"errors":{"file":["Nothing was imported from 'My Clippings.txt': none of its 5 entries could be read as Kindle annotations."]}}
                """);

        Assert.Equal(1, await RunImportCommand(filePath));
        Assert.Contains("Nothing was imported from 'My Clippings.txt'", Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_WhenServerRejectsFile_ReturnsOne()
    {
        var filePath = CreateClippingsFile("");
        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond(HttpStatusCode.UnprocessableEntity, "application/problem+json", """{"errors":{"file":["Empty [file]."]}}""");

        Assert.Equal(1, await RunImportCommand(filePath));
    }

    [Fact]
    public async Task Import_WhenEmptySourceAndRejectedSource_ReturnsOne()
    {
        CreateClippingsFile("no highlights");
        var koboDirectory = Directory.CreateDirectory(Path.Combine(_tempDir, ".kobo"));
        await File.WriteAllBytesAsync(Path.Combine(koboDirectory.FullName, "KoboReader.sqlite"), [0, 1, 2]);
        _mockHttp.Expect(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond("application/json", """{"sourceName":"Kindle","highlightsParsed":0}""");
        _mockHttp.Expect(HttpMethod.Post, "http://localhost:5000/imports")
            .Respond(HttpStatusCode.UnprocessableEntity, "application/problem+json", """{"errors":{"file":["Invalid Kobo database."]}}""");

        Assert.Equal(1, await RunImportCommand(_tempDir));
        _mockHttp.VerifyNoOutstandingExpectation();
    }

    [Fact]
    public async Task Import_FileNotFound_ReturnsOne()
    {
        var exitCode = await RunImportCommand("/nonexistent/path/My Clippings.txt");

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Import_ServerUnreachable_ReturnsOne()
    {
        var filePath = CreateClippingsFile(SampleClippings);

        _mockHttp.When(HttpMethod.Post, "http://localhost:5000/imports")
            .Throw(new HttpRequestException("Connection refused"));

        var exitCode = await RunImportCommand(filePath);

        Assert.Equal(1, exitCode);
    }

    private async Task<int> RunImportCommand(string filePath)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddTransient(_ =>
        {
            var httpClient = _mockHttp.ToHttpClient();
            httpClient.BaseAddress = new Uri("http://localhost:5000");
            return new RelegoImportHttpClient(httpClient);
        });
        services.AddSingleton<ISourceLocator, KindleDetector>();
        services.AddSingleton<ISourceLocator, KoboDetector>();
        services.AddSingleton<HighlightSourceResolver>();
        services.AddTransient<ClippingsImportWorkflow>();

        var registrar = new TypeRegistrar(services.BuildServiceProvider());
        var app = new CommandApp(registrar);

        app.Configure(config =>
        {
            config.SetApplicationName("relego");
            config.AddCommand<ImportCommand>("import");
        });

        return await app.RunAsync(["import", filePath]);
    }

    private string CreateClippingsFile(string content, string fileName = "My Clippings.txt")
    {
        var filePath = Path.Combine(_tempDir, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    private const string SampleClippings = """
        The Pragmatic Programmer (David Thomas;Andrew Hunt)
        - Your Highlight on Location 150-152 | Added on Monday, January 15, 2024 12:30:00 PM

        Care About Your Craft
        ==========
        The Pragmatic Programmer (David Thomas;Andrew Hunt)
        - Your Highlight on Location 200-205 | Added on Monday, January 15, 2024 1:00:00 PM

        Think! About Your Work
        ==========
        Clean Code (Robert C. Martin)
        - Your Highlight on Location 50-55 | Added on Tuesday, January 16, 2024 9:00:00 AM

        Clean code is simple and direct.
        ==========
        Clean Code (Robert C. Martin)
        - Your Highlight on Location 100-110 | Added on Tuesday, January 16, 2024 9:30:00 AM

        The ratio of time spent reading versus writing is well over 10 to 1.
        ==========
        Clean Code (Robert C. Martin)
        - Your Highlight on Location 150-160 | Added on Tuesday, January 16, 2024 10:00:00 AM

        Leave the campground cleaner than you found it.
        ==========
        """;
}
