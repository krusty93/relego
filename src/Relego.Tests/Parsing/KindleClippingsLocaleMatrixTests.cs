using System.Text;
using Relego.Server.Annotations;
using Relego.Server.Parsing;
using Relego.Server.Parsing.Locales;

namespace Relego.Tests.Parsing;

/// <summary>
/// Reads a whole <c>My Clippings.txt</c> in every language of the Kindle language menu (issue
/// #536, ADR-012). Each language's file holds a highlight by page and location, a note
/// inside it, a highlight by location alone with its month name in capitals, two bookmarks, a
/// header with extra spaces and a page label without a number. A file that mixes languages
/// imports in full, and entries in a language the table does not list are skipped with a reason
/// while the rest of the file still imports.
/// </summary>
public sealed class KindleClippingsLocaleMatrixTests
{
    private const string DatePlaceholder = "{date}";

    private static readonly DateTimeOffset AddedOn = new(2026, 3, 2, 20, 41, 0, TimeSpan.Zero);

    /// <summary>
    /// Header lines written by a Kindle set to one entry of its language menu, where <c>{date}</c>
    /// stands for the date text. Every sample writes the same moment, 2 March 2026 at 20:41.
    /// </summary>
    private sealed record LocaleSample(
        string MenuEntry,
        string Locale,
        string Date,
        string HighlightOnPageAndLocation,
        string NoteInsideThatHighlight,
        string HighlightOnLocation,
        string BookmarkOnLocation,
        string HighlightWithExtraSpaces,
        string HighlightOnRomanPage,
        string BookmarkOnCover);

