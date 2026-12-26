using Relego.Server.Annotations;

namespace Relego.Server.Parsing;

/// <summary>
/// Shared normalization for highlight sources. Extracted verbatim from
/// <see cref="ClippingsParser"/> so every source (Kindle, Kobo, …) emits an
/// identical <see cref="ParseResult"/> shape. Pure, no I/O.
/// </summary>
internal static class HighlightAggregator
{
    /// <summary>
    /// Attaches reader notes to the passages they annotate, deduplicates, groups by
    /// <c>(Title, Author)</c> preserving first-seen order, excludes empty books, and reports counts.
    /// </summary>
    /// <remarks>
    /// A note is attached to a passage by source position, never by note text. Kindle writes a note
    /// at one position and its passage as a range, such as <c>Location 1234</c> and
    /// <c>Location 1232-1234</c>, so a note attaches to a passage of the same counter whose range
    /// contains it: the passage that ends at the note first, then one that starts at it, then the
    /// narrowest, then the one dated closest to the note, then the first in the export. A passage
    /// carries one note; when notes at different positions choose the same passage, the one anchored
    /// at its end wins, then the one dated closest to it, then the first, and the others stay notes
    /// of their own. Of several notes at one position the latest dated one wins, an undated note
    /// never replaces a dated one, and the superseded ones count as duplicates when the winner
    /// attaches. A source that reports no position (Kobo) is matched on the passage the clipping is
    /// anchored to instead. A note that attaches to no passage becomes its own annotation, keeping
    /// its anchored text when the source reports one; when the source wrote a position Relego cannot
    /// read, the note is also reported, because it may belong to a stored passage. Every clipping
    /// gets exactly one outcome: a bookmark is ignored, a highlight or note with no text is skipped
    /// with a diagnostic, and the rest are annotations, attached notes or duplicates.
    /// </remarks>
    /// <param name="clippings">Raw clippings produced by a source.</param>
    /// <param name="totalEntriesProcessed">
    /// The number of rows/entries considered (including skipped ones), supplied by
    /// each source since skipped rows are not present in <paramref name="clippings"/>.
    /// </param>
    /// <param name="entriesIgnored">Entries the source already set aside as carrying nothing to import.</param>
    /// <param name="diagnostics">Entries the source already skipped or read with a caveat.</param>
    /// <returns>The books and the outcome of every entry considered.</returns>
    public static ParseResult Aggregate(
        IReadOnlyList<RawClipping> clippings,
        int totalEntriesProcessed,
        int entriesIgnored = 0,
        IReadOnlyList<EntryDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(clippings);

        var duplicatesRemoved = 0;
        var notesAttached = 0;
        var ignored = entriesIgnored;
        var allDiagnostics = new List<EntryDiagnostic>(diagnostics ?? []);
        var bookOrder = new List<(string Title, string? Author)>();
        var bookGroups = new Dictionary<(string Title, string? Author), List<ClipGroup>>();
        var groupLookup = new Dictionary<GroupKey, ClipGroup>();
        var order = 0;

        foreach (var clip in clippings)
        {
            var bookKey = (clip.Title, clip.Author);
            if (!bookGroups.TryGetValue(bookKey, out var groups))
            {
                groups = [];
                bookGroups[bookKey] = groups;
                bookOrder.Add(bookKey);
            }

            if (clip.IsBookmark)
            {
                ignored++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(clip.Text) && string.IsNullOrWhiteSpace(clip.Note))
            {
                var reason = clip.Note is null ? EntryDiagnosticReasons.EmptyHighlight : EntryDiagnosticReasons.EmptyNote;
                allDiagnostics.Add(new EntryDiagnostic(clip.Entry, EntryDiagnosticOutcome.Skipped, reason, clip.Title, clip.Author));
                continue;
            }

            var position = SourcePosition.Parse(clip.Location);

            if (!string.IsNullOrWhiteSpace(clip.Note)
                && !string.IsNullOrWhiteSpace(clip.Location)
                && position.Start is null)
            {
                allDiagnostics.Add(new EntryDiagnostic(
                    clip.Entry,
                    EntryDiagnosticOutcome.Warning,
                    EntryDiagnosticReasons.NotePositionUnreadable,
                    clip.Title,
                    clip.Author));
            }

            // A position counter identifies the passage; a source that reports none (Kobo) is
            // identified by the passage the clipping is anchored to, so a note row still finds the
            // passage it belongs to.
            var groupKey = position.Start is not null
                ? new GroupKey(clip.Title, clip.Author, position.Kind, position.Start, null)
                : new GroupKey(clip.Title, clip.Author, null, null, clip.Text);

            if (!groupLookup.TryGetValue(groupKey, out var group))
            {
                group = new ClipGroup(position);
                groupLookup[groupKey] = group;
                groups.Add(group);
            }

            if (!group.Add(clip, position, order++))
                duplicatesRemoved++;
        }

        var books = new List<ParsedBook>(bookOrder.Count);
        foreach (var bookKey in bookOrder)
        {
            var groups = bookGroups[bookKey];
            AttachNotesByContainment(groups);

            var highlights = new List<ParsedHighlight>();
            foreach (var group in groups)
                group.Emit(highlights, ref duplicatesRemoved, ref notesAttached);

            if (highlights.Count > 0)
                books.Add(new ParsedBook(bookKey.Title, bookKey.Author, highlights));
        }

        return new ParseResult(books, totalEntriesProcessed, duplicatesRemoved)
        {
            NotesAttached = notesAttached,
            EntriesIgnored = ignored,
            Diagnostics = [.. allDiagnostics.OrderBy(diagnostic => diagnostic.Entry ?? int.MaxValue)],
        };
    }

