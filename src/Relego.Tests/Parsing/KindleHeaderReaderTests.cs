using System.Globalization;
using System.Text.RegularExpressions;
using Relego.Server.Parsing;
using Relego.Server.Parsing.Locales;
using Relego.Tests.Sources.Support;

namespace Relego.Tests.Parsing;

/// <summary>
/// Covers reading <c>My Clippings.txt</c> header lines by structure in every Kindle device language
/// (issue #536, ADR-012): each language's header shapes, the invisible and dash variants devices
/// write, English read exactly as the former fixed format read it, and the reason given for a
/// header Relego cannot read.
/// </summary>
public sealed partial class KindleHeaderReaderTests
{
    private const KindleEntryType Highlight = KindleEntryType.Highlight;
    private const KindleEntryType Note = KindleEntryType.Note;
    private const KindleEntryType Bookmark = KindleEntryType.Bookmark;

    public static TheoryData<string, KindleEntryType, string?, string?> LocalizedHeaders => new()
    {
        { "- Your Highlight on page 12 | Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM", Highlight, "page 12 | Location 100-102", "Monday, March 2, 2026 8:41:00 PM" },
        { "- Your Bookmark at Location 300 | Added on Monday, March 2, 2026 8:41:00 PM", Bookmark, "Location 300", "Monday, March 2, 2026 8:41:00 PM" },
        { "- Highlight Loc. 100-02 | Added on Monday, March 2, 2026 8:41:00 PM", Highlight, "Loc. 100-02", "Monday, March 2, 2026 8:41:00 PM" },
        { "- La tua evidenziazione a pagina 12 | posizione 100-102 | Aggiunto in data lunedì 2 marzo 2026 20:41:00", Highlight, "pagina 12 | posizione 100-102", "lunedì 2 marzo 2026 20:41:00" },
        { "- La tua nota a pagina 12 | posizione 100 | Aggiunto in data lunedì 2 marzo 2026 20:42:00", Note, "pagina 12 | posizione 100", "lunedì 2 marzo 2026 20:42:00" },
        { "- La tua evidenziazione alla posizione 200-202 | Aggiunto in data martedì 3 marzo 2026 09:15:00", Highlight, "posizione 200-202", "martedì 3 marzo 2026 09:15:00" },
        { "- La tua evidenziazione a pagina 12 | Aggiunto in data lunedì 2 marzo 2026 20:41:00", Highlight, "pagina 12", "lunedì 2 marzo 2026 20:41:00" },
        { "- Il tuo segnalibro alla posizione 300 | Aggiunto in data mercoledì 4 marzo 2026 10:00:00", Bookmark, "posizione 300", "mercoledì 4 marzo 2026 10:00:00" },
        { "- Il tuo segnalibro a pagina 7 | Aggiunto in data mercoledì 4 marzo 2026 10:00:00", Bookmark, "pagina 7", "mercoledì 4 marzo 2026 10:00:00" },
        { "- La tua nota alla posizione 100 | Aggiunto in data lunedì 2 marzo 2026 20:42:00", Note, "posizione 100", "lunedì 2 marzo 2026 20:42:00" },
        { "- La tua evidenziazione a pagina xxvii | posizione 100-102 | Aggiunto in data lunedì 2 marzo 2026 20:41:00", Highlight, "pagina xxvii | posizione 100-102", "lunedì 2 marzo 2026 20:41:00" },
        { "- Il tuo segnalibro a pagina Cover | Aggiunto in data mercoledì 4 marzo 2026 10:00:00", Bookmark, "pagina Cover", "mercoledì 4 marzo 2026 10:00:00" },
        { "- Ihre Markierung bei Position 100-102 | Hinzugefügt am Montag, 2. März 2026 20:41:00", Highlight, "Position 100-102", "Montag, 2. März 2026 20:41:00" },
        { "- Ihre Notiz auf Seite 12 | Position 100 | Hinzugefügt am Montag, 2. März 2026 20:41:00", Note, "Seite 12 | Position 100", "Montag, 2. März 2026 20:41:00" },
        { "- Tu subrayado en la página 12 | posición 100-102 | Añadido el lunes, 2 de marzo de 2026 20:41:00", Highlight, "página 12 | posición 100-102", "lunes, 2 de marzo de 2026 20:41:00" },
        { "- Votre surlignement sur la page 12 | emplacement 100-102 | Ajouté le lundi 2 mars 2026 20:41:00", Highlight, "page 12 | emplacement 100-102", "lundi 2 mars 2026 20:41:00" },
        { "- Votre note à l'emplacement 100 | Ajouté le lundi 2 mars 2026 20:41:00", Note, "emplacement 100", "lundi 2 mars 2026 20:41:00" },
        { "- Votre signet à l’emplacement 300 | Ajouté le lundi 2 mars 2026 20:41:00", Bookmark, "emplacement 300", "lundi 2 mars 2026 20:41:00" },
        { "- Seu destaque ou posição 100-102 | Adicionado: segunda-feira, 2 de março de 2026 20:41:00", Highlight, "posição 100-102", "segunda-feira, 2 de março de 2026 20:41:00" },
        { "- Uw highlight op pagina 12 | locatie 100-102 | Toegevoegd op maandag 2 maart 2026 20:41:00", Highlight, "pagina 12 | locatie 100-102", "maandag 2 maart 2026 20:41:00" },
        { "- Ваш выделенный отрывок на странице 12 | место 100-102 | Добавлено: понедельник, 2 марта 2026 г. в 20:41:00", Highlight, "странице 12 | место 100-102", "понедельник, 2 марта 2026 г. в 20:41:00" },
        { "– Ваша заметка на странице 12 | место 100 | Добавлено: понедельник, 2 марта 2026 г. в 20:41:00", Note, "странице 12 | место 100", "понедельник, 2 марта 2026 г. в 20:41:00" },
        { "- 12ページ|位置No. 100-102のハイライト |作成日: 2026年3月2日月曜日 20:41:00", Highlight, "12ページ|位置No. 100-102", "2026年3月2日月曜日 20:41:00" },
        { "- 位置No. 100のメモ |作成日: 2026年3月2日月曜日 20:42:00", Note, "位置No. 100", "2026年3月2日月曜日 20:42:00" },
        { "- 您在第 12 页（位置 #100-102）的标注 | 添加于 2026年3月2日星期一 下午8:41:00", Highlight, "第 12 页（位置 #100-102）", "2026年3月2日星期一 下午8:41:00" },
        { "- 您在位置 #300的书签 | 添加于 2026年3月2日星期一 下午8:41:00", Bookmark, "位置 #300", "2026年3月2日星期一 下午8:41:00" },
    };

