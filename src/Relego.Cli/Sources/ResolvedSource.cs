namespace Relego.Cli.Sources;

/// <summary>A file to upload and a label to use if the server cannot identify it.</summary>
public sealed record ResolvedSource(string DisplayName, string ResolvedPath, string? ExpectedSource = null);
