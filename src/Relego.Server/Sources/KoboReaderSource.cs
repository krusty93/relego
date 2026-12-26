using System.Globalization;
using Microsoft.Data.Sqlite;
using Relego.Server.Parsing;

namespace Relego.Server.Sources;

/// <summary>
/// Reads highlights and notes from a Kobo <c>KoboReader.sqlite</c> database and
/// normalizes them into the same <see cref="ParseResult"/> the Kindle parser
/// produces, so everything downstream is source-agnostic (FR-010).
/// </summary>
/// <remarks>
/// Only a temporary copy is opened with SQLite, read-only and without pooling.
/// The reader removes it before the upload service deletes the staged export.
/// </remarks>
public sealed class KoboReaderSource : IHighlightSource
{
    private static ReadOnlySpan<byte> SqliteHeader => "SQLite format 3\0"u8;

    private const string ReadQuery =
        "SELECT c.Title, c.Attribution, b.Text, b.Annotation, b.Type, b.DateCreated, b.Hidden " +
        "FROM Bookmark b JOIN content c ON b.VolumeID = c.ContentID " +
        "ORDER BY c.Title, b.DateCreated;";

    /// <inheritdoc />
    public SourceDescriptor Descriptor { get; } = new("kobo", "Kobo");

    /// <inheritdoc />
    public bool CanRead(ReadOnlySpan<byte> sample) => sample.StartsWith(SqliteHeader);

    /// <inheritdoc />
    public async Task<ParseResult> ReadAsync(
        string path,
        ILogger? logger = null,
        CancellationToken cancellationToken = default,
        TimeZoneInfo? sourceTimeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Kobo database not found at '{path}'.", path);
        }

        var tempPath = Path.Combine(
            Path.GetTempPath(),
            "relego-kobo-" + Guid.NewGuid().ToString("N") + ".sqlite");

