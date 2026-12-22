namespace Relego.Server.Parsing;

/// <summary>
/// The complete output of parsing a highlight export.
/// </summary>
public record ParseResult(
    IReadOnlyList<ParsedBook> Books,
    int TotalEntriesProcessed,
    int DuplicatesRemoved);
