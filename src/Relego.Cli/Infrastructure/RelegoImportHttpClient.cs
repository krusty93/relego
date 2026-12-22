using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Relego.Core.Contracts;

namespace Relego.Cli.Infrastructure;

/// <summary>
/// Typed HTTP client for file imports, which can take longer than ordinary CLI requests.
/// </summary>
public sealed class RelegoImportHttpClient(HttpClient http)
{
    /// <summary>Streams one complete export to the server for identification, parsing and storage.</summary>
    public async Task<ImportResponse> ImportFileAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        using var file = new StreamContent(stream);
        using var form = new MultipartFormDataContent();
        using var timeZone = new StringContent(GetLocalTimeZoneId());
        form.Add(file, "file", Path.GetFileName(path));
        form.Add(timeZone, "timeZoneId");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/imports") { Content = form };
        request.Headers.ExpectContinue = true;

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            throw new HttpRequestException(
                "Use a file up to 64 MiB. For smaller files, check the reverse proxy's request size limit.",
                null, response.StatusCode);
        }

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            ImportProblem? problem;
            try
            {
                problem = await response.Content.ReadFromJsonAsync(RelegoJsonContext.Default.ImportProblem, ct).ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                throw new HttpRequestException("Check the file and upload a Kindle or Kobo export.", ex, response.StatusCode);
            }

            var message = problem?.Errors?.GetValueOrDefault("file")?.FirstOrDefault()
                ?? problem?.Detail ?? problem?.Title ?? "Check the file and upload a Kindle or Kobo export.";
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync(RelegoJsonContext.Default.ImportResponse, ct).ConfigureAwait(false);
        return result is not null && !string.IsNullOrWhiteSpace(result.SourceName)
            ? result
            : throw new JsonException("Missing import summary.");
    }

    private static string GetLocalTimeZoneId()
    {
        var localTimeZoneId = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(localTimeZoneId, out var ianaTimeZoneId)
            ? ianaTimeZoneId
            : localTimeZoneId;
    }
}
