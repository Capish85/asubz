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
        // a double episode is "E01-E02"; a series name Jellyfin hasn't filled in yet is left out, not a leading space (run 239)
        MediaBrowser.Controller.Entities.TV.Episode e =>
            (string.IsNullOrWhiteSpace(e.SeriesName) ? "" : e.SeriesName + " ")
            + $"S{e.ParentIndexNumber ?? 0:00}E{e.IndexNumber ?? 0:00}"
            + (e.IndexNumberEnd is { } last && last > (e.IndexNumber ?? 0) ? $"-E{last:00}" : "")
            + (string.IsNullOrWhiteSpace(e.Name) ? "" : $" · {e.Name}"),
        _ => item.ProductionYear is { } y ? $"{item.Name} ({y})" : item.Name ?? Path.GetFileName(item.Path),
    };

    /// <summary>Discord refuses a "content" over 2000 characters.</summary>
    public const int MaxText = 1900;

    public static object Body(string evt, string label, string path, IReadOnlyCollection<string> languages, string? error)
    {
        var text = evt switch
        {
            "written" => $"Asubz: subtitles ready for {label} ({string.Join(", ", languages)})",
            "stopped" => $"Asubz stopped: {error}; the remaining videos are tried again later",
            _ => $"Asubz: could not make subtitles for {label}: {error}",
        };
        // never cut an emoji (a surrogate pair) in half: a lone half is invalid text a webhook may refuse (run 149)
        if (text.Length > MaxText) text = text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)] + "…";
        // allowed_mentions: a file named "@everyone" must not ping a Discord server (other services ignore the field)
        return new { content = text, text, @event = evt, item = label, path, languages, error, allowed_mentions = new { parse = Array.Empty<string>() } };
    }

    private readonly Dictionary<string, DateTime> _stopped = new();

    /// <summary>The same reason is told again only after this long (automatic work meets an outage with every new video).</summary>
    public static readonly TimeSpan StoppedRepeat = TimeSpan.FromHours(6);

    /// <summary>True when a "stopped" message for <paramref name="reason"/> is due at <paramref name="nowUtc"/> (and
    /// records it as sent).</summary>
    public bool StoppedDue(string reason, DateTime nowUtc)
    {
        // the same outage in other words: "cancelled job <id>", "tried to allocate 2.00 GiB" differ per video (run 203)
        reason = System.Text.RegularExpressions.Regex.Replace(reason, @"\b[0-9a-f]{32}\b|\d+(?:[.,]\d+)?", "#");
        lock (_stopped)
        {
            if (_stopped.Count > 100) _stopped.Clear();   // many different reasons: never a reason to keep growing
            if (_stopped.TryGetValue(reason, out var last) && nowUtc - last < StoppedRepeat) return false;
            _stopped[reason] = nowUtc;
            return true;
        }
    }

    /// <summary>Tells the webhook that work stopped for a reason that is no single video's fault (engine or model
    /// unavailable, disk full), at most once per reason per <see cref="StoppedRepeat"/>.</summary>
    public void SendStopped(string? url, string reason)
    {
        if (string.IsNullOrWhiteSpace(url) || EngineClient.UrlProblem(url) is not null || !StoppedDue(reason, DateTime.UtcNow)) return;
        var body = Body("stopped", "", "", Array.Empty<string>(), reason);
        _ = Task.Run(async () =>
        {
            try
            {
                using var r = await PostAsync(url, body).ConfigureAwait(false);
                // a refused message (a bad address, a body the service won't take) was silent before run 149
                if (!r.IsSuccessStatusCode) _log.LogWarning("Asubz: the webhook refused the notification ({Status})", (int)r.StatusCode);
            }
            catch (Exception e) { Unreachable(e); }
        });
    }

    /// <summary>At most this many "failed" messages an hour: a share that drops mid-run fails every video after it with
    /// the same error, one message each (Discord refuses past about 30 a minute; run 326).</summary>
    public const int FailedPerHour = 10;

    private readonly Queue<DateTime> _failed = new();

    /// <summary>Send, send the last one with a note that more are held back, or hold this one back.</summary>
    public enum Due { Send, Last, Hold }

    public Due FailedDue(DateTime nowUtc)
    {
        lock (_failed)
        {
            while (_failed.Count > 0 && nowUtc - _failed.Peek() >= TimeSpan.FromHours(1)) _failed.Dequeue();
            if (_failed.Count >= FailedPerHour) return Due.Hold;
            _failed.Enqueue(nowUtc);
            return _failed.Count == FailedPerHour ? Due.Last : Due.Send;
        }
    }

    public void Send(string? url, string evt, BaseItem item, IReadOnlyCollection<string> languages, string? error = null)
    {
        if (string.IsNullOrWhiteSpace(url) || EngineClient.UrlProblem(url) is not null) return;
        var due = evt == "failed" ? FailedDue(DateTime.UtcNow) : Due.Send;
        if (due == Due.Hold) return;
        if (due == Due.Last)
            // the error shortened first, so the note isn't what the length limit cuts off
            error = (error is { Length: > 1200 } ? error[..1200] + "…" : error)
                + " (more failures within the hour are not sent; see the settings page, Maintenance → Failed items)";
        var body = Body(evt, Label(item), item.Path, languages, error);
        _ = Task.Run(async () =>
        {
            try
            {
                using var r = await PostAsync(url, body).ConfigureAwait(false);
                // a refused message (a bad address, a body the service won't take) was silent before run 149
                if (!r.IsSuccessStatusCode) _log.LogWarning("Asubz: the webhook refused the notification ({Status})", (int)r.StatusCode);
            }
            catch (Exception e) { Unreachable(e); }
        });
    }

    private DateTime _warnedUtc = DateTime.MinValue;

    /// <summary>How often a webhook that can't be reached is said as a warning (in between: debug).</summary>
    public static readonly TimeSpan UnreachableRepeat = TimeSpan.FromHours(1);

    /// <summary>True when a warning about an unreachable webhook is due (and records it as given).</summary>
    public bool UnreachableDue(DateTime nowUtc)
    {
        lock (_stopped)
        {
            if (nowUtc - _warnedUtc < UnreachableRepeat) return false;
            _warnedUtc = nowUtc;
            return true;
        }
    }

    // a webhook that can't be reached at all (wrong address, service down, no answer in 15 s) was only said at debug
    // level: notifications went missing without a word in the log (run 263)
    private void Unreachable(Exception e)
    {
        if (UnreachableDue(DateTime.UtcNow))
            _log.LogWarning("Asubz: could not reach the webhook ({Error}); notifications are not arriving (said again in an hour at the most)",
                e is TaskCanceledException ? "no answer within 15 s" : e.Message);
        else _log.LogDebug(e, "Asubz: the notification to the webhook failed");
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
