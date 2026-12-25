using System.Globalization;

namespace Relego.Server.Parsing.Locales;

/// <summary>
/// Reads the date of a <c>My Clippings.txt</c> header in any language of the Kindle locale table
/// (ADR-012), by structure rather than by one format per language: a time, a month written as a
/// name or as a number marked with <c>月</c>, a day and a year. Words the table does not know,
/// such as weekdays, <c>de</c>, <c>um</c>, <c>Uhr</c> or <c>г.</c>, are ignored.
/// </summary>
public static class KindleDateReader
{
    private const int MaxNumberDigits = 4;
    private const int TwoDigitYearBase = 2000;

    /// <summary>Reads a header date as the wall-clock time the device showed.</summary>
    /// <param name="text">The date part of a header, such as <c>lunedì 2 marzo 2026 20:41:00</c>.</param>
    /// <param name="localDateTime">The date and time with an unspecified kind, when read.</param>
    /// <returns><c>false</c> when the text is not a complete, valid date and time.</returns>
    public static bool TryRead(string? text, out DateTime localDateTime) =>
        TryRead(text, KindleLocaleTable.Default, out localDateTime);

    /// <summary>Reads a header date with the strings of a given locale table.</summary>
    /// <param name="text">The date part of a header.</param>
    /// <param name="table">The locale table supplying month names, meridiems and date markers.</param>
    /// <param name="localDateTime">The date and time with an unspecified kind, when read.</param>
    /// <returns><c>false</c> when the text is not a complete, valid date and time.</returns>
    internal static bool TryRead(string? text, KindleLocaleTable table, out DateTime localDateTime)
    {
        localDateTime = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        if (!TryTokenize(KindleText.ToAsciiDigits(text), table, out var tokens))
            return false;

        return TryAssemble(tokens, out localDateTime);
    }

    private static bool TryTokenize(string text, KindleLocaleTable table, out DateTokens tokens)
    {
        tokens = new DateTokens();
        var index = 0;

        while (index < text.Length)
        {
            var character = text[index];

            if (char.IsAsciiDigit(character))
            {
                if (TryReadTime(text, index, out var time, out var afterTime))
                {
                    if (tokens.Time is not null)
                        return false;

                    tokens.Time = ApplyMeridiem(table, text, index, afterTime, time);
                    if (tokens.Time is null)
                        return false;

                    index = afterTime;
                    continue;
                }

                var end = index;
                while (end < text.Length && char.IsAsciiDigit(text[end]))
                    end++;

                if (end - index > MaxNumberDigits)
                    return false;

                var value = int.Parse(text.AsSpan(index, end - index), CultureInfo.InvariantCulture);
                var part = ReadMarker(table, text, end, out var afterMarker);
                tokens.Numbers.Add(new DateNumber(value, end - index, part));
                index = afterMarker;
                continue;
            }

            if (KindleText.IsSpacedLetter(character))
            {
                var end = index;
                while (end < text.Length && char.IsLetter(text[end]))
                    end++;

                if (table.MonthNumbers.TryGetValue(text[index..end], out var month))
                {
                    if (tokens.MonthName is not null && tokens.MonthName != month)
                        return false;

                    tokens.MonthName = month;
                }

                index = end;
                continue;
            }

            index++;
        }

        return true;
    }

    private static bool TryAssemble(DateTokens tokens, out DateTime localDateTime)
    {
        localDateTime = default;
        if (tokens.Time is not { } time)
            return false;

        int? year = null;
        var month = tokens.MonthName;
        int? day = null;
        var unmarked = new List<DateNumber>();

        foreach (var number in tokens.Numbers)
        {
            switch (number.Part)
            {
                case DatePart.Year when year is null:
                    year = ExpandYear(number);
                    break;
                case DatePart.Month when month is null:
                    month = number.Value;
                    break;
                case DatePart.Day when day is null:
                    day = number.Value;
                    break;
                case DatePart.None:
                    unmarked.Add(number);
                    break;
                default:
                    return false;
            }
        }

        if (month is null)
            return false;

        if (year is null)
        {
            var fullYears = unmarked.Where(number => number.Digits > 2).ToList();
            if (fullYears.Count > 1)
                return false;
            if (fullYears.Count == 1)
            {
                year = fullYears[0].Value;
                unmarked.Remove(fullYears[0]);
            }
        }

        // The day leads whichever numbers remain: it precedes a two-digit year both in day-month-year
        // orders (26 April 12) and in month-day-year orders (April 26, 12).
        if (day is null && unmarked.Count > 0)
        {
            day = unmarked[0].Value;
            unmarked.RemoveAt(0);
        }

        if (year is null && unmarked.Count > 0)
        {
            year = ExpandYear(unmarked[0]);
            unmarked.RemoveAt(0);
        }

        if (year is not { } y || day is not { } d || unmarked.Count > 0)
            return false;

        if (y is < 1 or > 9999 || month is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, month.Value))
            return false;

