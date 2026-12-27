namespace Relego.Tests.Sources.Support;

/// <summary>
/// Resolves committed test fixtures from the <c>Fixtures/</c> folder inside the test
/// project by walking up from the test assembly location. The folder lives under
/// <c>src/Relego.Tests/</c>, so it is present both locally and in the CI Docker image
/// (which copies the whole <c>src/</c> tree) — no copy-to-output or repo-root layout required.
/// </summary>
internal static class TestFixtures
{
    public static string KoboFixturePath() => Resolve("kobo-highlights.sqlite");

    public static string KindleFixturePath() => Resolve("kindle-highlights.txt");

    /// <summary>
    /// The four-entry export from issue #536, in the header format of a Kindle set to Italian: a
    /// highlight, a note inside it, a highlight by location alone after a double space, and a bookmark.
    /// </summary>
    public static string KindleItalianFixturePath() => Resolve("kindle-italian-clippings.txt");

    /// <summary>
    /// Clippings that exercise the whole annotation vocabulary (headings, tags, a stitched
    /// passage). Also imported by the web end-to-end suite, which locates it by relative path.
    /// </summary>
    public static string AnnotationVocabularyFixturePath() =>
        Resolve("annotation-vocabulary.txt");

    private static string Resolve(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Fixtures", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            $"Could not locate Fixtures/{fileName} by walking up from {AppContext.BaseDirectory}");
    }
}
