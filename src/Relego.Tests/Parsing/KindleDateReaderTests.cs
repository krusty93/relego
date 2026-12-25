using System.Globalization;
using System.Text.RegularExpressions;
using Relego.Server.Parsing.Locales;
using Relego.Tests.Sources.Support;

namespace Relego.Tests.Parsing;

/// <summary>
/// Covers reading clipping dates in every Kindle device language (issue #536, ADR-012): English
/// reads exactly as the former fixed format did, localized dates read by structure, and text
/// that is not a complete, valid date is refused rather than guessed.
/// </summary>
public sealed partial class KindleDateReaderTests
{
    private const string EnglishFormat = "dddd, MMMM d, yyyy h:mm:ss tt";

    [Fact]
    public void TryRead_EnglishDatesAcrossTheCalendarAndClock_MatchTheFormerFixedFormat()
    {
        var mismatches = new List<string>();
        int[] hours = [0, 1, 9, 11, 12, 13, 21, 23];

        for (var year = 2008; year <= 2032; year += 3)
        {
            for (var month = 1; month <= 12; month++)
            {
                foreach (var day in new[] { 1, 9, 10, DateTime.DaysInMonth(year, month) })
                {
                    foreach (var hour in hours)
                    {
                        var value = new DateTime(year, month, day, hour, (day * 7) % 60, (hour * 11) % 60);
                        var text = value.ToString(EnglishFormat, CultureInfo.InvariantCulture);
                        if (!MatchesFormerFormat(text))
                            mismatches.Add(text);
                    }
                }
            }
        }

        Assert.Empty(mismatches);
    }

    [Fact]
    public void TryRead_EveryEnglishHeaderInTheFixtures_MatchesTheFormerFixedFormat()
    {
        var fixtures = Path.GetDirectoryName(TestFixtures.KindleFixturePath())!;
        var dates = Directory.EnumerateFiles(fixtures, "*.txt")
            .SelectMany(File.ReadLines)
            .Select(line => EnglishHeader().Match(line.Trim()))
            .Where(match => match.Success)
            .Select(match => match.Groups["date"].Value)
            .ToList();

        Assert.NotEmpty(dates);
        Assert.All(dates, date => Assert.True(MatchesFormerFormat(date), date));
    }

    [Theory]
    [InlineData("lunedì 2 marzo 2026 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("Freitag, 26. April 2013 um 00:49:32 Uhr", "2013-04-26T00:49:32")]
    [InlineData("lunes, 2 de marzo de 2026 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("lundi 2 mars 2026 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("segunda-feira, 2 de março de 2026 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("maandag 2 maart 2026 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("понедельник, 2 марта 2026 г. в 20:41:00", "2026-03-02T20:41:00")]
    [InlineData("2018年1月1日 月曜日 12:00:00", "2018-01-01T12:00:00")]
    [InlineData("2018年1月1日 月曜日 午後3:04:05", "2018-01-01T15:04:05")]
    [InlineData("2018年1月1日星期一 上午12:34:56", "2018-01-01T00:34:56")]
    [InlineData("2018年1月1日星期一 下午 3:04:05", "2018-01-01T15:04:05")]
    [InlineData("２０２６年３月２日 ２０：４１：００", "2026-03-02T20:41:00")]
    [InlineData("Thursday, 26 April 12 09:00:00", "2012-04-26T09:00:00")]
    [InlineData("Thursday, April 26, 12 9:00:00 AM", "2012-04-26T09:00:00")]
    [InlineData("Monday, 3 Jan 2022 21:05", "2022-01-03T21:05:00")]
    [InlineData("1 January 2026 00:06:00", "2026-01-01T00:06:00")]
    [InlineData("Montag, 3. Januar 2022 um 9:15:00 Uhr", "2022-01-03T09:15:00")]
    [InlineData("am Montag, 3. Januar 2022 12:00:00", "2022-01-03T12:00:00")]
    public void TryRead_LocalizedDate_ReadsTheWallClockTime(string text, string expected)
    {
        Assert.True(KindleDateReader.TryRead(text, out var value));
        Assert.Equal(DateTime.Parse(expected, CultureInfo.InvariantCulture), value);
        Assert.Equal(DateTimeKind.Unspecified, value.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData("Monday, January 3, 2022")]
    [InlineData("January 3 9:00:00 AM")]
    [InlineData("Monday, Brumaire 3, 2022 9:00:00 AM")]
    [InlineData("Wednesday, February 30, 2022 9:00:00 AM")]
    [InlineData("Monday, January 3, 2022 13:00:00 PM")]
    [InlineData("3 January 2022 25:00:00")]
    [InlineData("3 January 2022 10:61:00")]
    [InlineData("Monday, January 3 March 2022 9:00:00")]
    [InlineData("3 January 2022 4 9:00:00")]
    [InlineData("3 January 2022 9:00:00 10:00:00")]
    public void TryRead_TextThatIsNotACompleteValidDate_IsRefused(string? text)
    {
        Assert.False(KindleDateReader.TryRead(text, out _));
    }

    private static bool MatchesFormerFormat(string text)
    {
        var expectedRead = DateTime.TryParseExact(
            text, EnglishFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expected);
        var actualRead = KindleDateReader.TryRead(text, out var actual);

        return expectedRead == actualRead && (!expectedRead || expected == actual);
    }

    [GeneratedRegex(@"^- Your (?:Highlight|Note|Bookmark) on .+? \| Added on (?<date>.+)$")]
    private static partial Regex EnglishHeader();
}
