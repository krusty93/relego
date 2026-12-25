using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Relego.Server.Parsing.Locales;

/// <summary>The kind of annotation a <c>My Clippings.txt</c> header announces.</summary>
public enum KindleEntryType
{
    /// <summary>A highlighted passage.</summary>
    Highlight,

    /// <summary>A note typed at a position.</summary>
    Note,

    /// <summary>A bookmark, which carries no text.</summary>
    Bookmark,
}

/// <summary>What the header line of a <c>My Clippings.txt</c> entry says about the entry.</summary>
/// <param name="Type">The kind of annotation.</param>
/// <param name="Position">
/// The position exactly as the device wrote it, such as <c>pagina 12 | posizione 100-102</c>;
/// <c>null</c> when the header names none.
/// </param>
/// <param name="DateText">
/// The date as the device wrote it, such as <c>lunedì 2 marzo 2026 20:41:00</c>; <c>null</c> when
/// the header has no date part.
/// </param>
public sealed record KindleHeader(KindleEntryType Type, string? Position, string? DateText);

/// <summary>
/// Reads the header line of a <c>My Clippings.txt</c> entry in any language of the Kindle locale
/// table (ADR-012) by its structure rather than by one pattern per language: a leading dash, an
/// entry-type word joined to a position, and an added-on part after the last <c>|</c>. Every
/// language a device writes is recognized in every entry, so one file may mix languages.
/// </summary>
public static class KindleHeaderReader
{
    private static readonly SearchValues<char> Invisible = SearchValues.Create(
        "\uFEFF\u200E\u200F\u061C\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069");

    /// <summary>Reads a header line with the embedded locale table.</summary>
    /// <param name="line">The second line of an entry, under the book title.</param>
    /// <param name="header">What the header says, when it is read.</param>
    /// <param name="failureReason">
    /// <see cref="EntryDiagnosticReasons.UnknownEntryType"/> when the header has a date part but no
    /// entry-type word Relego knows, otherwise <see cref="EntryDiagnosticReasons.HeaderUnreadable"/>.
    /// </param>
    /// <returns><c>false</c> when the line is not a header Relego can read.</returns>
    public static bool TryRead(
        string? line,
        [NotNullWhen(true)] out KindleHeader? header,
        [NotNullWhen(false)] out string? failureReason) =>
        TryRead(line, KindleLocaleTable.Default, out header, out failureReason);

    /// <summary>Reads a header line with the strings of a given locale table.</summary>
    /// <param name="line">The second line of an entry, under the book title.</param>
    /// <param name="table">The locale table supplying type words, connectors and added-on phrases.</param>
    /// <param name="header">What the header says, when it is read.</param>
    /// <param name="failureReason">The reason code when the header is not read.</param>
    /// <returns><c>false</c> when the line is not a header Relego can read.</returns>
    internal static bool TryRead(
        string? line,
        KindleLocaleTable table,
        [NotNullWhen(true)] out KindleHeader? header,
        [NotNullWhen(false)] out string? failureReason)
    {
        header = null;
        failureReason = EntryDiagnosticReasons.HeaderUnreadable;

        var text = RemoveInvisible(line ?? string.Empty).Trim();
        if (text.Length == 0 || text[0] is not ('-' or '\u2013' or '\u2014'))
            return false;

        text = text[1..].TrimStart();
        var (bodyLength, dateText) = FindDate(text, table);
        var body = text[..bodyLength];

        if (!TryFindType(body, table, out var type, out var keywordStart, out var keywordEnd))
        {
            if (bodyLength < text.Length)
                failureReason = EntryDiagnosticReasons.UnknownEntryType;

            return false;
        }

        var position = ReadPositionAfterType(body[keywordEnd..], table)
            ?? ReadPositionBeforeType(body[..keywordStart], table);

        header = new KindleHeader(type, position, dateText);
        failureReason = null;
        return true;
    }

    /// <summary>
    /// Whether a line is the <c>==========</c> line that ends an entry, ignoring surrounding
    /// whitespace and byte-order marks.
    /// </summary>
    /// <param name="line">A line of the file.</param>
    /// <returns><c>true</c> for an entry separator.</returns>
    public static bool IsSeparator(string line) =>
        line.AsSpan().Trim().Trim('\uFEFF').Trim().SequenceEqual("==========");

    private static string RemoveInvisible(string line)
    {
        if (line.AsSpan().IndexOfAny(Invisible) < 0)
            return line;

        return string.Concat(line.Where(character => !Invisible.Contains(character)));
    }

