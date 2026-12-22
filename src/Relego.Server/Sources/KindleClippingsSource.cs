using Relego.Server.Parsing;

namespace Relego.Server.Sources;

/// <summary>Reads Kindle text exports.</summary>
public sealed class KindleClippingsSource : IHighlightSource
{
    /// <inheritdoc />
    public SourceDescriptor Descriptor { get; } = new("kindle", "Kindle");

    /// <inheritdoc />
    public bool CanRead(ReadOnlySpan<byte> sample) => !sample.Contains((byte)0);

    /// <inheritdoc />
    public Task<ParseResult> ReadAsync(string path, ILogger? logger = null, CancellationToken cancellationToken = default)
        => ClippingsParser.ParseAsync(path, logger, cancellationToken);
}
