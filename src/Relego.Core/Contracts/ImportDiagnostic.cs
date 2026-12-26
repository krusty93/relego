namespace Relego.Core.Contracts;

/// <summary>
/// Entries of an uploaded file that share one problem. It names entries by number only and never
/// includes book titles, passages or notes.
/// </summary>
public sealed record ImportDiagnostic
{
    /// <summary>Largest number of entry numbers listed per reason.</summary>
    public const int MaxEntriesListed = 20;

    /// <summary><c>skipped</c> when the entries were not imported; <c>warning</c> when they were imported with a caveat.</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>Stable reason code, for example <c>header-unreadable</c>.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>What was wrong with the entries, in terms the reader can act on.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Number of entries with this outcome and reason.</summary>
    public int Count { get; set; }

    /// <summary>
    /// 1-based numbers of the first entries affected, at most <see cref="MaxEntriesListed"/>; empty
    /// when the source has no entry order, such as a Kobo database.
    /// </summary>
    public List<int> Entries { get; set; } = [];
}
