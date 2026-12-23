using System.Net.Http.Json;
using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>Tells a webhook when a video's subtitles are written or it failed (subgen's WEBHOOK_URL_COMPLETED). The body
/// is JSON with a human-readable "content" and "text" (so Discord and Slack webhooks show it as it is) and the details
/// as fields. Never holds up or breaks the work: sent in the background, failures only logged.</summary>
public sealed class Notifier
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger _log;

    public Notifier(IHttpClientFactory http, ILogger log) { _http = http; _log = log; }

    /// <summary>"Show S01E02 · Name" for an episode, "Film (2024)" for a film.</summary>
    public static string Label(BaseItem item) => item switch
    {
        MediaBrowser.Controller.Entities.TV.Episode e =>
            $"{e.SeriesName} S{e.ParentIndexNumber ?? 0:00}E{e.IndexNumber ?? 0:00} · {e.Name}",
        _ => item.ProductionYear is { } y ? $"{item.Name} ({y})" : item.Name ?? Path.GetFileName(item.Path),
    };

    public static object Body(string evt, string label, string path, IReadOnlyCollection<string> languages, string? error)
    {
        var text = evt == "written"
            ? $"Asubz: subtitles ready for {label} ({string.Join(", ", languages)})"
            : $"Asubz: could not make subtitles for {label}: {error}";
        return new { content = text, text, @event = evt, item = label, path, languages, error };
    }

    public void Send(string? url, string evt, BaseItem item, IReadOnlyCollection<string> languages, string? error = null)
    {
        if (string.IsNullOrWhiteSpace(url) || EngineClient.UrlProblem(url) is not null) return;
        var body = Body(evt, Label(item), item.Path, languages, error);
        _ = Task.Run(async () =>
        {
            try { using var _ = await PostAsync(url, body).ConfigureAwait(false); }
            catch (Exception e) { _log.LogDebug(e, "Asubz: the notification to the webhook failed"); }
        });
    }

    /// <summary>Sends one message now and says how it went (for the settings page's test button).</summary>
    public async Task<string?> TestAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "no webhook address set";
        if (EngineClient.UrlProblem(url) is { } bad) return bad.Replace("Engine URL", "webhook address", StringComparison.Ordinal);
        try
        {
            using var r = await PostAsync(url, new { content = "Asubz: test message", text = "Asubz: test message", @event = "test" }).ConfigureAwait(false);
            return r.IsSuccessStatusCode ? null : $"the webhook answered {(int)r.StatusCode}";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return e.Message; }
    }

    private async Task<HttpResponseMessage> PostAsync(string url, object body)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var c = _http.CreateClient("AsubzNotify");
        return await c.PostAsJsonAsync(url.Trim(), body, cts.Token).ConfigureAwait(false);
    }
}
