using System.Globalization;
using Relego.Server.Parsing.Locales;

namespace Relego.Server.Annotations;

/// <summary>
/// A source position read into the counter it uses and the numbers it spans, which are the only
/// comparable parts of values such as <c>Location 1234-1236</c>, <c>page 12 | posizione 100-102</c>
/// or <c>第222页</c>. Page and location words come from the Kindle locale table (ADR-012).
/// </summary>
public readonly record struct SourcePosition
{
    private const int MaxDigits = 9;

    private SourcePosition(string? kind, int? start, int? end)
    {
        Kind = kind;
        Start = start;
        End = end;
    }

    /// <summary><c>location</c>, <c>page</c>, or <c>null</c> when the source names no counter.</summary>
    public string? Kind { get; }

    /// <summary>The first number of the position, or <c>null</c> when it has none, such as a Roman page.</summary>
    public int? Start { get; }

    /// <summary>
    /// The last number of a range such as <c>100-102</c>, with an abbreviated end such as
    /// <c>143-46</c> written out; equal to <see cref="Start"/> for a single position.
    /// </summary>
    public int? End { get; }

    /// <summary>
    /// Reads a raw position. When it names both a page and a location, the location is the counter,
    /// because Kindle locations are finer and every Kindle book has them.
    /// </summary>
    /// <param name="raw">Raw position as reported by the source, or <c>null</c>.</param>
    /// <returns>The parsed position; every part is <c>null</c> when nothing can be read.</returns>
    public static SourcePosition Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return default;

        var table = KindleLocaleTable.Default;
        var text = ToAsciiDigits(raw);
        SourcePosition? page = null;
        SourcePosition? location = null;

        var index = 0;
        while (index < text.Length)
        {
            if (!TryReadKind(table, text, index, out var found, out var next))
            {
                index++;
                continue;
            }

            if (found.Kind == "location")
                location = Prefer(location, found);
            else
                page = Prefer(page, found);
            index = next;
        }

        if (location?.Start is not null || (location is not null && page?.Start is null))
            return location.Value;
        if (page is not null)
            return page.Value;

        var first = SkipMarkers(table, text, 0);
        return TryReadRange(table, text, first, out var start, out var end, out _)
            ? new SourcePosition(null, start, end)
            : default;
    }

    private static SourcePosition Prefer(SourcePosition? current, SourcePosition found) =>
        current is null || (current.Value.Start is null && found.Start is not null) ? found : current.Value;

    private static bool TryReadKind(KindleLocaleTable table, string text, int index, out SourcePosition found, out int next)
    {
        foreach (var pattern in table.PositionPatterns)
        {
            if (TryMatch(table, pattern, text, index, out found, out next))
                return true;
        }

        found = default;
        next = index;
        return false;
    }

    private static bool TryMatch(
        KindleLocaleTable table,
        PositionPattern pattern,
        string text,
        int index,
        out SourcePosition found,
        out int next)
    {
        found = default;
        next = index;

        int cursor;
        if (pattern.Prefix.Length > 0)
        {
            if (!StartsWithWord(text, index, pattern.Prefix))
                return false;
            cursor = SkipMarkers(table, text, index + pattern.Prefix.Length);
        }
        else
        {
            if (!char.IsAsciiDigit(text[index]) || (index > 0 && char.IsAsciiDigit(text[index - 1])))
                return false;
            cursor = index;
        }

        if (!TryReadRange(table, text, cursor, out var start, out var end, out var afterNumber))
        {
            // A page written as a word or a Roman numeral (Cover, xxvii) still names its counter.
            if (pattern.Suffix.Length > 0)
                return false;

            found = new SourcePosition(pattern.Kind, null, null);
            next = SkipWord(text, cursor);
            return true;
        }

        if (pattern.Suffix.Length > 0)
        {
            var suffixAt = SkipWhitespace(text, afterNumber);
            if (!text.AsSpan(suffixAt).StartsWith(pattern.Suffix, StringComparison.OrdinalIgnoreCase))
                return false;
            afterNumber = suffixAt + pattern.Suffix.Length;
        }

        found = new SourcePosition(pattern.Kind, start, end);
        next = afterNumber;
        return true;
    }

    private static bool TryReadRange(
        KindleLocaleTable table,
        string text,
        int index,
        out int? start,
        out int? end,
        out int next)
    {
        start = null;
        end = null;
        next = index;

        if (!TryReadNumber(text, index, out var first, out var firstDigits, out var afterFirst))
            return false;

        start = first;
        end = first;
        next = afterFirst;

        var separatorAt = SkipWhitespace(text, afterFirst);
        foreach (var separator in table.RangeSeparators)
        {
            if (!text.AsSpan(separatorAt).StartsWith(separator, StringComparison.OrdinalIgnoreCase))
                continue;

            var secondAt = SkipWhitespace(text, separatorAt + separator.Length);
            if (TryReadNumber(text, secondAt, out var second, out var secondDigits, out var afterSecond))
            {
                end = ExpandEnd(first, second, firstDigits, secondDigits);
                next = afterSecond;
            }

            break;
        }

        return true;
    }

    /// <summary>
    /// Writes out an end that repeats only the start's last digits (<c>143-46</c> is 143 to 146).
    /// An end that still precedes the start is not a range, so the position is the start alone.
    /// </summary>
    private static int ExpandEnd(int start, int end, int startDigits, int endDigits)
    {
        if (end >= start)
            return end;

        if (endDigits < startDigits)
        {
            var scale = (int)Math.Pow(10, endDigits);
            var expanded = start - (start % scale) + end;
            if (expanded < start)
                expanded += scale;
            return expanded;
        }

        return start;
    }

    private static bool TryReadNumber(string text, int index, out int value, out int digits, out int next)
    {
        value = 0;
        digits = 0;
        next = index;

        while (index + digits < text.Length && char.IsAsciiDigit(text[index + digits]))
            digits++;

        if (digits == 0 || digits > MaxDigits)
            return false;

        value = int.Parse(text.AsSpan(index, digits), CultureInfo.InvariantCulture);
        next = index + digits;
        return true;
    }

    /// <summary>
    /// Matches a word at a word boundary, so <c>page</c> is not read inside another word. Scripts
    /// written without spaces, such as Chinese and Japanese, have no boundary to respect.
    /// </summary>
    private static bool StartsWithWord(string text, int index, string word)
    {
        if (!text.AsSpan(index).StartsWith(word, StringComparison.OrdinalIgnoreCase))
            return false;

        if (IsSpacedLetter(word[0]) && index > 0 && char.IsLetterOrDigit(text[index - 1]))
            return false;

        var after = index + word.Length;
        return !(IsSpacedLetter(word[^1]) && after < text.Length && char.IsLetter(text[after]));
    }

    private static bool IsSpacedLetter(char value) => char.IsLetter(value) && value < '\u2E80';

    private static int SkipMarkers(KindleLocaleTable table, string text, int index)
    {
        while (true)
        {
            var cursor = SkipWhitespace(text, index);
            var marker = table.PositionMarkers.FirstOrDefault(
                candidate => text.AsSpan(cursor).StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
            if (marker is null)
                return cursor;
            index = cursor + marker.Length;
        }
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    private static int SkipWord(string text, int index)
    {
        while (index < text.Length && char.IsLetter(text[index]))
            index++;
        return index;
    }

    /// <summary>Rewrites digits of other scripts, such as Arabic-Indic or full-width, as ASCII.</summary>
    private static string ToAsciiDigits(string raw)
    {
        if (!raw.Any(character => char.IsDigit(character) && !char.IsAsciiDigit(character)))
            return raw;

        return string.Create(raw.Length, raw, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var character = source[index];
                span[index] = char.IsDigit(character) && !char.IsAsciiDigit(character)
                    ? (char)('0' + (int)char.GetNumericValue(character))
                    : character;
            }
        });
    }
}