    /// <summary>
    /// Finds the added-on part: the last <c>|</c> segment opening with an added-on phrase, otherwise
    /// the last one that reads as a date.
    /// </summary>
    /// <returns>Where the part's separator starts, or the text's length when there is none, and the date text.</returns>
    private static (int BodyLength, string? DateText) FindDate(string text, KindleLocaleTable table)
    {
        var separators = new List<int>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is '|' or '\uFF5C')
                separators.Add(index);
        }

        for (var at = separators.Count - 1; at >= 0; at--)
        {
            var segment = text[(separators[at] + 1)..].TrimStart();
            if (TryMatchAddedOn(segment, table, out var phraseLength))
                return (separators[at], TrimDateLead(segment[phraseLength..]));
        }

        for (var at = separators.Count - 1; at >= 0; at--)
        {
            var end = at + 1 < separators.Count ? separators[at + 1] : text.Length;
            var segment = text[(separators[at] + 1)..end].Trim();
            if (KindleDateReader.TryRead(segment, table, out _))
                return (separators[at], segment);
        }

        return (text.Length, null);
    }

    private static bool TryMatchAddedOn(string segment, KindleLocaleTable table, out int length)
    {
        foreach (var phrase in table.AddedOnPhrases)
        {
            if (segment.StartsWith(phrase, StringComparison.OrdinalIgnoreCase) && EndsAtBoundary(segment, phrase.Length))
            {
                length = phrase.Length;
                return true;
            }
        }

        length = 0;
        return false;
    }

    private static string TrimDateLead(string date)
    {
        date = date.TrimStart();
        if (date.Length > 0 && date[0] is ':' or '\uFF1A')
            date = date[1..];

        return date.Trim();
    }

    /// <summary>Finds the earliest entry-type word, preferring the longest at one place.</summary>
    private static bool TryFindType(
        string body,
        KindleLocaleTable table,
        out KindleEntryType type,
        out int start,
        out int end)
    {
        for (var index = 0; index < body.Length; index++)
        {
            foreach (var (keyword, keywordType) in table.TypeKeywords)
            {
                if (keyword.Length <= body.Length - index
                    && body.AsSpan(index, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase)
                    && StartsAtBoundary(body, index)
                    && EndsAtBoundary(body, index + keyword.Length))
                {
                    type = keywordType;
                    start = index;
                    end = index + keyword.Length;
                    return true;
                }
            }
        }

        type = default;
        start = end = 0;
        return false;
    }

    /// <summary>Reads the position following the type word, as in <c>Your Highlight on Location 100-102</c>.</summary>
    private static string? ReadPositionAfterType(string rest, KindleLocaleTable table)
    {
        rest = rest.TrimStart();
        foreach (var connector in table.Connectors)
        {
            if (rest.StartsWith(connector, StringComparison.OrdinalIgnoreCase) && EndsAtBoundary(rest, connector.Length))
            {
                rest = rest[connector.Length..];
                break;
            }
        }

        rest = rest.Trim();
        return rest.Length == 0 ? null : rest;
    }

    /// <summary>
    /// Reads a position written before the type word, as in Japanese <c>位置No. 100-102のハイライト</c>
    /// or Chinese <c>您在位置 #100-102的标注</c>.
    /// </summary>
    private static string? ReadPositionBeforeType(string before, KindleLocaleTable table)
    {
        before = before.Trim();
        if (!before.Any(char.IsDigit))
            return null;

        foreach (var connector in table.Connectors)
        {
            if (before.EndsWith(connector, StringComparison.OrdinalIgnoreCase)
                && StartsAtBoundary(before, before.Length - connector.Length))
            {
                before = before[..^connector.Length].TrimEnd();
                break;
            }
        }

        foreach (var connector in table.Connectors)
        {
            if (before.StartsWith(connector, StringComparison.OrdinalIgnoreCase) && EndsAtBoundary(before, connector.Length))
            {
                before = before[connector.Length..].TrimStart();
                break;
            }
        }

        return before.Length == 0 ? null : before;
    }

    /// <summary>
    /// Whether a word of a spaced script starting at <paramref name="index"/> is not the tail of a
    /// longer word. Chinese and Japanese words need no boundary.
    /// </summary>
    private static bool StartsAtBoundary(string text, int index) =>
        index == 0 || !KindleText.IsSpacedLetter(text[index]) || !char.IsLetter(text[index - 1]);

    /// <summary>
    /// Whether a word of a spaced script ending at <paramref name="end"/> is not the head of a
    /// longer word. A word ending in an apostrophe, such as French <c>à l'</c>, joins the next one.
    /// </summary>
    private static bool EndsAtBoundary(string text, int end) =>
        end >= text.Length || !KindleText.IsSpacedLetter(text[end - 1]) || !char.IsLetter(text[end]);
}