    /// <summary>
    /// Gives each positioned note group's latest note to the passage of the same book whose range
    /// contains the note's position, settling passages that several notes choose.
    /// </summary>
    /// <param name="groups">The groups of one book.</param>
    private static void AttachNotesByContainment(List<ClipGroup> groups)
    {
        var passages = groups
            .Where(group => group.Position.Start is not null)
            .SelectMany(group => group.Passages)
            .ToList();

        if (passages.Count == 0)
            return;

        foreach (var group in groups)
        {
            if (group.Position.Start is not { } at || group.LatestNote is not { } note)
                continue;

            var best = passages
                .Where(passage => Contains(passage.Position, group.Position.Kind, at))
                .OrderBy(passage => Anchoring(passage.Position, at))
                .ThenBy(passage => passage.Position.End - passage.Position.Start)
                .ThenBy(passage => DateDistance(passage.Clip.AddedOn, note.AddedOn))
                .ThenBy(passage => passage.Order)
                .FirstOrDefault();

            if (best is null)
                continue;

            if (best.NoteGroup is { } incumbent && !Outranks(group, incumbent, best))
                continue;

            best.NoteGroup = group;
        }

        foreach (var passage in passages)
        {
            if (passage.NoteGroup is not { } owner)
                continue;

            passage.Note = owner.LatestNote!.Note;
            owner.NoteAttached = true;
        }
    }

    private static bool Contains(SourcePosition passage, string? kind, int at) =>
        string.Equals(passage.Kind, kind, StringComparison.Ordinal)
        && passage.Start <= at
        && at <= passage.End;

    /// <summary>How closely a note's position is tied to a passage: its end, its start, or inside it.</summary>
    private static int Anchoring(SourcePosition passage, int at) =>
        passage.End == at ? 0 : passage.Start == at ? 1 : 2;

    private static long DateDistance(DateTimeOffset? first, DateTimeOffset? second) =>
        first is { } a && second is { } b ? Math.Abs((a - b).Ticks) : long.MaxValue;

    /// <summary>Whether a note group has a stronger claim on a passage than the group holding it.</summary>
    private static bool Outranks(ClipGroup challenger, ClipGroup incumbent, PassageSlot passage)
    {
        var challengerAnchoring = Anchoring(passage.Position, challenger.Position.Start!.Value);
        var incumbentAnchoring = Anchoring(passage.Position, incumbent.Position.Start!.Value);
        if (challengerAnchoring != incumbentAnchoring)
            return challengerAnchoring < incumbentAnchoring;

        return DateDistance(passage.Clip.AddedOn, challenger.LatestNote!.AddedOn)
            < DateDistance(passage.Clip.AddedOn, incumbent.LatestNote!.AddedOn);
    }

    /// <summary>What makes two clippings describe the same annotation in a book.</summary>
    /// <param name="Title">Book title.</param>
    /// <param name="Author">Book author, or <c>null</c>.</param>
    /// <param name="PositionKind">Position counter kind, or <c>null</c>.</param>
    /// <param name="PositionStart">Leading number of the position, or <c>null</c>.</param>
    /// <param name="AnchoredText">
    /// For a source that reports no position, the passage a clipping is anchored to; <c>null</c>
    /// when the position identifies the group instead.
    /// </param>
    private readonly record struct GroupKey(
        string Title,
        string? Author,
        string? PositionKind,
        int? PositionStart,
        string? AnchoredText);

