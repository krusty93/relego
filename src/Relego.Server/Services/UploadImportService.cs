using Relego.Server.Models;
using Relego.Server.Parsing;
using Relego.Server.Sources;

namespace Relego.Server.Services;

/// <summary>
/// Parses an uploaded highlight export and turns it into a <see cref="SyncRequest"/>.
/// </summary>
/// <remarks>
/// The upload is untrusted: it is written to a temp file, routed by content sniffing
/// rather than by the client-supplied file name, and the temp file is always deleted.
/// The CLI and the web UI both upload the original export.
/// </remarks>
public sealed class UploadImportService(IEnumerable<IHighlightSource> sources, ILogger<UploadImportService> logger)
{
    /// <summary>Largest export accepted, in MiB, excluding multipart framing.</summary>
    public const int MaxUploadMiB = 64;

    /// <summary>Largest export accepted, in bytes.</summary>
    public const long MaxUploadBytes = MaxUploadMiB * 1024L * 1024;

    /// <summary>Guidance returned when an upload exceeds the file or request limit.</summary>
    public static string SizeLimitMessage => $"Upload one file of at most {MaxUploadMiB} MiB. Split larger Kindle exports between complete clippings.";

    /// <summary>
    /// Reads <paramref name="content"/> into a temp file, detects its format, and parses it.
    /// </summary>
    /// <exception cref="UploadImportException">The upload is empty, too large, or not a supported format.</exception>
    public async Task<UploadImportResult> ParseAsync(
        Stream content,
        string fileName,
        CancellationToken cancellationToken = default,
        TimeZoneInfo? sourceTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        var tempPath = Path.Combine(
            Path.GetTempPath(),
            "relego-upload-" + Guid.NewGuid().ToString("N"));

        try
        {
            var written = await WriteToTempAsync(content, tempPath, cancellationToken).ConfigureAwait(false);

            if (written == 0)
            {
                throw new UploadImportException("The uploaded file is empty.");
            }

            var source = DetectSource(tempPath);
            try
            {
                var result = await source.ReadAsync(tempPath, logger, cancellationToken, sourceTimeZone).ConfigureAwait(false);
                return new UploadImportResult(source.Descriptor, ValidateParsedResult(result, fileName));
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException)
            {
                throw new UploadImportException(
                    $"'{Path.GetFileName(fileName)}' could not be read as a {source.Descriptor.DisplayName} export: {ex.Message}",
                    ex);
            }
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private static ParseResult ValidateParsedResult(ParseResult result, string fileName)
    {
        var books = new List<ParsedBook>(result.Books.Count);
        var invalidAnnotations = 0;

        foreach (var book in result.Books)
        {
            if (string.IsNullOrWhiteSpace(book.Title))
            {
                throw new UploadImportException(
                    $"'{Path.GetFileName(fileName)}' contains a book without a title. Correct the export and upload it again.");
            }

            var highlights = book.Highlights
                .Where(highlight =>
                {
                    var isValid = !string.IsNullOrWhiteSpace(highlight.Text)
                        || !string.IsNullOrWhiteSpace(highlight.Note);
                    if (!isValid)
                        invalidAnnotations++;
                    return isValid;
                })
                .ToArray();

            if (highlights.Length > 0)
                books.Add(book with { Highlights = highlights });
        }

        if (invalidAnnotations > 0 && books.Count == 0)
        {
            throw new UploadImportException(
                $"'{Path.GetFileName(fileName)}' contains no annotations with text or a note. Remove blank entries and upload it again.");
        }

        return result with { Books = books };
    }

    /// <summary>Converts a parse result into the shared bulk-import request shape.</summary>
    public static SyncRequest ToSyncRequest(ParseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new SyncRequest
        {
            Books = [.. result.Books.Select(book => new SyncBookRequest
            {
                Title = book.Title,
                Author = book.Author,
                Highlights = [.. book.Highlights.Select(highlight => new SyncHighlightRequest
                {
                    Text = highlight.Text,
                    AddedOn = highlight.AddedOn,
                    Note = highlight.Note,
                    Position = highlight.Position,
                })],
            })],
        };
    }

    private static async Task<long> WriteToTempAsync(Stream content, string tempPath, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long written = 0;

        await using var file = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: buffer.Length,
            useAsync: true);

        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            written += read;

            if (written > MaxUploadBytes)
            {
                throw new UploadImportException(SizeLimitMessage);
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return written;
    }

    private IHighlightSource DetectSource(string path)
    {
        Span<byte> sample = stackalloc byte[512];
        using var stream = File.OpenRead(path);
        var read = stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false);

        foreach (var source in sources)
        {
            if (source.CanRead(sample[..read]))
                return source;
        }

        throw new UploadImportException(
            "Unrecognised file. Upload a Kindle 'My Clippings.txt' or a Kobo 'KoboReader.sqlite'.");
    }

    private void TryDelete(string path)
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
            logger.LogWarning(ex, "Could not delete the temporary export at {Path}", path);
        }
    }
}

/// <summary>A parsed upload together with the source it was recognised as.</summary>
public sealed record UploadImportResult(SourceDescriptor Source, ParseResult ParseResult);

/// <summary>An upload that cannot be accepted. The message is safe to show to the user.</summary>
public sealed class UploadImportException : Exception
{
    public UploadImportException(string message) : base(message)
    {
    }

    public UploadImportException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public UploadImportException()
    {
    }
}
