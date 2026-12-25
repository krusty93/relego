namespace Relego.Server.Parsing;

/// <summary>
/// The complete output of parsing a highlight export.
/// </summary>
/// <remarks>
/// Every entry read has exactly one outcome, so <see cref="TotalEntriesProcessed"/> equals the
/// annotations in <see cref="Books"/> plus <see cref="NotesAttached"/>,
/// <see cref="DuplicatesRemoved"/>, <see cref="EntriesIgnored"/> and <see cref="EntriesSkipped"/>.
/// </remarks>
/// <param name="Books">Books with at least one annotation.</param>
/// <param name="TotalEntriesProcessed">Entries read from the export; blank clippings are not entries.</param>
/// <param name="DuplicatesRemoved">Entries dropped because the export already holds the same passage or note.</param>
public record ParseResult(
    IReadOnlyList<ParsedBook> Books,
    int TotalEntriesProcessed,
    int DuplicatesRemoved)
{
    /// <summary>Notes merged into the passage they annotate instead of becoming annotations of their own.</summary>
    public int NotesAttached { get; init; }

    /// <summary>Entries that carry nothing to import by design: bookmarks, Kobo dog-ears and hidden rows.</summary>
    public int EntriesIgnored { get; init; }

    /// <summary>Entries skipped or imported with a caveat, in entry order.</summary>
    public IReadOnlyList<EntryDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Entries not imported because they could not be read.</summary>
    public int EntriesSkipped => Diagnostics.Count(diagnostic => diagnostic.Outcome == EntryDiagnosticOutcome.Skipped);

    /// <summary>Entries imported with a caveat.</summary>
    public int Warnings => Diagnostics.Count(diagnostic => diagnostic.Outcome == EntryDiagnosticOutcome.Warning);
}
