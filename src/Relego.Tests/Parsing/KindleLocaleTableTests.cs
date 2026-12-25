using Relego.Server.Parsing.Locales;

namespace Relego.Tests.Parsing;

/// <summary>
/// Covers the embedded Kindle locale table (ADR-012): every locale is complete and cites its
/// sources, and no word reads as two things, so header recognition never depends on which locale
/// is tried first.
/// </summary>
public sealed class KindleLocaleTableTests
{
    private static readonly string[] Provenances = ["device-verified", "parser-fixture", "unverified"];

    private static IReadOnlyList<KindleLocale> Locales => KindleLocaleTable.Default.Locales;

    [Fact]
    public void Default_EnglishAndItalian_AreVerifiedAgainstFilesADeviceWrote()
    {
        Assert.Equal("device-verified", Locales.Single(locale => locale.Id == "en").Provenance);
        Assert.Equal("device-verified", Locales.Single(locale => locale.Id == "it").Provenance);
    }

    [Fact]
    public void Default_EveryLocale_HasAUniqueIdAKnownProvenanceAndAtLeastOneSource()
    {
        Assert.Equal(Locales.Count, Locales.Select(locale => locale.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Locales, locale =>
        {
            Assert.Contains(locale.Provenance, Provenances);
            Assert.NotEmpty(locale.Sources);
            Assert.False(string.IsNullOrWhiteSpace(locale.Name));
        });
    }

    [Fact]
    public void Default_EveryLocale_NamesEachEntryTypeBothCountersAndTheDatePhrase()
    {
        Assert.All(Locales, locale =>
        {
            Assert.NotEmpty(locale.Types.Highlight);
            Assert.NotEmpty(locale.Types.Note);
            Assert.NotEmpty(locale.Types.Bookmark);
            Assert.NotEmpty(locale.Positions.Page);
            Assert.NotEmpty(locale.Positions.Location);
            Assert.NotEmpty(locale.AddedOn);
        });
    }

    [Fact]
    public void Default_MonthNames_ComeInTwelvesOrAreReplacedByNumericDateMarkers()
    {
        Assert.All(Locales, locale =>
        {
            if (locale.Months.Count == 0)
            {
                Assert.NotNull(locale.DateMarkers);
                Assert.NotEmpty(locale.DateMarkers.Month);
                return;
            }

            Assert.Equal(12, locale.Months.Count);
            Assert.All(locale.Months, Assert.NotEmpty);
        });
    }

    [Fact]
    public void Default_NoTypeWord_NamesTwoEntryTypes()
    {
        var types = Locales.SelectMany(locale =>
            locale.Types.Highlight.Select(word => (Word: word, Type: "highlight"))
                .Concat(locale.Types.Note.Select(word => (Word: word, Type: "note")))
                .Concat(locale.Types.Bookmark.Select(word => (Word: word, Type: "bookmark"))));

        AssertSingleMeaning(types);
    }

    [Fact]
    public void Default_NoPositionForm_NamesBothAPageAndALocation()
    {
        AssertSingleMeaning(KindleLocaleTable.Default.PositionPatterns.Select(pattern =>
            (Word: pattern.Prefix + "{n}" + pattern.Suffix, pattern.Kind)));
    }

    [Fact]
    public void Default_NoMonthName_NamesTwoMonths()
    {
        var months = Locales.SelectMany(locale =>
            locale.Months.SelectMany((names, index) => names.Select(name => (Word: name, Month: index + 1))));

        AssertSingleMeaning(months);
    }

    [Fact]
    public void PositionPatterns_SuffixAndCircumfixForms_SplitAroundTheNumber()
    {
        var patterns = KindleLocaleTable.Default.PositionPatterns;

        Assert.Contains(new PositionPattern("page", string.Empty, "ページ"), patterns);
        Assert.Contains(new PositionPattern("page", "第", "页"), patterns);
        Assert.Contains(new PositionPattern("location", "posizione", string.Empty), patterns);
    }

    private static void AssertSingleMeaning<TMeaning>(IEnumerable<(string Word, TMeaning Meaning)> words)
    {
        var conflicts = words
            .GroupBy(entry => entry.Word, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(entry => entry.Meaning).Distinct().Count() > 1)
            .Select(group => group.Key)
            .ToList();

        Assert.Empty(conflicts);
    }
}
