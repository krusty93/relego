using Relego.Server.Parsing;

namespace Relego.Server.Sources;

/// <summary>Reads Kindle text exports.</summary>
public sealed class KindleClippingsSource : IHighlightSource
{
    /// <inheritdoc />
    public SourceDescriptor Descriptor { get; } = new("kindle", "Kindle");

    /// <inheritdoc />
    public bool CanRead(ReadOnlySpan<byte> sample)
        => HasTextByteOrderMark(sample) || !sample.Contains((byte)0);

    /// <inheritdoc />
    public Task<ParseResult> ReadAsync(
        string path,
        ILogger? logger = null,
        CancellationToken cancellationToken = default,
        TimeZoneInfo? sourceTimeZone = null)
        => ClippingsParser.ParseAsync(path, logger, cancellationToken, sourceTimeZone);

    private static bool HasTextByteOrderMark(ReadOnlySpan<byte> sample)
        => sample.StartsWith(Utf32LittleEndianBom)
            || sample.StartsWith(Utf32BigEndianBom)
            || sample.StartsWith(Utf16LittleEndianBom)
            || sample.StartsWith(Utf16BigEndianBom);

    private static ReadOnlySpan<byte> Utf32LittleEndianBom => [0xFF, 0xFE, 0x00, 0x00];
    private static ReadOnlySpan<byte> Utf32BigEndianBom => [0x00, 0x00, 0xFE, 0xFF];
    private static ReadOnlySpan<byte> Utf16LittleEndianBom => [0xFF, 0xFE];
    private static ReadOnlySpan<byte> Utf16BigEndianBom => [0xFE, 0xFF];
}