/// <summary>The identity of an annotation's place in its book, used to order annotations for reading.</summary>
/// <param name="PositionKind">Position counter kind, or <c>null</c>.</param>
/// <param name="PositionStart">Leading number of the position, or <c>null</c>.</param>
/// <param name="AddedOn">Source timestamp, or <c>null</c>.</param>
/// <param name="Id">Stored annotation id, the final tie-break.</param>
public readonly record struct AnnotationOrderKey(
    string? PositionKind,
    int? PositionStart,
    DateTimeOffset? AddedOn,
    int Id);

/// <summary>
/// The single ordering function shared by the chapter and stitch builders, so a book always reads
/// in one order regardless of the order its annotations arrived in.
/// </summary>
public static class SourceOrder
{
    /// <summary>
    /// Orders annotations by position when the book reports one consistent counter for all of them,
    /// and by source timestamp otherwise.
    /// </summary>
    /// <typeparam name="T">Annotation type.</typeparam>
    /// <param name="annotations">Annotations to order.</param>
    /// <param name="keySelector">Projects an annotation onto its ordering key.</param>
    /// <returns>The annotations in reading order.</returns>
    public static IReadOnlyList<T> Apply<T>(IEnumerable<T> annotations, Func<T, AnnotationOrderKey> keySelector)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        ArgumentNullException.ThrowIfNull(keySelector);

        var items = annotations.Select(annotation => (Annotation: annotation, Key: keySelector(annotation))).ToList();

        var orderByPosition = items.Count > 0
            && items.All(item => item.Key.PositionStart is not null)
            && items.Select(item => item.Key.PositionKind).Distinct(StringComparer.Ordinal).Count() == 1;

        IEnumerable<(T Annotation, AnnotationOrderKey Key)> ordered;
        if (orderByPosition)
        {
            ordered = items
                .OrderBy(item => item.Key.PositionStart)
                .ThenBy(item => item.Key.Id);
        }
        else
        {
            // A missing source date sorts last: an annotation without a date cannot claim to have
            // been read first.
            ordered = items
                .OrderBy(item => item.Key.AddedOn is null)
                .ThenBy(item => item.Key.AddedOn)
                .ThenBy(item => item.Key.Id);
        }

        return [.. ordered.Select(item => item.Annotation)];
    }
}
