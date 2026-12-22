using System.Text.Json;
using Microsoft.Extensions.Logging;
using Relego.Cli.Infrastructure;
using Relego.Cli.Sources;
using Relego.Core.Contracts;

namespace Relego.Cli.Import;

public sealed class ClippingsImportWorkflow(
    RelegoImportHttpClient client,
    HighlightSourceResolver resolver,
    ILogger<ClippingsImportWorkflow> logger)
{
    public async Task<ClippingsImportOutcome> ExecuteAsync(ClippingsImportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (resolution, terminal) = await ResolveAsync(options, cancellationToken).ConfigureAwait(false);
        if (terminal is not null)
        {
            return terminal;
        }

        var outcomes = new List<ClippingsImportOutcome>(resolution!.Sources.Count);
        foreach (var resolved in resolution.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await ImportSourceAsync(resolved, cancellationToken).ConfigureAwait(false));
        }

        if (outcomes.Count == 1)
            return outcomes[0];

        var representative = outcomes.FirstOrDefault(o => o.Status == ClippingsImportStatus.Succeeded)
            ?? outcomes.FirstOrDefault(o => o.IsSuccessful) ?? outcomes[0];
        return new ClippingsImportOutcome
        {
            Status = representative.Status,
            Message = representative.Message,
            SourceOutcomes = outcomes
        };
    }

    private async Task<(SourceResolution? Resolution, ClippingsImportOutcome? Terminal)> ResolveAsync(
        ClippingsImportOptions options,
        CancellationToken cancellationToken)
    {
        var userPath = string.IsNullOrWhiteSpace(options.FilePath) ? null : options.FilePath.Trim();

        var resolution = resolver.Resolve(userPath);
        if (resolution.Found)
        {
            return (resolution, null);
        }

        // Nothing detected — give the interactive prompt a chance to supply a path.
        if (options.ResolvePathAsync is not null)
        {
            var prompted = await options
                .ResolvePathAsync(new ClippingsImportPathPromptRequest(DetectedPath: null), cancellationToken)
                .ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(prompted))
            {
                return (null, ClippingsImportOutcome.Cancelled());
            }

            prompted = prompted.Trim();
            var promptedResolution = resolver.Resolve(prompted);
            return promptedResolution.Found
                ? (promptedResolution, null)
                : (null, NotFoundOutcome(prompted, promptedResolution));
        }

        return (null, NotFoundOutcome(userPath, resolution));
    }

    private static ClippingsImportOutcome NotFoundOutcome(string? userPath, SourceResolution resolution)
    {
        // An explicit path the user named but that does not exist → actionable "file not found".
        if (!string.IsNullOrWhiteSpace(userPath) && !File.Exists(userPath) && !Directory.Exists(userPath))
        {
            return ClippingsImportOutcome.FileNotFound(userPath);
        }

        return ClippingsImportOutcome.NotDetected(resolution.ProbedLocations);
    }

    private async Task<ClippingsImportOutcome> ImportSourceAsync(
        ResolvedSource resolved,
        CancellationToken cancellationToken)
    {
        var path = resolved.ResolvedPath;
        logger.LogDebug("Uploading export from {Path}", path);

        try
        {
            var response = await client.ImportFileAsync(path, cancellationToken).ConfigureAwait(false);
            if (resolved.ExpectedSource is not null
                && !string.Equals(response.Source, resolved.ExpectedSource, StringComparison.OrdinalIgnoreCase))
            {
                var error = new JsonException(
                    $"Expected the server to identify the detected {resolved.DisplayName} source as '{resolved.ExpectedSource}', but it returned '{response.Source}'.");
                return Failure(
                    ClippingsImportStatus.InvalidResponse,
                    error,
                    $"Invalid import response: detected {resolved.DisplayName}, but the server identified {response.SourceName}.");
            }

            return new ClippingsImportOutcome
            {
                Status = response.HighlightsParsed == 0
                    ? ClippingsImportStatus.NoHighlightsFound
                    : ClippingsImportStatus.Succeeded,
                FilePath = path,
                SourceName = response.SourceName,
                Response = response
            };
        }
        catch (HttpRequestException ex) when (ex.StatusCode >= System.Net.HttpStatusCode.InternalServerError)
        {
            return Failure(ClippingsImportStatus.UploadFailed, ex, $"The server failed to import the file (HTTP {(int)ex.StatusCode}). Check the server logs and retry.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            return Failure(ClippingsImportStatus.Rejected, ex, $"Server rejected the upload: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Failure(ClippingsImportStatus.ServerError, ex, $"Cannot reach the server: {ex.Message}");
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(ClippingsImportStatus.UploadFailed, ex, "The upload timed out. Check the server and try again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(ClippingsImportStatus.ReadFailed, ex, $"Cannot read '{path}': {ex.Message}");
        }
        catch (JsonException ex)
        {
            return Failure(ClippingsImportStatus.InvalidResponse, ex, "Invalid import response. Check the server URL and version.");
        }

        ClippingsImportOutcome Failure(ClippingsImportStatus status, Exception error, string message)
        {
            logger.LogWarning(error, "Failed to import {Path}", path);
            return new ClippingsImportOutcome
            {
                Status = status,
                SourceName = resolved.DisplayName,
                FilePath = path,
                Message = message,
                Error = error
            };
        }
    }
}

public sealed record ClippingsImportOptions
{
    public string? FilePath { get; init; }

    public Func<ClippingsImportPathPromptRequest, CancellationToken, ValueTask<string?>>? ResolvePathAsync { get; init; }
}

public sealed record ClippingsImportPathPromptRequest(string? DetectedPath);

public enum ClippingsImportStatus
{
    Cancelled,
    FileNotFound,
    ReadFailed,
    Rejected,
    UploadFailed,
    InvalidResponse,
    NoHighlightsFound,
    ServerError,
    Succeeded
}

public sealed record ClippingsImportOutcome
{
    public required ClippingsImportStatus Status { get; init; }

    public string? FilePath { get; init; }

    public string? Message { get; init; }

    public ImportResponse? Response { get; init; }

    public Exception? Error { get; init; }

    /// <summary>
    /// The source that produced this outcome, when known. <see langword="null"/> for an
    /// aggregate outcome that combines several sources or a pre-import terminal result.
    /// </summary>
    public string? SourceName { get; init; }

    /// <summary>
    /// The per-source outcomes when more than one source was imported in a single run
    /// (both devices connected). Empty for the common single-source case.
    /// </summary>
    public IReadOnlyList<ClippingsImportOutcome> SourceOutcomes { get; init; } = [];

    /// <summary>
    /// Every location that detection checked, populated on a not-detected outcome so the
    /// error names exactly what was looked for and where (FR-009).
    /// </summary>
    public IReadOnlyList<string> ProbedLocations { get; init; } = [];

    public bool IsSuccessful => Status is ClippingsImportStatus.NoHighlightsFound or ClippingsImportStatus.Succeeded;

    public static ClippingsImportOutcome Cancelled() => new()
    {
        Status = ClippingsImportStatus.Cancelled,
        Message = "Import cancelled."
    };

    public static ClippingsImportOutcome FileNotFound(string filePath) => new()
    {
        Status = ClippingsImportStatus.FileNotFound,
        FilePath = filePath,
        Message = $"File not found: {filePath}"
    };

    public static ClippingsImportOutcome NotDetected(IReadOnlyList<string> probedLocations) => new()
    {
        Status = ClippingsImportStatus.FileNotFound,
        Message = probedLocations.Count == 0
            ? "No Kindle or Kobo source detected."
            : "No Kindle or Kobo source detected. Checked: " + string.Join(", ", probedLocations),
        ProbedLocations = probedLocations
    };
}
