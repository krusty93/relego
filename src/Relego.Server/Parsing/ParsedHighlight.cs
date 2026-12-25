namespace Relego.Server.Parsing;

/// <summary>
/// A single parsed annotation: a passage, the reader's note on it, and where it sits in the source.
/// </summary>
/// <param name="Text">Passage text; empty for an annotation that is only a note.</param>
/// <param name="Location">Location as written in the source, or <c>null</c>.</param>
/// <param name="AddedOn">Original clipping timestamp, or <c>null</c>.</param>
/// <param name="Note">Reader note with its markers intact, or <c>null</c>.</param>
/// <param name="Position">Reading position reported by the source, or <c>null</c>.</param>
/// <param name="Entry">
/// 1-based number of the entry the annotation was read from, or <c>null</c> when the source has no
/// entry order. An attached note's entry is counted in <see cref="ParseResult.NotesAttached"/>.
/// </param>
/// <param name="AttachedNotes">
/// The note entries merged into this passage by position, superseded versions included, or
/// <c>null</c> when none were. Storage uses them to retire the annotations an earlier import made of
/// those notes when it could not attach them.
/// </param>
public record ParsedHighlight(
    string Text,
    string? Location,
    DateTimeOffset? AddedOn,
    string? Note = null,
    string? Position = null,
    int? Entry = null,
    IReadOnlyList<AttachedNote>? AttachedNotes = null);

/// <summary>A note entry merged into a passage, as the export wrote it.</summary>
/// <param name="Note">Note text with its markers intact.</param>
/// <param name="Location">The note's location as written in the export.</param>
public sealed record AttachedNote(string Note, string Location);
