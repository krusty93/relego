using Relego.Server.Annotations;

namespace Relego.Tests.Annotations;

/// <summary>
/// Covers reading a raw source position in every Kindle device language (issue #536, ADR-012):
/// localized page and location words, composite values that name both, ranges with any separator
/// or an abbreviated end, positions written without a number, and values that name no counter.
/// </summary>
public sealed class SourcePositionTests
{
    [Theory]
    [InlineData("Location 1234-1236", "location", 1234, 1236)]
    [InlineData("Loc. 143-46", "location", 143, 146)]
    [InlineData("Location 198-02", "location", 198, 202)]
    [InlineData("Location 200-100", "location", 200, 200)]
    [InlineData("page 12", "page", 12, 12)]
    [InlineData("page 12 | Location 180-181", "location", 180, 181)]
    [InlineData("posizione 100-102", "location", 100, 102)]
    [InlineData("pagina 12 | posizione 100-102", "location", 100, 102)]
    [InlineData("Seite 12 | Position 180-181", "location", 180, 181)]
    [InlineData("l'emplacement 180-181", "location", 180, 181)]
    [InlineData("locatie 1234 t/m 1236", "location", 1234, 1236)]
    [InlineData("Место 180–181", "location", 180, 181)]
    [InlineData("странице 12 | месте 180-181", "location", 180, 181)]
    [InlineData("第222页", "page", 222, 222)]
    [InlineData("第 12 页（位置 #180-181）", "location", 180, 181)]
    [InlineData("位置No. 199-200", "location", 199, 200)]
    [InlineData("15ページ|位置No. 199-200", "location", 199, 200)]
    [InlineData("15 ページ", "page", 15, 15)]
    [InlineData("Location １２３", "location", 123, 123)]
    public void Parse_LocalizedPosition_ReadsTheCounterAndRange(string raw, string kind, int start, int end)
    {
        var position = SourcePosition.Parse(raw);

        Assert.Equal(kind, position.Kind);
        Assert.Equal(start, position.Start);
        Assert.Equal(end, position.End);
    }

    [Theory]
    [InlineData("pagina xxvii | posizione 5", "location", 5)]
    [InlineData("pagina 12 | posizione xyz", "page", 12)]
    [InlineData("pagina Cover", "page", null)]
    [InlineData("page xxvii", "page", null)]
    public void Parse_PositionWithoutANumber_KeepsItsCounterAndPrefersOneThatHasANumber(
        string raw,
        string kind,
        int? start)
    {
        var position = SourcePosition.Parse(raw);

        Assert.Equal(kind, position.Kind);
        Assert.Equal(start, position.Start);
        Assert.Equal(start, position.End);
    }

    [Theory]
    [InlineData("1234", 1234, 1234)]
    [InlineData("1234-36", 1234, 1236)]
    [InlineData("#100", 100, 100)]
    [InlineData("homepage 12", null, null)]
    [InlineData("   ", null, null)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void Parse_ValueNamingNoCounter_ReadsOnlyALeadingNumber(string? raw, int? start, int? end)
    {
        var position = SourcePosition.Parse(raw);

        Assert.Null(position.Kind);
        Assert.Equal(start, position.Start);
        Assert.Equal(end, position.End);
    }
}
