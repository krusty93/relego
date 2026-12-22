using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;
using Relego.Cli.Import;

namespace Relego.Cli.Commands;

/// <summary>
/// Uploads highlight exports and reports the server's import results.
/// </summary>
public sealed class ImportCommand(ClippingsImportWorkflow workflow, ILogger<ImportCommand> logger) : ServerCommand<ImportCommand.Settings>
{
    protected override ILogger Logger => logger;

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[path]")]
        [Description("Path to a Kindle .txt export or Kobo SQLite database. Auto-detected if omitted.")]
        public string? Path { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var outcome = await workflow.ExecuteAsync(new ClippingsImportOptions
        {
            FilePath = settings.Path,
            ResolvePathAsync = settings.Path is null ? ResolvePathAsync : null
        }, cancellation).ConfigureAwait(false);

        // Both devices connected → render a per-source summary (T044).
        if (outcome.SourceOutcomes.Count > 1)
        {
            return HandleMultiSource(outcome);
        }

        return outcome.Status switch
        {
            ClippingsImportStatus.Cancelled => HandleCancelled(),
            ClippingsImportStatus.FileNotFound or ClippingsImportStatus.ReadFailed or ClippingsImportStatus.UploadFailed
                or ClippingsImportStatus.Rejected or ClippingsImportStatus.InvalidResponse => HandleFailure(outcome),
            ClippingsImportStatus.NoHighlightsFound => HandleNoHighlights(),
            ClippingsImportStatus.ServerError => HandleConnectivityFailure(outcome),
            ClippingsImportStatus.Succeeded => HandleSuccess(outcome),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome.Status), outcome.Status, null)
        };
    }

    private static ValueTask<string?> ResolvePathAsync(ClippingsImportPathPromptRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(!string.IsNullOrWhiteSpace(request.DetectedPath) ? request.DetectedPath : PromptForPath());
    }

    private static string? PromptForPath()
    {
        AnsiConsole.MarkupLine("[yellow]No Kindle or Kobo found at default paths.[/]");
        var path = AnsiConsole.Prompt(
            new TextPrompt<string>("[grey]Enter the source path, or press Enter to cancel:[/]")
                .AllowEmpty());

        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private static int HandleCancelled()
    {
        AnsiConsole.MarkupLine("[yellow]Import cancelled.[/]");
        return 1;
    }

    private static int HandleFailure(ClippingsImportOutcome outcome)
    {
        AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(outcome.Message!)}");
        return 1;
    }

    private static int HandleNoHighlights()
    {
        AnsiConsole.MarkupLine("[yellow]No highlights found in the source file.[/]");
        return 0;
    }

    private int HandleConnectivityFailure(ClippingsImportOutcome outcome)
    {
        return HandleServerError(outcome.Error as HttpRequestException ?? new HttpRequestException(outcome.Message));
    }

    private static int HandleSuccess(ClippingsImportOutcome outcome)
    {
        DisplaySummary(outcome);
        return 0;
    }

    private static void DisplaySummary(ClippingsImportOutcome outcome)
    {
        static string Count(int count, string noun) => $"[bold]{count}[/] {noun}{(count == 1 ? "" : "s")}";

        var response = outcome.Response!;
        var rows = new Rows(
            new Markup($"[green]✓[/] Detected [bold]{Markup.Escape(response.SourceName)}[/] source"),
            new Markup($"[green]✓[/] Parsed {Count(response.HighlightsParsed, "highlight")} from {Count(response.BooksParsed, "book")}"),
            new Markup($"[green]✓[/] {Count(response.NewHighlights, "new highlight")} imported ([grey]{Count(response.DuplicateHighlights, "duplicate")} skipped[/])"),
            new Markup($"[green]✓[/] {Count(response.NewBooks, "new book")}, {Count(response.NewAuthors, "new author")}"));

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(rows)
            .Header("[green]Import Complete[/]")
            .Border(BoxBorder.Rounded));
    }

    private static int HandleMultiSource(ClippingsImportOutcome outcome)
    {
        var rows = new List<IRenderable>();
        foreach (var source in outcome.SourceOutcomes)
        {
            var name = Markup.Escape(source.SourceName ?? "Source");
            switch (source.Status)
            {
                case ClippingsImportStatus.Succeeded:
                    rows.Add(new Markup(
                        $"[green]✓[/] [bold]{name}[/]: {source.Response!.HighlightsParsed} parsed, " +
                        $"[bold]{source.Response.NewHighlights}[/] new ([grey]{source.Response.DuplicateHighlights} duplicates skipped[/])"));
                    break;

                case ClippingsImportStatus.NoHighlightsFound:
                    rows.Add(new Markup($"[yellow]•[/] [bold]{name}[/]: no highlights found"));
                    break;

                default:
                    rows.Add(new Markup($"[red]✗[/] [bold]{name}[/]: {Markup.Escape(source.Message ?? "import failed")}"));
                    break;
            }
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(new Rows(rows))
            .Header(outcome.SourceOutcomes.All(s => s.IsSuccessful) ? "[green]Import Complete[/]" : "Import results")
            .Border(BoxBorder.Rounded));

        // Empty sources are successful only when no source failed; an actual import also
        // makes the run successful even if another source failed.
        var allSucceeded = outcome.SourceOutcomes.All(source => source.IsSuccessful);
        var importedAny = outcome.SourceOutcomes.Any(source => source.Status == ClippingsImportStatus.Succeeded);
        return allSucceeded || importedAny ? 0 : 1;
    }
}
