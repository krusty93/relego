using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Relego.Core.Contracts;

namespace Relego.Cli.Infrastructure;

/// <summary>
/// Typed HTTP client for all Relego server API calls.
/// Uses source-generated JSON context for trimming compatibility.
/// </summary>
public sealed class RelegoHttpClient(HttpClient http)
{
    public async Task<HighlightsResponse> GetHighlightsAsync(
        int page,
        int pageSize,
        string? query,
        int? bookId = null,
        string? chapterId = null,
        string? tag = null,
        CancellationToken ct = default)
    {
        var requestUri = $"/highlights?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            requestUri += $"&q={Uri.EscapeDataString(query)}";
        }

        if (bookId is not null)
        {
            requestUri += $"&bookId={bookId.Value}";
        }

        if (!string.IsNullOrWhiteSpace(chapterId))
        {
            requestUri += $"&chapterId={Uri.EscapeDataString(chapterId.Trim())}";
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            requestUri += $"&tag={Uri.EscapeDataString(tag.Trim())}";
        }

        return (await http.GetFromJsonAsync(requestUri, RelegoJsonContext.Default.HighlightsResponse, ct).ConfigureAwait(false))!;
    }

    public async Task<TableOfContentsResponse> GetChaptersAsync(int bookId, CancellationToken ct = default)
        => (await http.GetFromJsonAsync($"/books/{bookId}/chapters", RelegoJsonContext.Default.TableOfContentsResponse, ct).ConfigureAwait(false))!;

    public async Task<TagsResponse> GetTagsAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync("/tags", RelegoJsonContext.Default.TagsResponse, ct).ConfigureAwait(false))!;

    /// <summary>Streams one complete export to the server for identification, parsing and storage.</summary>
    public async Task<ImportResponse> ImportFileAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        using var file = new StreamContent(stream);
        using var form = new MultipartFormDataContent();
        form.Add(file, "file", Path.GetFileName(path));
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

    public async Task<SettingsResponse> GetSettingsAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync("/settings", RelegoJsonContext.Default.SettingsResponse, ct).ConfigureAwait(false))!;

    public async Task<SettingsResponse> PatchSettingsAsync(UpdateSettingsRequest request, CancellationToken ct = default)
    {
        var response = await http.PatchAsJsonAsync("/settings", request, RelegoJsonContext.Default.UpdateSettingsRequest, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync(RelegoJsonContext.Default.SettingsResponse, ct).ConfigureAwait(false))!;
    }

    public async Task<StatusResponse> GetStatusAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync("/status", RelegoJsonContext.Default.StatusResponse, ct).ConfigureAwait(false))!;

    public async Task<HttpResponseMessage> PostExcludeAsync(string type, int id, CancellationToken ct = default)
    {
        var response = await http.PostAsync($"/{type}s/{id}/exclusions", null, ct).ConfigureAwait(false);
        return response;
    }

    public async Task<HttpResponseMessage> DeleteExcludeAsync(string type, int id, CancellationToken ct = default)
    {
        var response = await http.DeleteAsync($"/{type}s/{id}/exclusions", ct).ConfigureAwait(false);
        return response;
    }

    public async Task<ExclusionsResponse> GetExclusionsAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync("/exclusions", RelegoJsonContext.Default.ExclusionsResponse, ct).ConfigureAwait(false))!;

    public Task<HttpResponseMessage> PostTestKindleEmailAsync(CancellationToken ct = default)
        => http.PostAsync("/settings/test-kindle-email", null, ct);

    public Task<HttpResponseMessage> PostTestRecapEmailAsync(CancellationToken ct = default)
        => http.PostAsync("/settings/test-recap-email", null, ct);

    public async Task<RecapTriggerResponse> TriggerRecapAsync(CancellationToken ct = default)
    {
        var response = await http.PostAsync("/recaps", null, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync(RelegoJsonContext.Default.RecapTriggerResponse, ct).ConfigureAwait(false))!;
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        using var response = await http.GetAsync("/healthz/live", ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    public async Task<HttpResponseMessage> PutWeightAsync(int highlightId, SetWeightRequest request, CancellationToken ct = default)
    {
        var response = await http.PutAsJsonAsync($"/highlights/{highlightId}/weight", request, RelegoJsonContext.Default.SetWeightRequest, ct).ConfigureAwait(false);
        return response;
    }

    public Task<HttpResponseMessage> DeleteHighlightAsync(int id, CancellationToken ct = default)
        => http.DeleteAsync($"/highlights/{id}", ct);

    public Task<HttpResponseMessage> RenameBookAsync(int bookId, RenameBookRequest request, CancellationToken ct = default)
        => http.PutAsJsonAsync($"/books/{bookId}/title", request, RelegoJsonContext.Default.RenameBookRequest, ct);

    public async Task<List<WeightedHighlightDto>> GetWeightsAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync("/highlights/weights", RelegoJsonContext.Default.ListWeightedHighlightDto, ct).ConfigureAwait(false))!;
}
