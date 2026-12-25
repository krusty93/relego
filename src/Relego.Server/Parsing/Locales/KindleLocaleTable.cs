using System.Reflection;
using System.Text.Json;

namespace Relego.Server.Parsing.Locales;

/// <summary>
/// The Kindle UI strings a device writes into <c>My Clippings.txt</c> headers, one entry per
/// device language, loaded once from <c>kindle-clippings-locales.json</c> (ADR-012).
/// </summary>
public sealed class KindleLocaleTable
{
    private const string ResourceName = "Relego.Server.Parsing.Locales.kindle-clippings-locales.json";
    private const string NumberPlaceholder = "{n}";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly Lazy<KindleLocaleTable> DefaultTable = new(Load);

    private KindleLocaleTable(KindleLocaleDocument document)
    {
        Locales = document.Locales;
        RangeSeparators = [.. document.RangeSeparators.OrderByDescending(separator => separator.Length)];
        PositionMarkers = [.. document.PositionMarkers.OrderByDescending(marker => marker.Length)];
        PositionPatterns =
        [
            .. Locales
                .SelectMany(locale => locale.Positions.Page.Select(pattern => ReadPattern("page", pattern))
                    .Concat(locale.Positions.Location.Select(pattern => ReadPattern("location", pattern))))
                .Distinct()
                .OrderByDescending(pattern => pattern.Prefix.Length + pattern.Suffix.Length),
        ];
        MonthNumbers = ReadMonths(Locales);
        TypeKeywords = ReadTypeKeywords(Locales);
        Connectors = [.. Locales.SelectMany(locale => locale.Connectors).Distinct().OrderByDescending(connector => connector.Length)];
        AddedOnPhrases = [.. Locales.SelectMany(locale => locale.AddedOn).Distinct().OrderByDescending(phrase => phrase.Length)];
        Meridiems =
        [
            .. Locales
                .SelectMany(locale => (locale.Meridiem?.Am ?? []).Select(marker => (marker, Meridiem.Am))
                    .Concat((locale.Meridiem?.Pm ?? []).Select(marker => (marker, Meridiem.Pm))))
                .Distinct()
                .OrderByDescending(entry => entry.marker.Length),
        ];
        DateMarkers =
        [
            .. Locales
                .SelectMany(locale => (locale.DateMarkers?.Year ?? []).Select(marker => (marker, DatePart.Year))
                    .Concat((locale.DateMarkers?.Month ?? []).Select(marker => (marker, DatePart.Month)))
                    .Concat((locale.DateMarkers?.Day ?? []).Select(marker => (marker, DatePart.Day))))
                .Distinct()
                .OrderByDescending(entry => entry.marker.Length),
        ];
    }

    /// <summary>The table embedded in the server.</summary>
    public static KindleLocaleTable Default => DefaultTable.Value;

    /// <summary>Every device language the table knows, in file order.</summary>
    public IReadOnlyList<KindleLocale> Locales { get; }

    /// <summary>Strings that join the two ends of a position range, longest first.</summary>
    public IReadOnlyList<string> RangeSeparators { get; }

    /// <summary>Strings a device may write between a position word and its number, longest first.</summary>
    public IReadOnlyList<string> PositionMarkers { get; }

    /// <summary>The page and location forms of every locale, most specific first.</summary>
    public IReadOnlyList<PositionPattern> PositionPatterns { get; }

    /// <summary>Every month name of every locale, matched without case, mapped to its month number.</summary>
    internal IReadOnlyDictionary<string, int> MonthNumbers { get; }

    /// <summary>Every entry-type word of every locale with the type it names, longest first.</summary>
    internal IReadOnlyList<(string Keyword, KindleEntryType Type)> TypeKeywords { get; }

    /// <summary>Every word joining an entry type to its position, or a position to its type, longest first.</summary>
    internal IReadOnlyList<string> Connectors { get; }

    /// <summary>Every phrase opening the added-on part of a header, longest first.</summary>
    internal IReadOnlyList<string> AddedOnPhrases { get; }

    /// <summary>Every morning and afternoon marker, longest first.</summary>
    internal IReadOnlyList<(string Marker, Meridiem Meridiem)> Meridiems { get; }

    /// <summary>Every marker following the year, month or day of a numeric date, longest first.</summary>
    internal IReadOnlyList<(string Marker, DatePart Part)> DateMarkers { get; }

    /// <summary>Reads a table from JSON in the embedded resource's format.</summary>
    /// <param name="json">The table as JSON.</param>
    /// <returns>The parsed table.</returns>
    /// <exception cref="InvalidOperationException">The JSON does not describe a table.</exception>
    public static KindleLocaleTable Parse(string json)
    {
        var document = JsonSerializer.Deserialize<KindleLocaleDocument>(json, SerializerOptions)
            ?? throw new InvalidOperationException("The Kindle locale table is empty.");

        return new KindleLocaleTable(document);
    }

