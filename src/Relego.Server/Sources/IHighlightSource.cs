using Relego.Server.Parsing;

namespace Relego.Server.Sources;

/// <summary>Recognizes and reads an uploaded export, independently of its name or original path.</summary>
public interface IHighlightSource
{
    /// <summary>Identity reported in the import summary.</summary>
    SourceDescriptor Descriptor { get; }

    /// <summary>Checks the first up to 512 bytes of a non-empty upload.</summary>
    bool CanRead(ReadOnlySpan<byte> sample);

    /// <summary>Reads the staged export, attaching notes and removing in-file duplicates.</summary>
    Task<ParseResult> ReadAsync(
        string path,
        ILogger? logger = null,
        CancellationToken cancellationToken = default,
        TimeZoneInfo? sourceTimeZone = null);
}
