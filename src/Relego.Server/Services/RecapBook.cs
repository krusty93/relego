namespace Relego.Server.Services;

internal sealed record RecapBook(string Title, string? Author, IReadOnlyList<RecapChapter> Chapters)
{
    internal static IReadOnlyList<RecapBook> Group(IReadOnlyList<SelectionCandidate> highlights) =>
    [
        .. highlights
            .GroupBy(highlight => (highlight.BookId, highlight.BookTitle, highlight.AuthorName))
            .Select(book => new RecapBook(
                book.Key.BookTitle,
                book.Key.AuthorName,
                [
                    .. book.OrderBy(highlight => highlight.Chapter?.SourceIndex)
                        .GroupBy(highlight => highlight.Chapter?.ChapterId)
                        .Select(chapter => new RecapChapter(
                            chapter.Key is null ? null : string.Join(" › ", chapter.First().Chapter!.ChapterPath),
                            [.. chapter])),
                ])),
    ];
}

internal sealed record RecapChapter(string? Title, IReadOnlyList<SelectionCandidate> Highlights);
