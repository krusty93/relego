using System.Data;
using Dapper;
using Relego.Server.Annotations;
using Relego.Server.Models;
using Relego.Server.Parsing;

namespace Relego.Server.Data;

public sealed class SyncRepository(IDbConnection connection)
{
    /// <summary>Author name stored when a source reports none: the single author row with no name.</summary>
    /// <param name="author">Author as reported by the source, or <c>null</c>.</param>
    /// <returns>The author as reported, or <c>null</c> when the source reported none.</returns>
    public static string? ResolveAuthorName(string? author) =>
        string.IsNullOrWhiteSpace(author) ? null : author;

    public async Task<SyncResponse> ImportAsync(int userId, SyncRequest request)
    {
        var response = new SyncResponse();
        var importTime = DateTimeOffset.UtcNow.ToString("o");

        using var transaction = connection.BeginTransaction();

        foreach (var book in request.Books)
        {
            var authorName = ResolveAuthorName(book.Author);

            var newAuthors = await connection.ExecuteAsync(
                "INSERT OR IGNORE INTO authors (name) VALUES (@Name)",
                new { Name = authorName }, transaction);
            response.NewAuthors += newAuthors;

            var authorId = await connection.QuerySingleAsync<int>(
                "SELECT id FROM authors WHERE name IS @Name",
                new { Name = authorName }, transaction);

            var newBooks = await connection.ExecuteAsync(
                "INSERT OR IGNORE INTO books (user_id, author_id, title) VALUES (@UserId, @AuthorId, @Title)",
                new { UserId = userId, AuthorId = authorId, Title = book.Title }, transaction);
            response.NewBooks += newBooks;

            var bookId = await connection.QuerySingleAsync<int>(
                "SELECT id FROM books WHERE user_id = @UserId AND author_id = @AuthorId AND title = @Title",
                new { UserId = userId, AuthorId = authorId, Title = book.Title }, transaction);

            foreach (var highlight in book.Highlights)
            {
                var text = highlight.Text ?? string.Empty;
                var position = string.IsNullOrWhiteSpace(highlight.Position) ? null : highlight.Position.Trim();
                var markers = AnnotationMarkerParser.Parse(highlight.Note);

                var note = text.Length == 0 && !string.IsNullOrWhiteSpace(highlight.Note)
                    ? NoteOnlyForm(highlight.Note)
                    : markers.Note;

                if (text.Length > 0)
                    response.NotesReattached += await RemoveNotesStoredAloneAsync(userId, bookId, highlight.AttachedNotes, transaction);

                var sourcePosition = SourcePosition.Parse(position);

                // An annotation arriving without a note from a book whose export held an unreadable
                // entry may have lost its note to that entry, so the stored one is kept.
                var keepStoredNote = book.PreserveSourceOwnedFields && string.IsNullOrWhiteSpace(highlight.Note);
                var annotation = new
                {
                    UserId = userId,
                    BookId = bookId,
                    Text = text,
                    Note = note,
                    HeadingLevel = markers.HeadingLevel,
                    StitchLevel = markers.StitchLevel,
                    Tags = markers.Tags.Count == 0 ? null : string.Join(' ', markers.Tags),
                    Position = position,
                    PositionStart = sourcePosition.Start,
                    PositionKind = sourcePosition.Kind,
                    AddedOn = highlight.AddedOn?.ToString("o"),
                    CreatedAt = importTime
                };

                var existingId = await connection.QuerySingleOrDefaultAsync<int?>(
                    """
                    SELECT id FROM highlights
                    WHERE user_id = @UserId
                      AND book_id = @BookId
                      AND (
                            (text <> '' AND text = @Text AND coalesce(source_position, '') = coalesce(@Position, ''))
                         OR (text = '' AND @Text = '' AND coalesce(note, '') = coalesce(@Note, ''))
                          )
                    LIMIT 1
                    """,
                    annotation,
                    transaction);

                if (existingId is null)
                {
                    await connection.ExecuteAsync(
                        """
                        INSERT INTO highlights (user_id, book_id, text, weight, excluded, delivery_count, created_at,
                                                note, heading_level, stitch_level, tags, source_position, position_start,
                                                position_kind, added_on)
                        VALUES (@UserId, @BookId, @Text, 3, 0, 0, @CreatedAt,
                                @Note, @HeadingLevel, @StitchLevel, @Tags, @Position, @PositionStart,
                                @PositionKind, @AddedOn)
                        """,
                        annotation,
                        transaction);

                    response.NewHighlights++;
                    continue;
                }

                // Re-importing only refreshes what the source said about the annotation; the reader's
                // weight, exclusion, delivery count and last-seen date belong to Relego and are kept.
                // The note and the markers it carries are source-owned, so an absent value is an
                // answer: removing a marker clears the vocabulary it produced (SC-013, FR-043). The
                // exception is a book whose export held an entry that could not be read (#536).
                await connection.ExecuteAsync(
                    """
                    UPDATE highlights
                    SET note            = CASE WHEN @KeepStoredNote THEN note ELSE @Note END,
                        heading_level   = CASE WHEN @KeepStoredNote THEN heading_level ELSE @HeadingLevel END,
                        stitch_level    = CASE WHEN @KeepStoredNote THEN stitch_level ELSE @StitchLevel END,
                        tags            = CASE WHEN @KeepStoredNote THEN tags ELSE @Tags END,
                        source_position = coalesce(@Position, source_position),
                        position_start  = coalesce(@PositionStart, position_start),
                        position_kind   = coalesce(@PositionKind, position_kind),
                        added_on        = coalesce(@AddedOn, added_on)
                    WHERE id = @Id
                    """,
                    new
                    {
                        annotation.UserId,
                        annotation.BookId,
                        annotation.Text,
                        annotation.Note,
                        annotation.HeadingLevel,
                        annotation.StitchLevel,
                        annotation.Tags,
                        annotation.Position,
                        annotation.PositionStart,
                        annotation.PositionKind,
                        annotation.AddedOn,
                        KeepStoredNote = keepStoredNote,
                        Id = existingId.Value
                    },
                    transaction);

                response.DuplicateHighlights++;
            }
        }

        transaction.Commit();
        return response;
    }

