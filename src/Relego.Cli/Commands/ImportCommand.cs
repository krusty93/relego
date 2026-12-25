using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;
using Relego.Cli.Import;
using Relego.Core.Contracts;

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
            ClippingsImportStatus.NoHighlightsFound => HandleNoHighlights(outcome),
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

    private static int HandleNoHighlights(ClippingsImportOutcome outcome)
    {
        var response = outcome.Response;
        AnsiConsole.MarkupLine(response is { EntriesIgnored: > 0 }
            ? $"[yellow]No highlights found in the source file.[/] [grey]{Plural(response.EntriesIgnored, "entry", "entries")} with nothing to import, such as bookmarks, ignored.[/]"
            : "[yellow]No highlights found in the source file.[/]");
        if (response is not null)
            DisplayDiagnostics(response);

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
        static string Count(int count, string noun, string? plural = null)
            => $"[bold]{count}[/] {(count == 1 ? noun : plural ?? noun + "s")}";

        var response = outcome.Response!;
        var rows = new List<IRenderable>
        {
            new Markup($"[green]✓[/] Detected [bold]{Markup.Escape(response.SourceName)}[/] source"),
            new Markup($"[green]✓[/] Read {Count(response.EntriesProcessed, "entry", "entries")}: {Count(response.HighlightsParsed, "highlight")} from {Count(response.BooksParsed, "book")}"),
            new Markup($"[green]✓[/] {Count(response.NewHighlights, "new highlight")} imported ([grey]{response.DuplicateHighlights} already in Relego[/])"),
        };

        if (response.NotesAttached > 0)
            rows.Add(new Markup($"[green]✓[/] {Count(response.NotesAttached, "note")} added to the highlight {(response.NotesAttached == 1 ? "it annotates" : "they annotate")}"));

        if (response.NotesReattached > 0)
            rows.Add(new Markup(response.NotesReattached == 1
                ? "[green]✓[/] [bold]1[/] note that an earlier import kept on its own moved to the highlight it annotates"
                : $"[green]✓[/] {Count(response.NotesReattached, "note")} that an earlier import kept on their own moved to the highlights they annotate"));

        var setAside = new List<string>();
        if (response.DuplicatesInFile > 0)
            setAside.Add($"{Plural(response.DuplicatesInFile, "repeated entry", "repeated entries")} in the file");
        if (response.EntriesIgnored > 0)
            setAside.Add($"{Plural(response.EntriesIgnored, "entry", "entries")} with nothing to import, such as bookmarks");
        if (setAside.Count > 0)
            rows.Add(new Markup($"[grey]• Ignored {string.Join(" and ", setAside)}[/]"));

        rows.Add(new Markup($"[green]✓[/] {Count(response.NewBooks, "new book")}, {Count(response.NewAuthors, "new author")}"));

        if (response.EntriesSkipped > 0)
            rows.Add(new Markup($"[yellow]![/] {Plural(response.EntriesSkipped, "entry", "entries")} could not be read and {(response.EntriesSkipped == 1 ? "was" : "were")} skipped"));

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(new Rows(rows))
            .Header(response.Diagnostics.Count == 0 ? "[green]Import Complete[/]" : "[yellow]Import Complete, with warnings[/]")
            .Border(BoxBorder.Rounded));

        DisplayDiagnostics(response);
    }

    /// <summary>
    /// Lists what went wrong with skipped entries and entries imported with a caveat, by entry
    /// number so the reader can find them in the file.
    /// </summary>
    private static void DisplayDiagnostics(ImportResponse response, string? sourceName = null)
    {
        if (response.Diagnostics.Count == 0)
            return;

        var prefix = sourceName is null ? string.Empty : $"[bold]{Markup.Escape(sourceName)}[/]: ";
        AnsiConsole.WriteLine();

        foreach (var outcome in new[] { "skipped", "warning" })
        {
            var groups = response.Diagnostics.Where(diagnostic => diagnostic.Outcome == outcome).ToList();
            if (groups.Count == 0)
                continue;

            var total = groups.Sum(group => group.Count);
            AnsiConsole.MarkupLine(outcome == "skipped"
                ? $"[yellow]{prefix}{Plural(total, "entry", "entries")} could not be read and {(total == 1 ? "was" : "were")} skipped:[/]"
                : $"[yellow]{prefix}{Plural(total, "entry", "entries")} {(total == 1 ? "was" : "were")} imported with a caveat:[/]");

            foreach (var group in groups)
                AnsiConsole.MarkupLine($"  [yellow]•[/] {Markup.Escape(group.Message)} [grey]{Markup.Escape(DescribeEntries(group))}[/]");
        }

        if (response.Diagnostics.Any(diagnostic => UnknownFormatReasons.Contains(diagnostic.Reason)))
        {
            AnsiConsole.MarkupLine(
                "[grey]If the file is exactly as the device wrote it, report the device's language at "
                + "https://github.com/Krusty93/relego/issues so Relego can read these entries.[/]");
        }
    }

    private static readonly HashSet<string> UnknownFormatReasons = new(StringComparer.Ordinal)
    {
        "header-unreadable",
        "unknown-entry-type",
    };

    private static string DescribeEntries(ImportDiagnostic diagnostic)
    {
        if (diagnostic.Entries.Count == 0)
            return $"({Plural(diagnostic.Count, "entry", "entries")})";

        var listed = string.Join(", ", diagnostic.Entries);
        var label = diagnostic.Entries.Count == 1 ? "Entry" : "Entries";
        var more = diagnostic.Count - diagnostic.Entries.Count;
        return more > 0 ? $"({label} {listed} and {more} more)" : $"({label} {listed})";
    }

    private static string Plural(int count, string singular, string plural)
        => $"{count} {(count == 1 ? singular : plural)}";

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
                        $"[bold]{source.Response.NewHighlights}[/] new ([grey]{source.Response.DuplicateHighlights} already in Relego[/])"
                        + SkippedSuffix(source.Response)));
                    break;

                case ClippingsImportStatus.NoHighlightsFound:
                    rows.Add(new Markup($"[yellow]•[/] [bold]{name}[/]: no highlights found" + SkippedSuffix(source.Response)));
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

        foreach (var source in outcome.SourceOutcomes.Where(source => source.Response is not null))
            DisplayDiagnostics(source.Response!, source.SourceName ?? source.Response!.SourceName);

        // Empty sources are successful only when no source failed; an actual import also
        // makes the run successful even if another source failed.
        var allSucceeded = outcome.SourceOutcomes.All(source => source.IsSuccessful);
        var importedAny = outcome.SourceOutcomes.Any(source => source.Status == ClippingsImportStatus.Succeeded);
        return allSucceeded || importedAny ? 0 : 1;
    }

    private static string SkippedSuffix(ImportResponse? response)
        => response is { EntriesSkipped: > 0 }
            ? $", [yellow]{Plural(response.EntriesSkipped, "entry", "entries")} skipped[/]"
            : string.Empty;
}