    /// <summary>
    /// One sample for each entry of the Kindle language menu, in menu order (ADR-012). English
    /// (United Kingdom) and English (United States) write the same header words, so they share the
    /// <c>en</c> locale; the United Kingdom writes the day first with a 24-hour clock.
    /// </summary>
    private static readonly LocaleSample[] Samples =
    [
        new(
            "Deutsch",
            "de",
            "Montag, 2. März 2026 20:41:00",
            "- Ihre Markierung auf Seite 12 | Position 100-102 | Hinzugefügt am {date}",
            "- Ihre Notiz auf Seite 12 | Position 102 | Hinzugefügt am {date}",
            "- Ihre Markierung bei Position 200-202 | Hinzugefügt am {date}",
            "- Ihr Lesezeichen bei Position 300 | Hinzugefügt am {date}",
            "-  Ihre Markierung bei Position 400-402  | Hinzugefügt am {date}",
            "- Ihre Markierung auf Seite xxvii | Position 500-502 | Hinzugefügt am {date}",
            "- Ihr Lesezeichen auf Seite Cover | Hinzugefügt am {date}"),
        new(
            "English (United Kingdom)",
            "en",
            "Monday, 2 March 2026 20:41:00",
            "- Your Highlight on page 12 | Location 100-102 | Added on {date}",
            "- Your Note on page 12 | Location 102 | Added on {date}",
            "- Your Highlight on Location 200-202 | Added on {date}",
            "- Your Bookmark on Location 300 | Added on {date}",
            "-  Your Highlight on Location 400-402  | Added on {date}",
            "- Your Highlight on page xxvii | Location 500-502 | Added on {date}",
            "- Your Bookmark on page Cover | Added on {date}"),
        new(
            "English (United States)",
            "en",
            "Monday, March 2, 2026 8:41:00 PM",
            "- Your Highlight on page 12 | Location 100-102 | Added on {date}",
            "- Your Note on page 12 | Location 102 | Added on {date}",
            "- Your Highlight on Location 200-202 | Added on {date}",
            "- Your Bookmark on Location 300 | Added on {date}",
            "-  Your Highlight on Location 400-402  | Added on {date}",
            "- Your Highlight on page xxvii | Location 500-502 | Added on {date}",
            "- Your Bookmark on page Cover | Added on {date}"),
        new(
            "Español",
            "es",
            "lunes, 2 de marzo de 2026 20:41:00",
            "- Tu subrayado en la página 12 | posición 100-102 | Añadido el {date}",
            "- Tu nota en la página 12 | posición 102 | Añadido el {date}",
            "- Tu subrayado en la posición 200-202 | Añadido el {date}",
            "- Tu marcador en la posición 300 | Añadido el {date}",
            "-  Tu subrayado en la posición 400-402  | Añadido el {date}",
            "- Tu subrayado en la página xxvii | posición 500-502 | Añadido el {date}",
            "- Tu marcador en la página Cover | Añadido el {date}"),
        new(
            "Français",
            "fr",
            "lundi 2 mars 2026 20:41:00",
            "- Votre surlignement sur la page 12 | emplacement 100-102 | Ajouté le {date}",
            "- Votre note sur la page 12 | emplacement 102 | Ajouté le {date}",
            "- Votre surlignement à l'emplacement 200-202 | Ajouté le {date}",
            "- Votre signet à l’emplacement 300 | Ajouté le {date}",
            "-  Votre surlignement à l'emplacement 400-402  | Ajouté le {date}",
            "- Votre surlignement sur la page xxvii | emplacement 500-502 | Ajouté le {date}",
            "- Votre signet sur la page Cover | Ajouté le {date}"),
        new(
            "Italiano",
            "it",
            "lunedì 2 marzo 2026 20:41:00",
            "- La tua evidenziazione a pagina 12 | posizione 100-102 | Aggiunto in data {date}",
            "- La tua nota a pagina 12 | posizione 102 | Aggiunto in data {date}",
            "- La tua evidenziazione alla posizione 200-202 | Aggiunto in data {date}",
            "- Il tuo segnalibro alla posizione 300 | Aggiunto in data {date}",
            "-  La tua evidenziazione alla posizione 400-402  | Aggiunto in data {date}",
            "- La tua evidenziazione a pagina xxvii | posizione 500-502 | Aggiunto in data {date}",
            "- Il tuo segnalibro a pagina Cover | Aggiunto in data {date}"),
        new(
            "日本語",
            "ja",
            "2026年3月2日月曜日 20:41:00",
            "- 12ページ|位置No. 100-102のハイライト |作成日: {date}",
            "- 12ページ|位置No. 102のメモ |作成日: {date}",
            "- 位置No. 200-202のハイライト |作成日: {date}",
            "- 位置No. 300のブックマーク |作成日: {date}",
            "-  位置No. 400-402のハイライト  |作成日: {date}",
            "- xxviiページ|位置No. 500-502のハイライト |作成日: {date}",
            "- Coverページのブックマーク |作成日: {date}"),
        new(
            "Nederlands",
            "nl",
            "maandag 2 maart 2026 20:41:00",
            "- Uw highlight op pagina 12 | locatie 100-102 | Toegevoegd op {date}",
            "- Uw notitie op pagina 12 | locatie 102 | Toegevoegd op {date}",
            "- Uw highlight op locatie 200-202 | Toegevoegd op {date}",
            "- Uw bladwijzer op locatie 300 | Toegevoegd op {date}",
            "-  Uw highlight op locatie 400-402  | Toegevoegd op {date}",
            "- Uw highlight op pagina xxvii | locatie 500-502 | Toegevoegd op {date}",
            "- Uw bladwijzer op pagina Cover | Toegevoegd op {date}"),
        new(
            "Português (Brasil)",
            "pt-BR",
            "segunda-feira, 2 de março de 2026 20:41:00",
            "- Seu destaque na página 12 | posição 100-102 | Adicionado: {date}",
            "- Sua nota na página 12 | posição 102 | Adicionado: {date}",
            "- Seu destaque ou posição 200-202 | Adicionado: {date}",
            "- Seu marcador ou posição 300 | Adicionado: {date}",
            "-  Seu destaque ou posição 400-402  | Adicionado: {date}",
            "- Seu destaque na página xxvii | posição 500-502 | Adicionado: {date}",
            "- Seu marcador na página Cover | Adicionado: {date}"),
        new(
            "Русский",
            "ru",
            "понедельник, 2 марта 2026 г. в 20:41:00",
            "- Ваш выделенный отрывок на странице 12 | место 100-102 | Добавлено: {date}",
            "- Ваша заметка на странице 12 | место 102 | Добавлено: {date}",
            "- Ваш выделенный отрывок в месте 200-202 | Добавлено: {date}",
            "- Ваша закладка в месте 300 | Добавлено: {date}",
            "-  Ваш выделенный отрывок в месте 400-402  | Добавлено: {date}",
            "- Ваш выделенный отрывок на странице xxvii | место 500-502 | Добавлено: {date}",
            "- Ваша закладка на странице Cover | Добавлено: {date}"),
        new(
            "简体中文",
            "zh-Hans",
            "2026年3月2日星期一 下午8:41:00",
            "- 您在第 12 页（位置 #100-102）的标注 | 添加于 {date}",
            "- 您在第 12 页（位置 #102）的笔记 | 添加于 {date}",
            "- 您在位置 #200-202的标注 | 添加于 {date}",
            "- 您在位置 #300的书签 | 添加于 {date}",
            "-  您在位置 #400-402的标注  | 添加于 {date}",
            "- 您在第 xxvii 页（位置 #500-502）的标注 | 添加于 {date}",
            "- 您在第 Cover 页的书签 | 添加于 {date}"),
    ];

