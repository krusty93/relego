namespace Relego.Core.Contracts;

/// <summary>
/// Outcome of a file upload import (<c>POST /imports</c>).
/// </summary>
public sealed record ImportResponse
{
    /// <summary>Source that produced the file: <c>kindle</c> or <c>kobo</c>.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Human-readable source name, e.g. <c>Kindle</c>.</summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>Original file name as uploaded.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Number of distinct books found in the uploaded file.</summary>
    public int BooksParsed { get; set; }

    /// <summary>Number of highlights found in the uploaded file after in-file deduplication.</summary>
    public int HighlightsParsed { get; set; }

    /// <summary>
    /// Number of entries read from the file. Every entry has exactly one outcome, so this equals
    /// <see cref="NewHighlights"/> + <see cref="DuplicateHighlights"/> + <see cref="NotesAttached"/> +
    /// <see cref="DuplicatesInFile"/> + <see cref="EntriesIgnored"/> + <see cref="EntriesSkipped"/>.
    /// </summary>
    public int EntriesProcessed { get; set; }

    /// <summary>Number of entries dropped as duplicates within the file itself.</summary>
    public int DuplicatesInFile { get; set; }

    /// <summary>Number of highlights stored as new records.</summary>
    public int NewHighlights { get; set; }

    /// <summary>Number of highlights skipped because they already existed.</summary>
    public int DuplicateHighlights { get; set; }

    /// <summary>Number of new book records created.</summary>
    public int NewBooks { get; set; }

    /// <summary>Number of new author records created.</summary>
    public int NewAuthors { get; set; }

    /// <summary>Number of notes stored on the passage they annotate rather than as annotations of their own.</summary>
    public int NotesAttached { get; set; }

    /// <summary>
    /// Number of notes an earlier import stored on their own, because it could not tell which
    /// passage they annotate, that this import moved onto their passage. Not an entry outcome.
    /// </summary>
    public int NotesReattached { get; set; }

    /// <summary>Number of entries that carry nothing to import, such as bookmarks.</summary>
    public int EntriesIgnored { get; set; }

    /// <summary>Number of entries that could not be read and were not imported.</summary>
    public int EntriesSkipped { get; set; }

    /// <summary>Number of entries imported with a caveat, such as an unreadable date.</summary>
    public int Warnings { get; set; }

    /// <summary>Skipped entries and warnings grouped by reason; empty when every entry was read in full.</summary>
    public List<ImportDiagnostic> Diagnostics { get; set; } = [];
}