    private static KindleLocaleTable Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream);

        return Parse(reader.ReadToEnd());
    }

    private static Dictionary<string, int> ReadMonths(IEnumerable<KindleLocale> locales)
    {
        var months = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in locales)
        {
            for (var index = 0; index < locale.Months.Count; index++)
            {
                foreach (var name in locale.Months[index])
                {
                    if (!months.TryAdd(name, index + 1) && months[name] != index + 1)
                    {
                        throw new InvalidOperationException(
                            $"Month name '{name}' of locale '{locale.Id}' already names month {months[name]}.");
                    }
                }
            }
        }

        return months;
    }

    private static List<(string Keyword, KindleEntryType Type)> ReadTypeKeywords(IEnumerable<KindleLocale> locales)
    {
        var types = new Dictionary<string, KindleEntryType>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in locales)
        {
            var named = locale.Types.Highlight.Select(keyword => (keyword, KindleEntryType.Highlight))
                .Concat(locale.Types.Note.Select(keyword => (keyword, KindleEntryType.Note)))
                .Concat(locale.Types.Bookmark.Select(keyword => (keyword, KindleEntryType.Bookmark)));

            foreach (var (keyword, type) in named)
            {
                if (!types.TryAdd(keyword, type) && types[keyword] != type)
                {
                    throw new InvalidOperationException(
                        $"Entry type '{keyword}' of locale '{locale.Id}' already names a {types[keyword]}.");
                }
            }
        }

        return [.. types.Select(entry => (entry.Key, entry.Value)).OrderByDescending(entry => entry.Key.Length)];
    }

    private static PositionPattern ReadPattern(string kind, string pattern)
    {
        var placeholder = pattern.IndexOf(NumberPlaceholder, StringComparison.Ordinal);

        return placeholder < 0
            ? new PositionPattern(kind, pattern, string.Empty)
            : new PositionPattern(kind, pattern[..placeholder], pattern[(placeholder + NumberPlaceholder.Length)..]);
    }

    private sealed record KindleLocaleDocument
    {
        public IReadOnlyList<string> RangeSeparators { get; init; } = [];

        public IReadOnlyList<string> PositionMarkers { get; init; } = [];

        public IReadOnlyList<KindleLocale> Locales { get; init; } = [];
    }
}

/// <summary>The header strings of one Kindle device language.</summary>
public sealed record KindleLocale
{
    /// <summary>BCP 47 language tag, such as <c>it</c> or <c>pt-BR</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The language's name as the device shows it.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// How the strings are known: <c>device-verified</c> (seen in a file a device wrote),
    /// <c>parser-fixture</c> (in a header line from another project's public test data) or
    /// <c>unverified</c> (other public sources only).
    /// </summary>
    public required string Provenance { get; init; }

    /// <summary>Public references for the strings.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>The words that name each entry type.</summary>
    public required KindleLocaleTypes Types { get; init; }

    /// <summary>Words joining the entry type to its position, such as <c>on</c> or <c>alla</c>.</summary>
    public IReadOnlyList<string> Connectors { get; init; } = [];

    /// <summary>The page and location forms.</summary>
    public required KindleLocalePositions Positions { get; init; }

    /// <summary>The phrases that introduce the date.</summary>
    public IReadOnlyList<string> AddedOn { get; init; } = [];

    /// <summary>Twelve lists of month names, January first; empty when months are written as numbers.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Months { get; init; } = [];

    /// <summary>The morning and afternoon markers of a 12-hour clock, or <c>null</c> for a 24-hour clock.</summary>
    public KindleLocaleMeridiem? Meridiem { get; init; }

    /// <summary>The characters following the year, month and day of a numeric date, or <c>null</c>.</summary>
    public KindleLocaleDateMarkers? DateMarkers { get; init; }
}

/// <summary>The words naming each entry type in one language.</summary>
public sealed record KindleLocaleTypes
{
    /// <summary>Words naming a highlight.</summary>
    public IReadOnlyList<string> Highlight { get; init; } = [];

    /// <summary>Words naming a note.</summary>
    public IReadOnlyList<string> Note { get; init; } = [];

    /// <summary>Words naming a bookmark.</summary>
    public IReadOnlyList<string> Bookmark { get; init; } = [];
}

/// <summary>
/// The page and location forms of one language: a word the number follows, or a pattern with
/// <c>{n}</c> where the number sits inside or before the word.
/// </summary>
public sealed record KindleLocalePositions
{
    /// <summary>Page forms.</summary>
    public IReadOnlyList<string> Page { get; init; } = [];

    /// <summary>Location forms.</summary>
    public IReadOnlyList<string> Location { get; init; } = [];
}

/// <summary>The markers of a 12-hour clock.</summary>
public sealed record KindleLocaleMeridiem
{
    /// <summary>Morning markers.</summary>
    public IReadOnlyList<string> Am { get; init; } = [];

    /// <summary>Afternoon markers.</summary>
    public IReadOnlyList<string> Pm { get; init; } = [];
}

/// <summary>The characters that follow each part of a numeric date, such as <c>年</c>, <c>月</c> and <c>日</c>.</summary>
public sealed record KindleLocaleDateMarkers
{
    /// <summary>Markers following the year.</summary>
    public IReadOnlyList<string> Year { get; init; } = [];

    /// <summary>Markers following the month.</summary>
    public IReadOnlyList<string> Month { get; init; } = [];

    /// <summary>Markers following the day.</summary>
    public IReadOnlyList<string> Day { get; init; } = [];
}

/// <summary>One way a language writes a page or location: the text before and after its number.</summary>
/// <param name="Kind"><c>page</c> or <c>location</c>.</param>
/// <param name="Prefix">Text before the number; empty when the number comes first.</param>
/// <param name="Suffix">Text after the number; empty when nothing follows it.</param>
public sealed record PositionPattern(string Kind, string Prefix, string Suffix);