    public static TheoryData<string> MenuEntries
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var sample in Samples)
                data.Add(sample.MenuEntry);

            return data;
        }
    }

    [Fact]
    public void Samples_CoverEveryLocaleInTheTable()
    {
        Assert.Equal(
            KindleLocaleTable.Default.Locales.Select(locale => locale.Id).Order(StringComparer.Ordinal),
            Samples.Select(sample => sample.Locale).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(MenuEntries))]
    public async Task ParseAsync_FileFromADeviceInThatLanguage_ReadsEveryEntry(string menuEntry)
    {
        using var reader = new StringReader(Clippings("Book (Author)", Sample(menuEntry)));
        var result = await ClippingsParser.ParseAsync(reader, sourceTimeZone: TimeZoneInfo.Utc);

        var book = Assert.Single(result.Books);
        Assert.Equal(("Book", "Author"), (book.Title, book.Author));
        AssertSampleHighlights(book);
        Assert.Equal(7, result.TotalEntriesProcessed);
        Assert.Equal(1, result.NotesAttached);
        Assert.Equal(0, result.DuplicatesRemoved);
        Assert.Equal(2, result.EntriesIgnored);
        Assert.Equal(0, result.EntriesSkipped);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task ParseAsync_FileMixingEveryLanguage_ReadsEveryEntry()
    {
        var input = string.Concat(Samples.Select((sample, index) => Clippings($"Book {index} (Author)", sample)));

        using var reader = new StringReader(input);
        var result = await ClippingsParser.ParseAsync(reader, sourceTimeZone: TimeZoneInfo.Utc);

        Assert.Equal(Samples.Select((_, index) => $"Book {index}"), result.Books.Select(book => book.Title));
        Assert.All(result.Books, AssertSampleHighlights);
        Assert.Equal(7 * Samples.Length, result.TotalEntriesProcessed);
        Assert.Equal(Samples.Length, result.NotesAttached);
        Assert.Equal(2 * Samples.Length, result.EntriesIgnored);
        Assert.Equal(0, result.EntriesSkipped);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task ParseAsync_EntriesInALanguageTheTableDoesNotList_AreSkippedWithAReasonAndTheRestImports()
    {
        var input = Clippings("English Book (Author)", Sample("English (United States)"))
            + Entry(
                "Unlisted Book (Author)",
                "- Twoje zakreślenie w lokalizacji 100-102 | Dodano: poniedziałek, 2 marca 2026 20:41:00",
                "A passage in an unlisted language.")
            + Entry(
                "Unlisted Book (Author)",
                "- 내 하이라이트 위치 200-202 | 추가 날짜: 2026년 3월 2일 월요일 오후 8:41:00",
                "Another passage in an unlisted language.")
            + Clippings("Italian Book (Author)", Sample("Italiano"));

        using var reader = new StringReader(input);
        var result = await ClippingsParser.ParseAsync(reader, sourceTimeZone: TimeZoneInfo.Utc);

        Assert.Equal(["English Book", "Italian Book"], result.Books.Select(book => book.Title));
        Assert.All(result.Books, AssertSampleHighlights);
        Assert.Equal(16, result.TotalEntriesProcessed);
        Assert.Equal(2, result.EntriesSkipped);
        Assert.Equal(
            [
                new EntryDiagnostic(8, EntryDiagnosticOutcome.Skipped, EntryDiagnosticReasons.HeaderUnreadable, "Unlisted Book", "Author"),
                new EntryDiagnostic(9, EntryDiagnosticOutcome.Skipped, EntryDiagnosticReasons.HeaderUnreadable, "Unlisted Book", "Author"),
            ],
            result.Diagnostics);
    }

    private static void AssertSampleHighlights(ParsedBook book)
    {
        Assert.Equal(
            ["Passage one.", "Passage two.", "Passage three.", "Passage four."],
            book.Highlights.Select(highlight => highlight.Text));
        Assert.Equal(["A note.", null, null, null], book.Highlights.Select(highlight => highlight.Note));
        Assert.Equal(
            [("location", 100, 102), ("location", 200, 202), ("location", 400, 402), ("location", 500, 502)],
            book.Highlights.Select(highlight =>
            {
                var position = SourcePosition.Parse(highlight.Location);
                return (position.Kind, position.Start, position.End);
            }));
        Assert.All(book.Highlights, highlight => Assert.Equal(AddedOn, highlight.AddedOn));
    }

    private static LocaleSample Sample(string menuEntry)
        => Samples.Single(sample => sample.MenuEntry == menuEntry);

    private static string Clippings(string book, LocaleSample sample)
        => Entry(book, Header(sample.HighlightOnPageAndLocation, sample.Date), "Passage one.")
            + Entry(book, Header(sample.NoteInsideThatHighlight, sample.Date), "A note.")
            + Entry(book, Header(sample.HighlightOnLocation, sample.Date.ToUpperInvariant()), "Passage two.")
            + Entry(book, Header(sample.BookmarkOnLocation, sample.Date), string.Empty)
            + Entry(book, Header(sample.HighlightWithExtraSpaces, sample.Date), "Passage three.")
            + Entry(book, Header(sample.HighlightOnRomanPage, sample.Date), "Passage four.")
            + Entry(book, Header(sample.BookmarkOnCover, sample.Date), string.Empty);

    private static string Header(string template, string date)
        => template.Replace(DatePlaceholder, date, StringComparison.Ordinal);

    private static string Entry(string book, string header, string body)
        => new StringBuilder()
            .Append(book).Append('\n')
            .Append(header).Append('\n')
            .Append('\n')
            .Append(body).Append('\n')
            .Append("==========\n")
            .ToString();
}