        try
        {
            File.Copy(path, tempPath);
            ValidateSqliteHeader(tempPath);

            var (rows, totalBookmarks, orphanedCount) =
                await ReadDatabaseAsync(tempPath, cancellationToken).ConfigureAwait(false);

            if (orphanedCount > 0)
            {
                logger?.LogWarning(
                    "Skipped {OrphanedCount} orphaned Kobo bookmark(s) with no matching book entry.",
                    orphanedCount);
            }

            var diagnostics = Enumerable
                .Repeat(new EntryDiagnostic(null, EntryDiagnosticOutcome.Skipped, EntryDiagnosticReasons.KoboNoBook), orphanedCount)
                .ToList();
            var (clippings, ignored) = Classify(rows, logger, diagnostics);

            return HighlightAggregator.Aggregate(clippings, totalBookmarks, ignored, diagnostics);
        }
        catch (SqliteException ex)
        {
            if (ex.SqliteErrorCode is 1 or 11 or 26)
            {
                logger?.LogWarning(
                    ex,
                    "Could not read the uploaded Kobo database (SQLite error {SqliteErrorCode}).",
                    ex.SqliteErrorCode);
            }
            else
            {
                logger?.LogError(
                    ex,
                    "Failed to read the uploaded Kobo database (SQLite error {SqliteErrorCode}).",
                    ex.SqliteErrorCode);
            }

            throw new InvalidDataException("Upload a complete, readable copy of KoboReader.sqlite.", ex);
        }
        finally
        {
            TryDelete(tempPath, logger);
        }
    }

    private void ValidateSqliteHeader(string tempPath)
    {
        Span<byte> header = stackalloc byte[SqliteHeader.Length];
        using var stream = File.OpenRead(tempPath);
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (!CanRead(header[..read]))
        {
            throw new InvalidDataException("The file is not a valid Kobo database (missing SQLite header).");
        }
    }

    private static async Task<(List<KoboBookmarkRow> Rows, int TotalBookmarks, int OrphanedCount)> ReadDatabaseAsync(
        string tempPath,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = tempPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        EnsureTableExists(connection, "Bookmark");
        EnsureTableExists(connection, "content");

        var totalBookmarks = await CountAsync(connection, "SELECT COUNT(*) FROM Bookmark;", cancellationToken)
            .ConfigureAwait(false);
        var orphanedCount = await CountAsync(
            connection,
            "SELECT COUNT(*) FROM Bookmark b LEFT JOIN content c ON b.VolumeID = c.ContentID WHERE c.ContentID IS NULL;",
            cancellationToken).ConfigureAwait(false);

        var rows = new List<KoboBookmarkRow>(totalBookmarks);

        await using var command = connection.CreateCommand();
        command.CommandText = ReadQuery;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new KoboBookmarkRow(
                Title: reader.GetString(0),
                Author: reader.IsDBNull(1) ? null : reader.GetString(1),
                Text: reader.IsDBNull(2) ? null : reader.GetString(2),
                Annotation: reader.IsDBNull(3) ? null : reader.GetString(3),
                Type: reader.IsDBNull(4) ? null : reader.GetString(4),
                DateCreated: reader.IsDBNull(5) ? null : reader.GetString(5),
                Hidden: reader.IsDBNull(6) ? null : reader.GetValue(6)?.ToString()));
        }

        return (rows, totalBookmarks, orphanedCount);
    }

    /// <summary>
    /// Turns rows into clippings. Hidden rows and dog-ears carry nothing to import and are counted
    /// as ignored; a row with no passage or note Relego can store is reported as skipped.
    /// </summary>
    private static (List<RawClipping> Clippings, int Ignored) Classify(
        IReadOnlyList<KoboBookmarkRow> rows,
        ILogger? logger,
        List<EntryDiagnostic> diagnostics)
    {
        var clippings = new List<RawClipping>(rows.Count);
        var ignored = 0;
        var skipped = 0;

        foreach (var row in rows)
        {
            if (IsTruthy(row.Hidden) || string.Equals(row.Type, "dogear", StringComparison.OrdinalIgnoreCase))
            {
                ignored++;
                continue;
            }

            var hasText = !string.IsNullOrWhiteSpace(row.Text);
            var hasAnnotation = !string.IsNullOrWhiteSpace(row.Annotation);
            var isNote = string.Equals(row.Type, "note", StringComparison.OrdinalIgnoreCase);
            if (!hasText && (!hasAnnotation || !isNote))
            {
                skipped++;
                diagnostics.Add(new EntryDiagnostic(null, EntryDiagnosticOutcome.Skipped, EntryDiagnosticReasons.KoboTextless));
                continue;
            }

            // A Kobo note keeps its anchored passage as the text and the typed comment as the note,
            // so the note reaches the annotation identity with its own position. An annotation with
            // no passage becomes a note-only annotation.
            clippings.Add(new RawClipping(
                Title: row.Title,
                Author: NormalizeAuthor(row.Author),
                Location: null,
                AddedOn: ParseDate(row.DateCreated),
                Text: hasText ? row.Text! : string.Empty,
                Note: hasAnnotation ? row.Annotation : null));
        }

        if (ignored + skipped > 0)
        {
            logger?.LogInformation(
                "Skipped {SkippedCount} Kobo bookmark(s) (hidden, dogear, or text-less).",
                ignored + skipped);
        }

        return (clippings, ignored);
    }

    private static void EnsureTableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        if (command.ExecuteScalar() is null)
        {
            throw new InvalidDataException(
                $"The database is missing the required '{table}' table. Upload KoboReader.sqlite from the .kobo folder.");
        }
    }

    private static async Task<int> CountAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static bool IsTruthy(string? value)
        => value is not null
            && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");

    private static string? NormalizeAuthor(string? author)
        => string.IsNullOrWhiteSpace(author) ? null : author;

    private static DateTimeOffset? ParseDate(string? raw)
        => DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    private static void TryDelete(string path, ILogger? logger)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Could not delete the temporary Kobo database at {Path}", path);
        }
    }
}