    /// <summary>
    /// The note an annotation that is only a note stores. A note that is nothing but markers leaves
    /// no prose, so the raw note is kept and the row still carries something (a row needs a passage
    /// or a note).
    /// </summary>
    private static string NoteOnlyForm(string rawNote) =>
        AnnotationMarkerParser.Parse(rawNote).Note ?? rawNote.Trim();

    /// <summary>
    /// Removes the note-only annotations an earlier import made of notes that now arrive attached to
    /// their passage (#536). Only rows a file import created are removed: a row a cloud sync
    /// references is left alone.
    /// </summary>
    /// <returns>The number of annotations removed.</returns>
    private async Task<int> RemoveNotesStoredAloneAsync(
        int userId,
        int bookId,
        List<SyncAttachedNote> attachedNotes,
        IDbTransaction transaction)
    {
        var removed = 0;
        foreach (var attached in attachedNotes)
        {
            if (string.IsNullOrWhiteSpace(attached.Note) || string.IsNullOrWhiteSpace(attached.Position))
                continue;

            removed += await connection.ExecuteAsync(
                """
                DELETE FROM highlights
                WHERE user_id = @UserId
                  AND book_id = @BookId
                  AND text = ''
                  AND note = @Note
                  AND source_position = @Position
                  AND NOT EXISTS (SELECT 1 FROM highlight_provenance WHERE highlight_id = highlights.id)
                  AND NOT EXISTS (SELECT 1 FROM sync_book_highlights WHERE highlight_id = highlights.id)
                """,
                new
                {
                    UserId = userId,
                    BookId = bookId,
                    Note = NoteOnlyForm(attached.Note),
                    Position = attached.Position.Trim(),
                },
                transaction);
        }

        return removed;
    }
}
