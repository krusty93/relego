namespace Relego.Server.Models;

/// <summary>
/// Normalized input to storage from either a parsed export or a cloud batch.
/// </summary>
public sealed record SyncRequest
{
    /// <summary>
    /// Books to import in the current sync operation.
    /// </summary>
    public List<SyncBookRequest> Books { get; set; } = [];
}

/// <summary>
/// Represents a parsed book and its highlights in a bulk sync request.
/// </summary>
public sealed record SyncBookRequest
{
    /// <summary>
    /// Book title exactly as parsed from the source.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Author name as parsed from the source, or <c>null</c> when unavailable.
    /// </summary>
    public string? Author { get; set; }

    /// <summary>
    /// Highlights parsed for this book.
    /// </summary>
    public List<SyncHighlightRequest> Highlights { get; set; } = [];

    /// <summary>
    /// When set, an annotation that arrives without a note keeps the note and markers already
    /// stored, because the export may hold a note for it that could not be read. A note that does
    /// arrive still replaces the stored one. Only file imports set it; cloud sync never does.
    /// </summary>
    public bool PreserveSourceOwnedFields { get; set; }
}

/// <summary>
/// Represents a single annotation in a bulk import.
/// </summary>
public sealed record SyncHighlightRequest
{
    /// <summary>
    /// Highlight text content.
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// Original clipping timestamp from the source, when available.
    /// </summary>
    public DateTimeOffset? AddedOn { get; set; }

    /// <summary>
    /// Reader note attached to the passage, markers included, or <c>null</c> when the annotation
    /// carries none. An annotation that is only a note sends <see cref="Text"/> empty.
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// Reading position as reported by the source (for example <c>Location 1234-1236</c>), or
    /// <c>null</c> when the source reports none.
    /// </summary>
    public string? Position { get; set; }

    /// <summary>
    /// The note entries the export attached to this passage by position. An earlier import that
    /// could not attach them stored each as an annotation of its own; storage removes those. Only
    /// file imports set it; cloud sync never does.
    /// </summary>
    public List<SyncAttachedNote> AttachedNotes { get; set; } = [];
}

/// <summary>A note entry attached to a passage, as the export wrote it.</summary>
/// <param name="Note">Note text with its markers intact.</param>
/// <param name="Position">The note's position as written in the export.</param>
public sealed record SyncAttachedNote(string Note, string Position);