        localDateTime = new DateTime(y, month.Value, d, time.Hour, time.Minute, time.Second, DateTimeKind.Unspecified);
        return true;
    }

    private static int ExpandYear(DateNumber number) =>
        number.Digits <= 2 ? TwoDigitYearBase + number.Value : number.Value;

    private static bool TryReadTime(string text, int index, out TimeOfDay time, out int next)
    {
        time = default;
        next = index;

        if (!TryReadDigits(text, index, 1, 2, out var hour, out var cursor)
            || !TryReadColon(text, cursor, out cursor)
            || !TryReadDigits(text, cursor, 2, 2, out var minute, out cursor))
        {
            return false;
        }

        var second = 0;
        if (TryReadColon(text, cursor, out var secondAt)
            && TryReadDigits(text, secondAt, 2, 2, out var readSecond, out var afterSecond))
        {
            second = readSecond;
            cursor = afterSecond;
        }

        if (cursor < text.Length && char.IsAsciiDigit(text[cursor]))
            return false;

        time = new TimeOfDay(hour, minute, second);
        next = cursor;
        return minute < 60 && second < 60;
    }

    /// <summary>
    /// Applies a morning or afternoon marker written next to the time, after it (<c>9:00:00 AM</c>)
    /// or before it (<c>午後3:04:05</c>). Only an adjacent marker counts, so a word such as the
    /// German <c>am</c> elsewhere in a date is never read as one.
    /// </summary>
    private static TimeOfDay? ApplyMeridiem(KindleLocaleTable table, string text, int start, int end, TimeOfDay time)
    {
        var meridiem = MeridiemAfter(table, text, end) ?? MeridiemBefore(table, text, start);

        if (meridiem is null)
            return time.Hour < 24 ? time : null;

        if (time.Hour > 12)
            return null;

        var hour = time.Hour % 12;
        return time with { Hour = meridiem == Meridiem.Pm ? hour + 12 : hour };
    }

    private static Meridiem? MeridiemAfter(KindleLocaleTable table, string text, int end)
    {
        var at = end;
        while (at < text.Length && char.IsWhiteSpace(text[at]))
            at++;

        foreach (var (marker, meridiem) in table.Meridiems)
        {
            if (!text.AsSpan(at).StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                continue;

            var after = at + marker.Length;
            if (!KindleText.IsSpacedLetter(marker[^1]) || after >= text.Length || !char.IsLetter(text[after]))
                return meridiem;
        }

        return null;
    }

    private static Meridiem? MeridiemBefore(KindleLocaleTable table, string text, int start)
    {
        var at = start;
        while (at > 0 && char.IsWhiteSpace(text[at - 1]))
            at--;

        foreach (var (marker, meridiem) in table.Meridiems)
        {
            if (!text.AsSpan(0, at).EndsWith(marker, StringComparison.OrdinalIgnoreCase))
                continue;

            var before = at - marker.Length - 1;
            if (!KindleText.IsSpacedLetter(marker[0]) || before < 0 || !char.IsLetter(text[before]))
                return meridiem;
        }

        return null;
    }

    private static DatePart ReadMarker(KindleLocaleTable table, string text, int index, out int next)
    {
        foreach (var (marker, part) in table.DateMarkers)
        {
            if (text.AsSpan(index).StartsWith(marker, StringComparison.Ordinal))
            {
                next = index + marker.Length;
                return part;
            }
        }

        next = index;
        return DatePart.None;
    }

    private static bool TryReadDigits(string text, int index, int minDigits, int maxDigits, out int value, out int next)
    {
        var end = index;
        while (end < text.Length && end - index < maxDigits && char.IsAsciiDigit(text[end]))
            end++;

        value = 0;
        next = end;
        if (end - index < minDigits)
            return false;

        value = int.Parse(text.AsSpan(index, end - index), CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryReadColon(string text, int index, out int next)
    {
        next = index + 1;
        return index < text.Length && text[index] is ':' or '：';
    }

    private readonly record struct DateNumber(int Value, int Digits, DatePart Part);

    private readonly record struct TimeOfDay(int Hour, int Minute, int Second);

    private sealed class DateTokens
    {
        public List<DateNumber> Numbers { get; } = [];

        public int? MonthName { get; set; }

        public TimeOfDay? Time { get; set; }
    }
}

/// <summary>The part of a date a CJK marker such as <c>年</c>, <c>月</c> or <c>日</c> names.</summary>
internal enum DatePart
{
    /// <summary>The number carries no marker.</summary>
    None,

    /// <summary>The number is a year.</summary>
    Year,

    /// <summary>The number is a month.</summary>
    Month,

    /// <summary>The number is a day.</summary>
    Day,
}

/// <summary>A 12-hour clock marker.</summary>
internal enum Meridiem
{
    /// <summary>Before noon.</summary>
    Am,

    /// <summary>After noon.</summary>
    Pm,
}