    /// <summary>A passage read from the export, and the note it ends up carrying.</summary>
    /// <param name="Clip">The passage clipping.</param>
    /// <param name="Position">Its parsed source position.</param>
    /// <param name="Order">Its place among the clippings read.</param>
    private sealed record PassageSlot(RawClipping Clip, SourcePosition Position, int Order)
    {
        /// <summary>The note group whose latest note this passage carries, if any.</summary>
        public ClipGroup? NoteGroup { get; set; }

        /// <summary>The note text attached to the passage, if any.</summary>
        public string? Note { get; set; }
    }

    /// <summary>The clippings that share a book and a source position.</summary>
    /// <param name="position">
    /// The position the group shares; its start is <c>null</c> for a group identified by the
    /// anchored passage.
    /// </param>
    private sealed class ClipGroup(SourcePosition position)
    {
        private readonly List<PassageSlot> _passages = [];
        private readonly List<RawClipping> _notes = [];
        private readonly HashSet<string> _passageTexts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _noteTexts = new(StringComparer.Ordinal);

        /// <summary>The position the group shares.</summary>
        public SourcePosition Position { get; } = position;

        /// <summary>The distinct passages in the group, in the order read.</summary>
        public IReadOnlyList<PassageSlot> Passages => _passages;

        /// <summary>
        /// The note that speaks for the group: the latest dated one, or the last one read when none
        /// is dated. An undated note never replaces a dated one, since it cannot be shown to be newer.
        /// </summary>
        public RawClipping? LatestNote => _notes.Count == 0
            ? null
            : _notes.OrderBy(note => note.AddedOn is not null).ThenBy(note => note.AddedOn).Last();

        /// <summary>The group's notes as the export wrote them, for the passage that took them.</summary>
        /// <returns>Every note in the group with its location.</returns>
        public IReadOnlyList<AttachedNote> AttachedNotes() =>
            [.. _notes.Select(note => new AttachedNote(note.Note!, note.Location!))];

        /// <summary>Whether <see cref="LatestNote"/> was attached to a passage by position.</summary>
        public bool NoteAttached { get; set; }

        /// <summary>Adds a clipping, or reports that an identical one is already in the group.</summary>
        /// <param name="clip">Clipping to add.</param>
        /// <param name="clipPosition">The clipping's parsed position.</param>
        /// <param name="order">The clipping's place among the clippings read.</param>
        /// <returns><c>false</c> when the group already holds an identical passage or note.</returns>
        public bool Add(RawClipping clip, SourcePosition clipPosition, int order)
        {
            var note = string.IsNullOrWhiteSpace(clip.Note) ? null : clip.Note;

            if (note is not null)
            {
                // A note is never a passage of its own: it belongs to the passage it is matched to,
                // and keeps its anchored text only for the case where it matches none.
                if (!_noteTexts.Add(note))
                    return false;

                _notes.Add(clip);
                return true;
            }

            if (!_passageTexts.Add(clip.Text))
                return false;

            _passages.Add(new PassageSlot(clip, clipPosition, order));
            return true;
        }

        /// <summary>Turns the group into annotations.</summary>
        /// <param name="highlights">Annotations emitted so far, appended to in reading order.</param>
        /// <param name="duplicatesRemoved">Running count of entries discarded as duplicates.</param>
        /// <param name="notesAttached">Running count of notes merged into a passage.</param>
        public void Emit(List<ParsedHighlight> highlights, ref int duplicatesRemoved, ref int notesAttached)
        {
            if (Position.Start is null)
                MatchByAnchoredText();

            foreach (var passage in _passages)
            {
                var clip = passage.Clip;
                highlights.Add(new ParsedHighlight(
                    clip.Text, clip.Location, clip.AddedOn, passage.Note, clip.Location, clip.Entry, passage.NoteGroup?.AttachedNotes()));
            }

            if (_notes.Count == 0)
                return;

            if (NoteAttached)
            {
                // The latest note is the annotation; every other note at its position was superseded.
                notesAttached++;
                duplicatesRemoved += _notes.Count - 1;
                return;
            }

            // No passage took the note, so the note becomes the annotation. A Kobo note carries its
            // anchored passage as text; a Kindle note carries none.
            foreach (var note in _notes)
                highlights.Add(new ParsedHighlight(note.Text, note.Location, note.AddedOn, note.Note, note.Location, note.Entry));
        }

        /// <summary>Attaches the latest note to the group's first passage, which shares its anchored text.</summary>
        private void MatchByAnchoredText()
        {
            if (_passages.Count == 0 || LatestNote is not { } note)
                return;

            _passages[0].Note = note.Note;
            NoteAttached = true;
        }
    }
}
