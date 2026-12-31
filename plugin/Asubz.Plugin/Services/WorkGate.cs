using Asubz.Plugin.Configuration;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;
using MediaType = Jellyfin.Data.Enums.MediaType;

namespace Asubz.Plugin.Services;

/// <summary>Keeps background subtitle work out of the way: it waits, before each item, while someone is watching a video
/// and outside the allowed hours. "Generate now" on the settings page doesn't wait.</summary>
public sealed class WorkGate
{
    private readonly ISessionManager _sessions;
    private readonly ILogger<WorkGate> _log;

    public WorkGate(ISessionManager sessions, ILogger<WorkGate> log) { _sessions = sessions; _log = log; }

    /// <summary>How often a waiting run looks again.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Local time (the hours on the settings page are the server's clock).</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    /// <summary>Hours [start, end) of the server's local day; start == end means all day; start > end spans midnight
    /// (22 to 6 = 22:00-05:59).</summary>
    public static bool InWindow(int start, int end, int hour)
    {
        start = Math.Clamp(start, 0, 23); end = Math.Clamp(end, 0, 23);
        if (start == end) return true;
        return start < end ? hour >= start && hour < end : hour >= start || hour < end;
    }

    /// <summary>A video is playing (not paused) in some session. A paused player is ignored: Jellyfin keeps an idle
    /// paused session for a long time, and it would otherwise hold up the work for hours.</summary>
    public bool SomeoneWatching() =>
        _sessions.Sessions.Any(s => IsWatching(s.NowPlayingItem?.MediaType, s.PlayState?.IsPaused == true, s.LastPlaybackCheckIn, DateTime.UtcNow));

    /// <summary>A player that has said nothing for this long is taken as gone (an app closed or a TV switched off without
    /// reporting a stop): playing clients report their position every few seconds, and a vanished one must not hold up
    /// the work until Jellyfin forgets the session.</summary>
    public static readonly TimeSpan SilentPlayer = TimeSpan.FromMinutes(10);

    public static bool IsWatching(MediaType? type, bool paused, DateTime lastCheckInUtc, DateTime nowUtc) =>
        type == MediaType.Video && !paused && nowUtc - lastCheckInUtc < SilentPlayer;

    /// <summary>For work in progress: true when it should step aside now (pause while playing is on and someone watches).</summary>
    public bool ShouldYield() => Plugin.Instance?.Configuration is { PauseWhilePlaying: true } && SomeoneWatching();

    /// <summary>Why work has to wait now, or null when it may go ahead.</summary>
    public string? WaitReason(PluginConfiguration cfg)
    {
        if (cfg.Paused) return "paused from the settings page";
        if (cfg.UseTimeWindow && !InWindow(cfg.WindowStartHour, cfg.WindowEndHour, Now().Hour))
            return $"outside the allowed hours ({cfg.WindowStartHour:00}:00-{cfg.WindowEndHour:00}:00)";
        if (cfg.PauseWhilePlaying && SomeoneWatching()) return "someone is watching";
        return null;
    }

    /// <summary>Returns when work may start: true, or false when <paramref name="giveUp"/> turned true while waiting (a run
    /// whose hours are used up must not wait a whole day for the allowed hours to open again, run 258). The settings are
    /// read again each time, so a change applies at once.</summary>
    public async Task<bool> WaitAsync(CancellationToken ct, Func<bool>? giveUp = null)
    {
        string? logged = null;
        while (Plugin.Instance?.Configuration is { } cfg && WaitReason(cfg) is { } why)
        {
            if (giveUp?.Invoke() == true) return false;
            if (why != logged) _log.LogInformation("Asubz: waiting, {Reason}", why);
            logged = why;
            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
        if (logged is not null) _log.LogInformation("Asubz: continuing");
        return true;
    }
}
