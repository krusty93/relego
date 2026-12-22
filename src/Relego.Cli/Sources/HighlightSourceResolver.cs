namespace Relego.Cli.Sources;

/// <summary>
/// Resolves an explicit file once, or finds every mounted export in registration order.
/// </summary>
/// <remarks>
/// Contains no per-source <c>switch</c>/<c>if</c> and no precedence: detection is owned by
/// each source, so a new source is picked up by the same loop once registered in DI
/// (FR-011, SC-010). DI registration order defines processing order.
/// </remarks>
public sealed class HighlightSourceResolver(IEnumerable<ISourceLocator> sources)
{
    private readonly IReadOnlyList<ISourceLocator> _sources = [.. sources];

    /// <summary>
    /// Resolves <paramref name="userPath"/> (or, when <see langword="null"/>, probes connected
    /// devices) into every detected source.
    /// </summary>
    public SourceResolution Resolve(string? userPath)
    {
        if (File.Exists(userPath))
        {
            // Only the server knows the format. A renamed export must not be uploaded twice.
            return new SourceResolution(true, [new ResolvedSource(Path.GetFileName(userPath), userPath)], [userPath]);
        }

        var found = new List<ResolvedSource>();
        var probed = new List<string>();

        foreach (var source in _sources)
        {
            var probe = source.Locate(userPath);
            probed.AddRange(probe.ProbedLocations);

            if (probe.FoundPath is not null)
            {
                found.Add(new ResolvedSource(source.DisplayName, probe.FoundPath, source.ExpectedSource));
            }
        }

        return new SourceResolution(found.Count > 0, found, probed);
    }
}
