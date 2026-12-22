using Relego.Server.Annotations;
using Relego.Server.Data;
using Relego.Server.Models;

namespace Relego.Server.Services;

public sealed class HighlightSelectionService(
    RecapRepository recapRepository,
    AnnotationContextService annotationContext)
{
    private const string NoteSeparator = " … ";

    public async Task<IReadOnlyList<SelectionCandidate>> SelectAsync(
        int userId,
        Settings settings,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var candidates = await recapRepository.SelectCandidatesAsync(userId, cancellationToken);
        var bookIds = candidates.Select(candidate => candidate.BookId).Distinct().ToArray();
        var stitches = await annotationContext.GetStitchesAsync(userId, bookIds, cancellationToken);

        return Stitch(candidates, stitches)
            .Select(c => c with { Score = ComputeScore(c, now) })
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.CreatedAt)
            .Take(settings.Count)
            .ToList();
    }

    internal static int ComputeScore(SelectionCandidate candidate, DateTimeOffset now)
    {
        var reference = candidate.LastSeen ?? DateTimeOffset.MinValue;
        var ageInDays = (int)(now - reference).TotalDays;
        return ageInDays + candidate.Weight;
    }

    // A stitched passage competes for one slot as a whole: its included fragments collapse into
    // one candidate carrying the builder's joined text, so the recap never splits a passage.
    // The passage scores as its strongest fragment (highest weight) and its most recent delivery
    // (latest last_seen), so adding a fresh fragment does not resend a passage seen yesterday.
    private static IEnumerable<SelectionCandidate> Stitch(
        IReadOnlyList<SelectionCandidate> candidates,
        StitchIndex stitches)
    {
        var byId = candidates.ToDictionary(candidate => candidate.Id);
        var stitched = new HashSet<int>();
        var passages = new List<SelectionCandidate>();

        foreach (var passage in stitches.Passages)
        {
            var members = passage.Fragments
                .Select(fragment => byId.GetValueOrDefault(fragment.Id))
                .OfType<SelectionCandidate>()
                .ToList();

            if (members.Count == 0)
                continue;

            stitched.UnionWith(members.Select(member => member.Id));

            if (passage.Text is null)
                continue;

            var notes = members
                .Select(member => member.Note)
                .Where(note => !string.IsNullOrWhiteSpace(note))
                .ToList();

            passages.Add(members[0] with
            {
                Text = passage.Text,
                Note = notes.Count == 0 ? null : string.Join(NoteSeparator, notes),
                Weight = members.Max(member => member.Weight),
                LastSeen = members.Max(member => member.LastSeen),
                CreatedAt = members.Max(member => member.CreatedAt),
                FragmentIds = [.. members.Select(member => member.Id)],
            });
        }

        return candidates.Where(candidate => !stitched.Contains(candidate.Id)).Concat(passages);
    }
}