    [Theory]
    [MemberData(nameof(LocalizedHeaders))]
    public void TryRead_LocalizedHeader_ReadsTypePositionAndDate(
        string line,
        KindleEntryType type,
        string? position,
        string? date)
    {
        Assert.True(KindleHeaderReader.TryRead(line, out var header, out var reason), reason);
        Assert.Equal(new KindleHeader(type, position, date), header);
        Assert.True(KindleDateReader.TryRead(header.DateText, out _), header.DateText);
    }

    [Theory]
    [InlineData("\uFEFF- Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("\u200E- Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM\u200F")]
    [InlineData("-  Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("-\u00A0Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("-Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("– Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("— Your Highlight on Location 100-102 | Added on Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("  - Your Highlight on Location 100-102 ｜ Added on Monday, March 2, 2026 8:41:00 PM  ")]
    [InlineData("- your highlight ON Location 100-102 | added ON Monday, March 2, 2026 8:41:00 PM")]
    public void TryRead_InvisibleMarksDashesAndSpacing_ReadTheSameHeader(string line)
    {
        Assert.True(KindleHeaderReader.TryRead(line, out var header, out _));
        Assert.Equal(
            new KindleHeader(Highlight, "Location 100-102", "Monday, March 2, 2026 8:41:00 PM"),
            header);
    }

    [Theory]
    [InlineData("- Your Highlight on Location 100-102 | Monday, March 2, 2026 8:41:00 PM", "Location 100-102", "Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("- Your Highlight on Location 100-102", "Location 100-102", null)]
    [InlineData("- Your Highlight on Location 100-102 | Added on the first winter morning", "Location 100-102", "the first winter morning")]
    [InlineData("- Your Highlight | Added on Monday, March 2, 2026 8:41:00 PM", null, "Monday, March 2, 2026 8:41:00 PM")]
    [InlineData("- La tua evidenziazione | Aggiunto in data lunedì 2 marzo 2026 20:41:00", null, "lunedì 2 marzo 2026 20:41:00")]
    public void TryRead_HeaderMissingAPart_ReadsWhatIsThere(string line, string? position, string? date)
    {
        Assert.True(KindleHeaderReader.TryRead(line, out var header, out _));
        Assert.Equal(position, header.Position);
        Assert.Equal(date, header.DateText);
    }

    [Theory]
    [InlineData("- Your Clip on Location 50 | Added on Thursday, January 1, 2026 12:00:00 AM", EntryDiagnosticReasons.UnknownEntryType)]
    [InlineData("- Your Notebook on Location 50 | Added on Thursday, January 1, 2026 12:00:00 AM", EntryDiagnosticReasons.UnknownEntryType)]
    [InlineData("- La tua sottolineatura alla posizione 5 | lunedì 2 marzo 2026 20:41:00", EntryDiagnosticReasons.UnknownEntryType)]
    [InlineData("- Xyzzy plugh 12 | frobnicate 3", EntryDiagnosticReasons.HeaderUnreadable)]
    [InlineData("- Your Clip on Location 50", EntryDiagnosticReasons.HeaderUnreadable)]
    [InlineData("Your Highlight on Location 100 | Added on Thursday, January 1, 2026 12:00:00 AM", EntryDiagnosticReasons.HeaderUnreadable)]
    [InlineData("", EntryDiagnosticReasons.HeaderUnreadable)]
    [InlineData(null, EntryDiagnosticReasons.HeaderUnreadable)]
    public void TryRead_UnreadableHeader_GivesTheReason(string? line, string expected)
    {
        Assert.False(KindleHeaderReader.TryRead(line, out var header, out var reason));
        Assert.Null(header);
        Assert.Equal(expected, reason);
    }

    [Fact]
    public void TryRead_EveryEnglishHeader_MatchesTheFormerFixedFormat()
    {
        var fixtures = Path.GetDirectoryName(TestFixtures.KindleFixturePath())!;
        var lines = Directory.EnumerateFiles(fixtures, "*.txt")
            .SelectMany(File.ReadLines)
            .Concat(GeneratedEnglishHeaders())
            .Select(line => line.Trim())
            .Where(line => FormerHeader().IsMatch(line))
            .ToList();

        Assert.True(lines.Count > 50, $"Only {lines.Count} English headers were compared.");
        Assert.All(lines, line =>
        {
            var former = FormerHeader().Match(line);
            Assert.True(KindleHeaderReader.TryRead(line, out var header, out _), line);
            Assert.Equal(former.Groups["type"].Value, header.Type.ToString());
            Assert.Equal(former.Groups["location"].Value, header.Position);
            Assert.Equal(former.Groups["date"].Value, header.DateText);
        });
    }

    [Theory]
    [InlineData("==========", true)]
    [InlineData("==========  ", true)]
    [InlineData("  ==========", true)]
    [InlineData("\uFEFF==========", true)]
    [InlineData("==========\uFEFF\r", true)]
    [InlineData("=========", false)]
    [InlineData("===========", false)]
    [InlineData("===== =====", false)]
    public void IsSeparator_TenEqualsSigns_IgnoringWhitespaceAndByteOrderMarks(string line, bool expected) =>
        Assert.Equal(expected, KindleHeaderReader.IsSeparator(line));

    private static IEnumerable<string> GeneratedEnglishHeaders()
    {
        string[] types = ["Highlight", "Note", "Bookmark"];
        string[] positions =
        [
            "Location 1", "Location 100-102", "Location 1234-1240", "page 12", "page 12 | Location 100-102",
            "page xxvii | Location 9", "page 10-10 | Location 1-1", "Page 3", "Location 46-46",
        ];

        var date = new DateTime(2011, 1, 31, 0, 0, 0, DateTimeKind.Unspecified);
        foreach (var type in types)
        {
            foreach (var position in positions)
            {
                date = date.AddDays(37).AddMinutes(611).AddSeconds(17);
                var added = date.ToString("dddd, MMMM d, yyyy h:mm:ss tt", CultureInfo.InvariantCulture);
                yield return $"- Your {type} on {position} | Added on {added}";
            }
        }
    }

    [GeneratedRegex(@"^- Your (?<type>Highlight|Note|Bookmark) on (?<location>.+?) \| Added on (?<date>.+)$")]
    private static partial Regex FormerHeader();
}
