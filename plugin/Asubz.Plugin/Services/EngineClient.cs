using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>The engine could not be reached or is overloaded: not the media file's fault, so it must not count as a failure.</summary>
public sealed class EngineUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The engine refused some subtitle languages (one older than 0.6 knows only Swedish and Spanish).</summary>
public sealed class EngineTargetsRefusedException(IReadOnlyCollection<string> refused, string message) : Exception(message)
{
    public IReadOnlyCollection<string> Refused { get; } = refused;
}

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
    private readonly string _key;

    /// <summary>The languages every engine knows (0.5 and later).</summary>
    public static readonly IReadOnlySet<string> OldEngineTargets = new HashSet<string> { "sv", "es" };

    /// <summary>How long a refusal is remembered: an engine updated meanwhile is asked again after this (run 124).</summary>
    public static readonly TimeSpan RefusalMemory = TimeSpan.FromHours(6);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string[] Langs, DateTime Until)> RefusedBy =
        new(StringComparer.OrdinalIgnoreCase);

    private static string Key(string url) => url.Trim().TrimEnd('/');

    /// <summary>Languages the engine at <paramref name="url"/> refused lately: not asked of it until
    /// <see cref="RefusalMemory"/> has passed, so videos aren't sent to it again only for a language it can't make.</summary>
    public static IReadOnlyCollection<string> Refused(string? url) =>
        url is not null && RefusedBy.TryGetValue(Key(url), out var r) && r.Until > DateTime.UtcNow ? r.Langs : Array.Empty<string>();

    public static void Remember(string url, IEnumerable<string> refused, DateTime? until = null) =>
        RefusedBy[Key(url)] = (refused.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), until ?? DateTime.UtcNow + RefusalMemory);

    public static void ForgetRefusals() => RefusedBy.Clear();

    /// <summary>Limit for everything except the upload (health, status, results): a hung engine must not stall a run
    /// for the 30 minutes an upload of a long film may take.</summary>
    public TimeSpan ShortTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a job may wait in the engine's queue before the engine counts as stuck (its worker died, say).
    /// Queue time doesn't count toward the job timeout, so without this cap a stuck engine would block every run forever.</summary>
    public TimeSpan QueueLimit { get; init; } = TimeSpan.FromHours(24);

    /// <summary>A usable engine address, or a message saying what is wrong with it.</summary>
    public static string? UrlProblem(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? null : $"the Engine URL '{url}' is not a valid http(s) address (example: http://192.168.1.20:8765)";

    public EngineClient(HttpClient http, string baseUrl, string apiKey, ILogger log)
    {
        if (UrlProblem(baseUrl) is { } problem) throw new EngineUnavailableException(problem);
        _http = http;
        _http.BaseAddress = new Uri(baseUrl.Trim().TrimEnd('/') + "/");
        _key = Key(baseUrl);
        _http.Timeout = TimeSpan.FromMinutes(30);   // uploads of long films
        // a key pasted with a trailing space or newline must still work; one with other control characters can't be sent
        var key = apiKey?.Trim();
        if (!string.IsNullOrEmpty(key))
        {
            if (key.Any(char.IsControl) || !_http.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", key))
                throw new EngineUnavailableException("the Engine API key contains characters that cannot be sent (check it on the plugin page)");
        }
        _log = log;
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct) => (await CheckAsync(ct).ConfigureAwait(false)).Ok;

    /// <summary><see cref="CheckAsync"/>'s problem when the engine answered but refused the configured key.</summary>
    public const string KeyRejected = "the engine rejected the API key";

    /// <summary>Why the engine at <paramref name="url"/> can't be used, from <see cref="CheckAsync"/>'s problem. Run 209: every
    /// caller said "does not answer (start it …)" also when the engine answered and refused the key, or answered with an
    /// error, so a wrong key sent the user restarting an engine that was running.</summary>
    /// <param name="advice">Added when the engine can't be reached (starting it may help), not for a refused key.</param>
    public static string Explain(string? url, string? problem, string? advice = null) =>
        problem == KeyRejected
            ? $"the separate engine at {url} rejected the API key (check the key on the plugin page and in the engine's settings)"
            : $"the separate engine at {url} does not answer ({problem ?? "no answer"})" + (advice is null ? "" : $" ({advice})");

    /// <summary>Reachable and, when the engine requires a key, the configured key accepted (engines that don't report
    /// "key_ok" are taken as accepting it).</summary>
    public async Task<(bool Ok, string? Problem)> CheckAsync(CancellationToken ct)
    {
        using var cts = Short(ct);
        try
        {
            using var r = await _http.GetAsync("v1/health", cts.Token).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) return (false, $"engine answered {(int)r.StatusCode}");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("key_ok", out var k) && k.ValueKind == JsonValueKind.False)
                return (false, KeyRejected);
            return (true, null);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, $"no answer within {ShortTimeout.TotalSeconds:F0} s"); }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return (false, e.Message); }
    }

    /// <summary>Whether the engine lists <paramref name="feature"/> in its health answer ("styles": an English .srt may
    /// carry {\an8} and &lt;i&gt; lines, engine of run 175 on). False for an older engine or when it can't be asked.</summary>
    public async Task<bool> HasFeatureAsync(string feature, CancellationToken ct)
    {
        using var cts = Short(ct);
        try
        {
            using var r = await _http.GetAsync("v1/health", cts.Token).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            return HasFeature(doc.RootElement, feature);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    public static bool HasFeature(JsonElement health, string feature) =>
        health.ValueKind == JsonValueKind.Object && health.TryGetProperty("features", out var f) && f.ValueKind == JsonValueKind.Array
        && f.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == feature);

    private CancellationTokenSource Short(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ShortTimeout);
        return cts;
    }

    private static async Task<T> Transport<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try { return await call().ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.StatusCode is null or >= System.Net.HttpStatusCode.InternalServerError)
        { throw new EngineUnavailableException($"engine unavailable: {e.Message}", e); }
        // configuration problems are not the media file's fault either: stop the run instead of marking files failed
        catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        { throw new EngineUnavailableException("the engine rejected the API key (check it on the plugin page)", e); }
        catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound)
        { throw new EngineUnavailableException("the engine no longer knows this job (was it restarted?)", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        { throw new EngineUnavailableException("engine request timed out", e); }
    }

    /// <summary>The form's "targets": "," for none (only English wanted, the video has its translations). An empty field
    /// is taken by FastAPI as missing, and the engine's default "sv,es" then translated both for nothing (run 155,
    /// checked with FastAPI 0.168); the engine splits on commas and drops empty entries, so "," means none.</summary>
    public static string TargetsField(IEnumerable<string> targets) => string.Join(',', targets) is { Length: > 0 } t ? t : ",";

    public Task<string> SubmitAsync(string audioPath, IEnumerable<string> targets, CancellationToken ct) =>
        Transport(() => SubmitCoreAsync(audioPath, targets, ct), ct);

    private async Task<string> SubmitCoreAsync(string audioPath, IEnumerable<string> targets, CancellationToken ct)
    {
        await using var fs = File.OpenRead(audioPath);
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(fs);
        file.Headers.ContentType = new MediaTypeHeaderValue(audioPath.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) ? "application/x-subrip" : "audio/flac");
        form.Add(file, "file", Path.GetFileName(audioPath));
        form.Add(new StringContent(TargetsField(targets)), "targets");
        using var r = await _http.PostAsync("v1/jobs", form, ct).ConfigureAwait(false);
        // an engine older than 0.6 knows only Swedish and Spanish (run 117): the newer languages are left out for a
        // while (run 124: refusing the whole job stopped every run, Swedish and Spanish included)
        var asked = targets.ToList();
        if (r.StatusCode == System.Net.HttpStatusCode.BadRequest && asked.Where(t => !OldEngineTargets.Contains(t)).ToList() is { Count: > 0 } newer)
        {
            Remember(_key, newer.Concat(Refused(_key)));
            throw new EngineTargetsRefusedException(newer, $"the engine doesn't know {string.Join(", ", newer.Select(Local.Languages.Name))} "
                + $"(update it to 0.6 or later); asked again in {RefusalMemory.TotalHours:F0} h");
        }
        if (r.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new EngineUnavailableException($"the engine refused the job ({await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false)}); "
                + "update the engine, or turn off the languages it doesn't know");
        r.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("engine returned no job id");
    }

    public Task<JobStatus> GetStatusAsync(string id, CancellationToken ct) => Transport(async () =>
    {
        using var cts = Short(ct);
        return await _http.GetFromJsonAsync<JobStatus>($"v1/jobs/{id}", cts.Token).ConfigureAwait(false)
               ?? throw new InvalidOperationException("empty status");
    }, ct);

    public Task<string> GetSrtAsync(string id, string lang, CancellationToken ct) => Transport(async () =>
    {
        using var cts = Short(ct);
        using var r = await _http.GetAsync($"v1/jobs/{id}/srt/{lang}", cts.Token).ConfigureAwait(false);
        // the job is known but made no file in this language: this video's trouble, not a restarted engine, which
        // would stop the whole run (run 321)
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound
            && (await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false)).Contains("language not produced", StringComparison.Ordinal))
            throw new InvalidOperationException($"engine job failed: it made no {Local.Languages.Name(lang)} subtitles");
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }, ct);

    public async Task DeleteAsync(string id)
    {
        using var cts = Short(CancellationToken.None);
        try { using var r = await _http.DeleteAsync($"v1/jobs/{id}", cts.Token).ConfigureAwait(false); }
        catch (Exception e) { _log.LogDebug(e, "Asubz: failed to delete engine job {Id}", id); }
    }

    private static readonly System.Text.RegularExpressions.Regex EngineFault = new(
        @"cuda|out of memory|outofmemory|cudnn|cublas|nvrtc|no cuda gpus|LocalEntryNotFound|HfHubHTTPError|ConnectionError|Max retries exceeded|"
        + @"No space left|DLL load failed|cannot open shared object|libcu|MemoryError|Killed|SystemExit|KeyboardInterrupt",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>An engine error that comes from the engine machine, not from the audio it was given.</summary>
    public static bool EngineSide(string? error) => error is { Length: > 0 } && EngineFault.IsMatch(error);

    /// <summary>Polls until done. Throws on failure, timeout or cancellation (the engine job is cancelled then).</summary>
    public async Task<JobStatus> WaitAsync(string id, TimeSpan timeout, Action<JobStatus>? onProgress, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        var queuedUntil = DateTime.UtcNow + QueueLimit;
        var misses = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                JobStatus s;
                try { s = await GetStatusAsync(id, ct).ConfigureAwait(false); misses = 0; }
                catch (EngineUnavailableException e) when (++misses < 3 && e.InnerException is not HttpRequestException { StatusCode: not null })
                {
                    // one slow or dropped status poll (busy engine, network blip) is no reason to abandon the job
                    _log.LogDebug("Asubz: status poll for job {Id} failed ({Error}), retrying", id, e.Message);
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    continue;
                }
                onProgress?.Invoke(s);
                if (s.Status == "done") return s;
                // the limit is for the work itself: waiting behind other jobs on a busy engine is not this file's fault
                if (s.Status == "queued")
                {
                    if (DateTime.UtcNow > queuedUntil)   // not this file's fault: stop the run, keep the file's record clean
                        throw new EngineUnavailableException($"the engine has not started job {id} in {QueueLimit.TotalHours:F0} h; is it stuck? (restart it)");
                    until = DateTime.UtcNow + timeout;
                }
                // the engine's own trouble (GPU memory, a model it can't fetch, a full disk) or a job cancelled by someone
                // else is not this file's fault: stop the run, keep the file's record clean (run 73)
                if (s.Status == "cancelled") throw new EngineUnavailableException($"the engine cancelled job {id} (was it restarted or stopped?)");
                if (s.Status == "failed" && EngineSide(s.Error)) throw new EngineUnavailableException($"the engine failed: {s.Error}");
                if (s.Status == "failed") throw new InvalidOperationException($"engine job failed: {s.Error}");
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
