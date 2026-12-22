using Relego.Cli.Sources;
using Relego.Tests.Sources.Support;

namespace Relego.Tests.Sources;

public sealed class HighlightSourceResolverTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private static HighlightSourceResolver CreateResolver()
        => new([new KindleDetector(), new KoboDetector()]);

    private string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "relego-resolver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    // ── T029 ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("My Clippings.txt")]
    [InlineData("kindle-export.txt")]
    [InlineData("my clippings.TXT")]
    [InlineData("export.dat")]
    public void Resolve_ExplicitFile_ReturnsSinglePathForServerDetection(string name)
    {
        var dir = NewTempDir();
        var clippings = Path.Combine(dir, name);
        File.WriteAllText(clippings, "ignored");

        var resolution = CreateResolver().Resolve(clippings);

        Assert.True(resolution.Found);
        var resolved = Assert.Single(resolution.Sources);
        Assert.Equal(name, resolved.DisplayName);
        Assert.Equal(clippings, resolved.ResolvedPath);
        Assert.Null(resolved.ExpectedSource);
        Assert.Equal([clippings], resolution.ProbedLocations);
    }

    [Fact]
    public void Resolve_DirectoryWithDocumentsClippings_RoutesToKindle()
    {
        var dir = NewTempDir();
        var documents = Path.Combine(dir, "documents");
        Directory.CreateDirectory(documents);
        var clippings = Path.Combine(documents, "My Clippings.txt");
        File.WriteAllText(clippings, "ignored");

        var resolution = CreateResolver().Resolve(dir);

        Assert.True(resolution.Found);
        var resolved = Assert.Single(resolution.Sources);
        Assert.Equal("Kindle", resolved.DisplayName);
        Assert.Equal("kindle", resolved.ExpectedSource);
        Assert.Equal(clippings, resolved.ResolvedPath);
    }

    // ── T030 ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("KoboReader.sqlite")]
    [InlineData("backup.db")]
    [InlineData("misleading.txt")]
    public void Resolve_KoboDatabase_ReturnsSinglePathRegardlessOfName(string name)
    {
        var dir = NewTempDir();
        var kobo = Path.Combine(dir, name);
        File.Copy(TestFixtures.KoboFixturePath(), kobo);

        var resolution = CreateResolver().Resolve(kobo);

        Assert.True(resolution.Found);
        var resolved = Assert.Single(resolution.Sources);
        Assert.Equal(kobo, resolved.ResolvedPath);
    }

    [Fact]
    public void Resolve_DirectoryWithKoboDatabase_RoutesToKobo()
    {
        var dir = NewTempDir();
        var koboDir = Path.Combine(dir, ".kobo");
        Directory.CreateDirectory(koboDir);
        var kobo = Path.Combine(koboDir, "KoboReader.sqlite");
        File.Copy(TestFixtures.KoboFixturePath(), kobo);

        var resolution = CreateResolver().Resolve(dir);

        Assert.True(resolution.Found);
        var resolved = Assert.Single(resolution.Sources);
        Assert.Equal("Kobo", resolved.DisplayName);
        Assert.Equal("kobo", resolved.ExpectedSource);
        Assert.Equal(kobo, resolved.ResolvedPath);
    }

    // ── T031 ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_DirectoryWithNeitherSource_ReturnsNotFoundWithBothProbedLocations()
    {
        var dir = NewTempDir();

        var resolution = CreateResolver().Resolve(dir);

        Assert.False(resolution.Found);
        Assert.Empty(resolution.Sources);
        Assert.Contains(resolution.ProbedLocations, p => p.EndsWith("My Clippings.txt", StringComparison.Ordinal));
        Assert.Contains(
            resolution.ProbedLocations,
            p => p.EndsWith(Path.Combine(".kobo", "KoboReader.sqlite"), StringComparison.Ordinal));
    }

    // ── T032 ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_DirectoryWithBothSources_ReturnsBothWithoutPrecedence()
    {
        var dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "My Clippings.txt"), "ignored");
        var koboDir = Path.Combine(dir, ".kobo");
        Directory.CreateDirectory(koboDir);
        File.Copy(TestFixtures.KoboFixturePath(), Path.Combine(koboDir, "KoboReader.sqlite"));

        var resolution = CreateResolver().Resolve(dir);

        Assert.True(resolution.Found);
        Assert.Equal(2, resolution.Sources.Count);
        Assert.Equal(["Kindle", "Kobo"], resolution.Sources.Select(s => s.DisplayName));
    }
}
