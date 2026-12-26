namespace Relego.Server.Parsing;

/// <summary>Whether a diagnosed entry was left out of the import or imported with a caveat.</summary>
public enum EntryDiagnosticOutcome
{
    /// <summary>The entry could not be read and was not imported.</summary>
    Skipped,

    /// <summary>The entry was imported, but part of it could not be read.</summary>
    Warning,
}

/// <summary>
/// Why one entry of an export was skipped or imported with a caveat. It never carries the book,
/// the passage or the note, so it is safe to return to the client and to log.
/// </summary>
/// <param name="Entry">1-based entry number in the export, or <c>null</c> when the source has no entry order.</param>
/// <param name="Outcome">Whether the entry was skipped or imported with a caveat.</param>
/// <param name="Reason">Stable reason code from <see cref="EntryDiagnosticReasons"/>.</param>
public sealed record EntryDiagnostic(int? Entry, EntryDiagnosticOutcome Outcome, string Reason);

/// <summary>The stable reason codes an import reports, and the guidance shown for each.</summary>
public static class EntryDiagnosticReasons
{
    /// <summary>A clipping without a header line under the book title.</summary>
    public const string MissingMetadata = "missing-metadata";

    /// <summary>A clipping whose header line is in no recognized format.</summary>
    public const string HeaderUnreadable = "header-unreadable";

    /// <summary>A highlight with no passage.</summary>
    public const string EmptyHighlight = "empty-highlight";

    /// <summary>A note with no text.</summary>
    public const string EmptyNote = "empty-note";

    /// <summary>An annotation with neither a passage nor a note.</summary>
    public const string EmptyAnnotation = "empty-annotation";

    /// <summary>A Kobo annotation whose book is no longer in the library.</summary>
    public const string KoboNoBook = "kobo-no-book";

    /// <summary>A Kobo annotation with no passage or note Relego can import.</summary>
    public const string KoboTextless = "kobo-textless";

    /// <summary>An entry imported without a date because its date could not be read.</summary>
    public const string DateUnreadable = "date-unreadable";

    /// <summary>Explains a reason code in terms the reader can act on.</summary>
    /// <param name="reason">Reason code from this class.</param>
    /// <returns>One sentence describing what was wrong with the entry.</returns>
    public static string Describe(string reason) => reason switch
    {
        MissingMetadata => "The clipping has no header line under the book title.",
        HeaderUnreadable => "The header line under the book title is not in a recognized Kindle format.",
        EmptyHighlight => "The highlight has no text.",
        EmptyNote => "The note has no text.",
        EmptyAnnotation => "The annotation has neither a passage nor a note.",
        KoboNoBook => "The annotation belongs to a book that is no longer in the Kobo library.",
        KoboTextless => "The annotation has no text Relego can import, such as a handwritten markup.",
        DateUnreadable => "The date could not be read, so the entry was imported without one.",
        _ => "The entry could not be read.",
    };
}
