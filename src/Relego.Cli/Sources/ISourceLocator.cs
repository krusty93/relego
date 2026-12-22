namespace Relego.Cli.Sources;

/// <summary>Finds an export on a mounted device without reading its contents.</summary>
public interface ISourceLocator
{
    /// <summary>Device name for diagnostics before the server identifies the file.</summary>
    string DisplayName { get; }

    /// <summary>Checks a device directory, or the default mount locations when no directory is given.</summary>
    SourceProbe Locate(string? directory);
}
