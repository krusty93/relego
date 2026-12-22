using Relego.Server.Annotations;

namespace Relego.Server.Services;

public sealed record SelectionCandidate(
    int Id,
    string Text,
    string BookTitle,
    string? AuthorName,
    int Weight,
    DateTimeOffset? LastSeen,
    DateTimeOffset CreatedAt,
    int Score,
    string? Note = null)
{
    private readonly IReadOnlyList<int>? _fragmentIds;

    public int BookId { get; init; }
    public AnnotationContext? Chapter { get; init; }

    /// <summary>
    /// Annotations this candidate delivers: every included fragment of a stitched passage, or the
    /// candidate's own id for a single annotation. Each is marked delivered when delivery succeeds.
    /// </summary>
    public IReadOnlyList<int> FragmentIds
    {
        get => _fragmentIds ?? [Id];
        init => _fragmentIds = value;
    }
}
