using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>The engine could not be reached or is overloaded: not the media file's fault, so it must not count as a failure.</summary>
public sealed class EngineUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class JobStatus
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("stage")] public string Stage { get; set; } = "";
    [JsonPropertyName("progress")] public double Progress { get; set; }
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
}

/// <summary>Talks to the Asubz engine (see engine/asubz_engine/server.py).</summary>
public sealed class EngineClient
{
    private readonly HttpClient _http;
    private readonly ILogger _log;

    public EngineClient(HttpClient http, string baseUrl, string apiKey, ILogger log)
    {
        _http = http;
        _http.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromMinutes(30);   // uploads of long films
        if (!string.IsNullOrWhiteSpace(apiKey)) _http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        _log = log;
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try { using var r = await _http.GetAsync("v1/health", ct).ConfigureAwait(false); return r.IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    private static async Task<T> Transport<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try { return await call().ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.StatusCode is null or >= System.Net.HttpStatusCode.InternalServerError)
        { throw new EngineUnavailableException($"engine unavailable: {e.Message}", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        { throw new EngineUnavailableException("engine request timed out", e); }
    }

    public Task<string> SubmitAsync(string audioPath, IEnumerable<string> targets, CancellationToken ct) =>
        Transport(() => SubmitCoreAsync(audioPath, targets, ct), ct);

    private async Task<string> SubmitCoreAsync(string audioPath, IEnumerable<string> targets, CancellationToken ct)
    {
        await using var fs = File.OpenRead(audioPath);
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(fs);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/flac");
        form.Add(file, "file", Path.GetFileName(audioPath));
        form.Add(new StringContent(string.Join(',', targets)), "targets");
        using var r = await _http.PostAsync("v1/jobs", form, ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        var doc = await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("engine returned no job id");
    }

    public Task<JobStatus> GetStatusAsync(string id, CancellationToken ct) => Transport(async () =>
        await _http.GetFromJsonAsync<JobStatus>($"v1/jobs/{id}", ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("empty status"), ct);

    public Task<string> GetSrtAsync(string id, string lang, CancellationToken ct) =>
        Transport(() => _http.GetStringAsync($"v1/jobs/{id}/srt/{lang}", ct), ct);

    public async Task DeleteAsync(string id)
    {
        try { using var r = await _http.DeleteAsync($"v1/jobs/{id}").ConfigureAwait(false); }
        catch (Exception e) { _log.LogDebug(e, "Asubz: failed to delete engine job {Id}", id); }
    }

    /// <summary>Polls until done. Throws on failure, timeout or cancellation (the engine job is cancelled then).</summary>
    public async Task<JobStatus> WaitAsync(string id, TimeSpan timeout, Action<JobStatus>? onProgress, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var s = await GetStatusAsync(id, ct).ConfigureAwait(false);
                onProgress?.Invoke(s);
                if (s.Status == "done") return s;
                if (s.Status is "failed" or "cancelled") throw new InvalidOperationException($"engine job {s.Status}: {s.Error}");
                if (DateTime.UtcNow > until) throw new TimeoutException($"engine job {id} timed out");
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
        catch
        {
            await DeleteAsync(id).ConfigureAwait(false);   // free the GPU queue if we gave up
            throw;
        }
    }
}
