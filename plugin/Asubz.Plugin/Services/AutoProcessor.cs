using Asubz.Plugin.Configuration;
using MediaBrowser.Controller.Entities;
using System.Threading.Channels;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>Picks up newly added movies/episodes and generates their subtitles in the background, one at a time.
/// Waits until the file has stopped growing (downloads/copies in progress).</summary>
public sealed class AutoProcessor : IHostedService, IDisposable
{
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    /// <summary>A library being added or rescanned adds hundreds of items at once; transcribing all of them right away
    /// would load the server's CPU for days. More than this many new items within <see cref="BurstWindow"/> are left
    /// to the scheduled task (nightly at 02:00 by default).</summary>
    public const int BurstLimit = 20;
    public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(30);

    private readonly ILibraryManager _library;
    private readonly SubtitleGenerator _generator;
    private readonly ItemRefresher _refresher;
    private readonly WorkGate _gate;
    private readonly ILogger<AutoProcessor> _log;
    private readonly Queue<DateTime> _recent = new();
    private readonly object _burstLock = new();
    private bool _burstLogged;
    private readonly Channel<(Guid Id, DateTime AddedUtc)> _queue = Channel.CreateUnbounded<(Guid, DateTime)>();
    private CancellationTokenSource? _cts;
    private Task? _loop;

    private readonly MediaBrowser.Controller.Session.ISessionManager? _sessions;

    public AutoProcessor(ILibraryManager library, SubtitleGenerator generator, ItemRefresher refresher, WorkGate gate, ILogger<AutoProcessor> log,
        MediaBrowser.Controller.Session.ISessionManager? sessions = null)
    {
        _library = library; _generator = generator; _refresher = refresher; _gate = gate; _log = log; _sessions = sessions;
    }

    private readonly HashSet<Guid> _queued = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _notReady = new();   // tries per version
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _engineDown = new();   // tries per queued item

    /// <summary>Items waiting in the queue (each only once).</summary>
    public int QueuedCount { get { lock (_burstLock) return _queued.Count; } }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemAdded;
        _library.ItemUpdated += OnItemUpdated;
        if (_sessions is not null) _sessions.PlaybackStart += OnPlaybackStart;
        _cts = new CancellationTokenSource();
        _ = Task.Run(_generator.CleanTempFiles);   // at server start: leftovers of a job that was cut off
        _loop = Task.Run(() => RunAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemAdded;
        _library.ItemUpdated -= OnItemUpdated;
        if (_sessions is not null) _sessions.PlaybackStart -= OnPlaybackStart;
        _queue.Writer.TryComplete();
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { } }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (Plugin.Instance?.Configuration.AutoProcessNewItems != true) return;
        if (!SubtitleGenerator.IsCandidate(e.Item)) return;
        if (!Libraries.Included(e.Item, _library, Plugin.Instance?.Configuration.ExcludedLibraries)) return;
        TryQueue(e.Item.Id, DateTime.UtcNow);
    }

    /// <summary>A video upgraded in place (same file name: Radarr/Sonarr) is an update, not an add: requeue it when one of
    /// our subtitles now belongs to the previous version. Our own refresh after writing also lands here; it finds nothing
    /// stale and is ignored.</summary>
    private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg?.AutoProcessNewItems != true || e.Item is null || !SubtitleGenerator.IsCandidate(e.Item)) return;
        if (!Libraries.Included(e.Item, _library, cfg.ExcludedLibraries)) return;
        try
        {
            if (_generator.HasStale(e.Item, cfg)) TryQueue(e.Item.Id, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogDebug(ex, "Asubz: could not check {Path}", e.Item.Path);
        }
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            var cfg = Plugin.Instance?.Configuration;
            if (!WantsNextEpisode(cfg) || e.Item is not MediaBrowser.Controller.Entities.TV.Episode ep) return;
            if (NextEpisode(ep) is not { } next || !SubtitleGenerator.IsCandidate(next)) return;
            if (!Libraries.Included(next, _library, cfg.ExcludedLibraries) || _generator.Failures.ShouldSkip(next.Path, cfg.UseRemoteEngine, cfg.TranscribeOtherLanguages)) return;
            if (_generator.Missing(next, cfg).Count == 0) return;
            if (Requeue(next.Id, DateTime.UtcNow - Settle))   // no settle wait: the file is already there
                _log.LogInformation("Asubz: {Path}: queued, the episode before it started playing", next.Path);
        }
        catch (Exception x) when (x is not OperationCanceledException)
        {
            _log.LogDebug(x, "Asubz: could not queue the next episode");
        }
    }

    // null in tests that build the queue without one; a helper, so the field isn't taken as maybe null after it
    private static void ReadAgain(ItemRefresher? refresher, BaseItem item) => refresher?.ReadAgain(item);

    /// <summary>After its waits (settling, a download still growing, the allowed hours, someone watching: hours, all told), a
    /// new video is still made only if new videos are still on and its library is still in (run 259: turning either off
    /// didn't stop the videos already waiting). "Make again" is the user's own request and goes ahead.</summary>
    public static bool StillWanted(PluginConfiguration cfg, bool remake, bool libraryIncluded) =>
        remake || (cfg.AutoProcessNewItems && libraryIncluded);

    /// <summary>Only with automatic work on: someone who switched that off asked for no work behind their back.</summary>
    public static bool WantsNextEpisode([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] PluginConfiguration? cfg) => cfg is { AutoProcessNewItems: true, QueueNextEpisode: true };

    /// <summary>The episode after <paramref name="ep"/> in its series (season, then episode number; specials left out).</summary>
    public BaseItem? NextEpisode(MediaBrowser.Controller.Entities.TV.Episode ep)
    {
        var all = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { Jellyfin.Data.Enums.BaseItemKind.Episode },
                AncestorIds = new[] { ep.SeriesId },
                IsVirtualItem = false,
                Recursive = true,
            })
            .OfType<MediaBrowser.Controller.Entities.TV.Episode>()
            .Select(x => (x.Id, Season: x.ParentIndexNumber, Number: x.IndexNumber, End: x.IndexNumberEnd, Item: (BaseItem)x)).ToList();
        var id = Next(all.Select(x => (x.Id, x.Season, x.Number, x.End)).ToList(), ep.Id);
        return id is { } g ? all.First(x => x.Id == g).Item : null;
    }

    /// <summary>The id that follows <paramref name="current"/> in season/episode order, or null (last, or a special).</summary>
    public static Guid? Next(IReadOnlyList<(Guid Id, int? Season, int? Number)> episodes, Guid current) =>
        Next(episodes.Select(x => (x.Id, x.Season, x.Number, (int?)null)).ToList(), current);

    /// <summary>The first episode after <paramref name="current"/>'s last episode number (<c>End</c>, for a file holding
    /// several): another copy of the same episode (1080p and 4K files) or one inside a double-episode file is not "next".</summary>
    public static Guid? Next(IReadOnlyList<(Guid Id, int? Season, int? Number, int? End)> episodes, Guid current)
    {
        var order = episodes.Where(x => x.Season is > 0 && x.Number is not null)
            .OrderBy(x => x.Season).ThenBy(x => x.Number).ToList();
        var i = order.FindIndex(x => x.Id == current);
        if (i < 0) return null;
        var (season, last) = (order[i].Season!.Value, Math.Max(order[i].Number!.Value, order[i].End ?? 0));
        return order.Skip(i + 1).Where(x => x.Season > season || x.Number > last).Select(x => (Guid?)x.Id).FirstOrDefault();
    }

    /// <summary>Queues an item once (a scan fires several events per item), subject to the burst limit.</summary>
    public bool TryQueue(Guid id, DateTime nowUtc)
    {
        lock (_burstLock)
        {
            if (_queued.Contains(id)) return false;
            if (!AcceptBurst(nowUtc))
            {
                if (!_burstLogged) _log.LogInformation("Asubz: many items are being added at once; they are left for the task 'Generate subtitles (Asubz)' (nightly at 02:00 unless its schedule was changed)");
                _burstLogged = true;
                return false;
            }
            _queued.Add(id);
        }
        _queue.Writer.TryWrite((id, nowUtc));
        return true;
    }

    /// <summary>False once more than <see cref="BurstLimit"/> items arrived within <see cref="BurstWindow"/>.</summary>
    public bool AcceptBurst(DateTime nowUtc)
    {
        lock (_burstLock)
        {
            while (_recent.Count > 0 && nowUtc - _recent.Peek() > BurstWindow) _recent.Dequeue();
            if (_recent.Count == 0) _burstLogged = false;
            _recent.Enqueue(nowUtc);
            return _recent.Count <= BurstLimit;
        }
    }

    /// <summary>File considered settled when unchanged for <see cref="Settle"/>.</summary>
    public static bool IsSettled(FileInfo f, DateTime nowUtc) => f.Exists && nowUtc - f.LastWriteTimeUtc >= Settle;

    /// <summary>Settled and no longer growing: a copy that keeps the source's timestamps (cp -p, some NAS tools) looks
    /// old from its first byte, so the size must also hold still between two looks.</summary>
    public static bool IsStable(long sizeBefore, FileInfo now, DateTime nowUtc) => IsSettled(now, nowUtc) && now.Length == sizeBefore;

    /// <summary>Puts an item back at the end of the queue, to be looked at no sooner than <paramref name="notBeforeUtc"/>
    /// (the settle wait is counted from its "added" time). False when it is queued already (a library event got there first).</summary>
    public bool Requeue(Guid id, DateTime notBeforeUtc)
    {
        lock (_burstLock)
        {
            if (!_queued.Add(id)) return false;
        }
        _queue.Writer.TryWrite((id, notBeforeUtc - Settle));
        return true;
    }

    public static readonly TimeSpan SizeCheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>The wait between two looks at a new file's size (tests shorten it).</summary>
    public TimeSpan SizeCheck { get; init; } = SizeCheckInterval;

    /// <summary>Looks at a new file's size before it counts as still being written (120 × 30 s: an hour).</summary>
    public int SizeChecks { get; init; } = 120;

    /// <summary>How long a file may go on growing before its subtitles are made anyway.</summary>
    public TimeSpan GrowingFor { get; init; } = TimeSpan.FromDays(1);

    /// <summary>Looks at a file already found growing, each time it comes round again: the queue does one video at a time,
    /// and an hour per round held every other new video up behind one slow download (run 226).</summary>
    public const int GrowingChecks = 2;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> _growing = new();   // first found growing

    /// <summary>A video Jellyfin hasn't read yet (no streams listed) is tried again this often, up to this many times.</summary>
    public static TimeSpan NotReadyDelay { get; set; } = TimeSpan.FromMinutes(2);
    public const int NotReadyAttempts = 10;

    /// <summary>While the engine is down (a separate engine not running, models not downloadable) a new item is tried
    /// again this often, up to this many times. It used to be "left for the scheduled task", but that task has no schedule
    /// unless the user adds one, so the item was never done (run 62: "Killing Castro", engine switched on but not running).</summary>
    public static TimeSpan EngineRetryDelay { get; set; } = TimeSpan.FromMinutes(10);
    public const int EngineAttempts = 36;   // 6 hours

    public void EngineDown(Guid id, string path, string why)
    {
        var tries = _engineDown.AddOrUpdate(id, 1, (_, n) => n + 1);
        if (tries < EngineAttempts)
        {
            Requeue(id, DateTime.UtcNow + EngineRetryDelay);
            if (tries == 1) _log.LogWarning("Asubz: {Path}: {Why}; trying again every {Min:F0} minutes for {Hours:F0} hours", path, why,
                EngineRetryDelay.TotalMinutes, EngineRetryDelay.TotalHours * EngineAttempts);
            else _log.LogDebug("Asubz: {Path}: {Why} (try {N})", path, why, tries);
        }
        else
        {
            _engineDown.TryRemove(id, out _);
            _log.LogWarning("Asubz: {Path}: {Why}, still after {Hours:F0} hours; run \"Generate subtitles (Asubz)\" once it works", path, why,
                EngineRetryDelay.TotalHours * EngineAttempts);
        }
    }

    private void KeepAsked(bool keep, Guid id) { if (keep) lock (_burstLock) _asked.Add(id); }

    /// <summary>Whether the queue holds the video as asked for by the user (for tests).</summary>
    public bool IsAsked(Guid id) { lock (_burstLock) return _asked.Contains(id); }

    private async Task RunAsync(CancellationToken ct)
    {
        await foreach (var (id, added) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var wait = added + Settle - DateTime.UtcNow;
                try { if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false); }
                finally { lock (_burstLock) _queued.Remove(id); }   // from now on, later events may queue it again
                var newItem = _library.GetItemById(id);
                if (newItem is null) continue;
                var engineDown = false;
                foreach (var item in ItemRefresher.WithVersions(newItem, _library).ToList())
                {
                    if (engineDown) break;
                    if (!SubtitleGenerator.IsCandidate(item)) continue;
                    var first = new FileInfo(item.Path);
                    var size = first.Exists ? first.Length : -1;
                    var stable = false;
                    var looks = _growing.ContainsKey(item.Id) ? GrowingChecks : SizeChecks;
                    for (var i = 0; i < looks && !stable; i++)   // up to an hour the first time
                    {
                        await Task.Delay(SizeCheck, ct).ConfigureAwait(false);
                        var f = new FileInfo(item.Path);
                        stable = IsStable(size, f, DateTime.UtcNow);
                        size = f.Exists ? f.Length : -1;
                    }
                    if (!SubtitleGenerator.IsCandidate(item)) { _growing.TryRemove(item.Id, out _); continue; }   // gone meanwhile
                    // still being written after an hour (a slow download straight into the library): back to the end of
                    // the queue rather than subtitles for the part there so far, which stayed short for good (run 225).
                    // After a day of that, made as it is
                    if (!stable)
                    {
                        var now = DateTime.UtcNow;
                        var since = _growing.GetOrAdd(item.Id, now);
                        if (now - since < GrowingFor)
                        {
                            if (since == now)
                                _log.LogInformation("Asubz: {Path}: still being written after an hour; looked at again after the other new videos", item.Path);
                            // not before the next size look: a queue with nothing else in it would go round without a pause
                            Requeue(newItem.Id, now + SizeCheck);
                            break;
                        }
                        _log.LogInformation("Asubz: {Path}: still growing after {Hours:F0} h; subtitles made for it as it is", item.Path, GrowingFor.TotalHours);
                    }
                    _growing.TryRemove(item.Id, out _);

                    await _gate.WaitAsync(ct).ConfigureAwait(false);   // nobody watching, inside the allowed hours
                    var cfg = Plugin.Instance!.Configuration;
                    bool remake, asked;
                    lock (_burstLock) { remake = _remake.Contains(item.Id); asked = _asked.Contains(item.Id); }   // "Make again" (run 202), "Generate all"
                    if (!StillWanted(cfg, remake || asked, Libraries.Included(item, _library, cfg.ExcludedLibraries)))
                    {
                        _log.LogInformation("Asubz: {Path}: left out, the settings changed while it waited (new videos off, or its library left out)", item.Path);
                        break;
                    }
                    if (!remake && _generator.Missing(item, cfg).Count == 0)
                    {
                        // said out loud: a new video passed over in silence looks like a stuck queue (run 66: Ray Gunn and
                        // A Deadly Affair came with English, Swedish and Spanish built in)
                        var left = cfg.UseRemoteEngine ? SubtitleGenerator.WantedLanguages(cfg).Intersect(EngineClient.Refused(cfg.EngineUrl)).ToList() : new();
                        if (left.Count > 0)   // run 130: not "all chosen languages" when the engine refused some
                            _log.LogInformation("Asubz: {Path}: new, has subtitles in every language the engine makes now (it doesn't make {Langs}; update it to 0.6)",
                                item.Path, string.Join(", ", left.Select(Local.Languages.Name)));
                        else
                            _log.LogInformation("Asubz: {Path}: new, already has Asubz subtitles in all chosen languages", item.Path);
                        lock (_burstLock) _asked.Remove(item.Id);
                        continue;
                    }
                    EngineClient? engine;
                    try { engine = _generator.CreateEngine(cfg); }
                    catch (EngineUnavailableException e)   // a key that can't be sent: wait for it to be fixed, as for an engine that is down (run 160)
                    {
                        EngineDown(newItem.Id, item.Path, e.Message);
                        break;
                    }
                    if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
                    {
                        EngineDown(newItem.Id, item.Path, EngineClient.Explain(cfg.EngineUrl, down.Problem));
                        break;
                    }
                    lock (_burstLock) _asked.Remove(item.Id);
                    // asked for (Make again, Generate missing): a retry queued below keeps that, or with new videos off it
                    // was "left out", and after Make again that left the video with its files removed and none made (run 312)
                    var keep = remake || asked;
                    if (remake)
                    {
                        // its old files go only now, with the engine known to answer: an engine down meanwhile must not
                        // leave it with none until it is back (run 204); the mark stays for the retry until then
                        lock (_burstLock) _remake.Remove(item.Id);
                        RemoveOwnSubtitles(new[] { item }, cfg);
                    }
                    while (true)
                    {
                        try
                        {
                            if (await _generator.ProcessAsync(item, engine, null, ct, _gate.ShouldYield).ConfigureAwait(false))
                                _refresher.Refresh(item);
                            _notReady.TryRemove(item.Id, out _);
                            _engineDown.TryRemove(newItem.Id, out _);
                            break;
                        }
                        catch (YieldException)
                        {
                            _log.LogInformation("Asubz: {Path}: stopped, someone started watching; it is redone when nobody is", item.Path);
                            await _gate.WaitAsync(ct).ConfigureAwait(false);
                        }
                        catch (ItemNotReadyException e)
                        {
                            // back to the end of the queue: the new items behind it go first instead of waiting on it
                            var tries = _notReady.AddOrUpdate(item.Id, 1, (_, n) => n + 1);
                            // Jellyfin usually reads a new file's streams within minutes; still none at the second look:
                            // it is asked to read the file again (run 264)
                            if (e.Unread && tries == 2) ReadAgain(_refresher, item);
                            if (tries < NotReadyAttempts)
                            {
                                KeepAsked(keep, item.Id);
                                Requeue(newItem.Id, DateTime.UtcNow + NotReadyDelay);   // false: a library event queued it already
                                _log.LogInformation("Asubz: {Path}: {Reason}; trying again in {Min:F0} minutes", item.Path, e.Message, NotReadyDelay.TotalMinutes);
                            }
                            else
                            {
                                _notReady.TryRemove(item.Id, out _);
                                _log.LogWarning("Asubz: {Path}: {Reason}; run \"Generate subtitles (Asubz)\" to try again", item.Path, e.Message);
                            }
                            break;
                        }
                        catch (EngineUnavailableException e)
                        {
                            KeepAsked(keep, item.Id);
                            EngineDown(newItem.Id, item.Path, e.Message);   // no point trying the other versions now
                            _generator.Notify.SendStopped(Plugin.Instance?.Configuration.NotifyUrl, e.Message);
                            engineDown = true;
                            break;
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            // one version failing (a damaged 4K file, say) must not leave the film's other versions without subtitles
                            _log.LogError(e, "Asubz: auto-processing failed for {Path}", item.Path);
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { _log.LogError(e, "Asubz: auto-processing failed for item {Id}", id); }
        }
    }

    /// <summary>"Generate now" from the settings page: one item (every version of it) right away, without the settle
    /// time, the playback/hours gate or the failure limit. Runs in the background behind any item in progress (one at a
    /// time). Returns why it can't, or null when it has started.</summary>
    public string? GenerateNow(Guid id) => Check(id, out var items, out var cfg) ?? Start(items, cfg);

    /// <summary>As <see cref="GenerateNow"/>, but first asks a separate engine whether it answers: the button used to say
    /// "Started" and the item was then dropped in the background with only a log line (run 68).</summary>
    public async Task<string?> GenerateNowAsync(Guid id, CancellationToken ct)
    {
        if (Check(id, out var items, out var cfg) is { } why) return why;
        EngineClient? engine;
        try { engine = _generator.CreateEngine(cfg); }
        catch (EngineUnavailableException e) { return e.Message; }   // run 160: was a bare 500 on the settings page
        if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
            return EngineClient.Explain(cfg.EngineUrl, down.Problem, "start it, or untick \"Use a separate Asubz engine\" to use the built-in one");
        return Start(items, cfg);
    }

    private string? Check(Guid id, out List<BaseItem> items, out PluginConfiguration cfg)
    {
        items = new List<BaseItem>(); cfg = null!;
        if (Plugin.Instance?.Configuration is not { } c) return "Asubz is not initialised";
        cfg = c;
        var root = _library.GetItemById(id);
        if (root is null) return "item not found";
        items = ItemRefresher.WithVersions(root, _library).DistinctBy(i => i.Id).Where(SubtitleGenerator.IsCandidate).ToList();
        if (items.Count == 0) return "not a video file Asubz can process (only movies and episodes; no disc folders, .strm or multi-part films)";
        if (items.All(i => _generator.Missing(i, c).Count == 0)) return "it already has Asubz subtitles in all chosen languages";
        return null;
    }

    /// <summary>What <see cref="RemakeNowAsync"/> did: why nothing could be done, or how many of Asubz's files were removed,
    /// how many were kept because someone edited them, and how many videos are being made again.</summary>
    public sealed record RemakeResult(string? Problem, int Removed = 0, int Kept = 0, int Videos = 0, int Queued = 0);

    /// <summary>"Make again" for a movie, an episode, a season or a whole show: removes Asubz's own unchanged subtitles of
    /// each video (never a file someone edited, nor anyone else's), lets subtitles the user deleted be made again, and
    /// makes the missing ones right away, as "Generate now" does. The engine is checked first, so nothing is removed
    /// while it can't make them again.</summary>
    public async Task<RemakeResult> RemakeNowAsync(Guid id, CancellationToken ct)
    {
        if (Plugin.Instance?.Configuration is not { } cfg) return new("Asubz is not initialised");
        var root = _library.GetItemById(id);
        if (root is null) return new("item not found");
        // a library folder or a collection would remake a whole library in one click (run 193)
        if (root is not (Video or MediaBrowser.Controller.Entities.TV.Series or MediaBrowser.Controller.Entities.TV.Season))
            return new("only a movie, an episode, a season or a show can be made again");
        var items = VideosOf(root);
        if (items.Count == 0) return new("no video file Asubz can process here (only movies and episodes; no disc folders, .strm or multi-part films)");
        EngineClient? engine;
        try { engine = _generator.CreateEngine(cfg); }
        catch (EngineUnavailableException e) { return new(e.Message); }
        if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
            return new(EngineClient.Explain(cfg.EngineUrl, down.Problem, "start it, or untick \"Use a separate Asubz engine\"") + ", so nothing was removed");
        // what each video would get: its files are only removed when it is about to be made again, so the queued part
        // of a show, lost by a restart, keeps its old subtitles instead of none (run 202)
        var plans = items.Select(i => (Item: i, Plan: Plan(i, cfg))).ToList();
        var todo = plans.Where(x => x.Plan.Current > 0 || x.Plan.Deleted > 0 || _generator.Missing(x.Item, cfg).Count > 0).Select(x => x.Item).ToList();
        int replaced = plans.Sum(x => x.Plan.Current), kept = plans.Sum(x => x.Plan.Edited);
        _log.LogInformation("Asubz: make again: {Replaced} subtitle(s) to replace, {Kept} edited one(s) kept, {Videos} video(s)", replaced, kept, todo.Count);
        if (todo.Count == 0)
            return new(kept > 0 ? "every subtitle here was edited by someone or isn't Asubz's, so none was made again"
                                : "nothing to make: the subtitles here aren't Asubz's (they were there before, or someone else made them)", 0, kept);
        // the first right away, as "Generate now"; the rest of a show through the queue, which waits until nobody is
        // watching and the allowed hours (run 199: a whole show kept the CPU busy for hours while people watched)
        RemoveOwnSubtitles(todo.Take(1), cfg);
        Start(todo.Take(1).ToList(), cfg);
        foreach (var later in todo.Skip(1))
        {
            _generator.Failures.Clear(later.Path);
            lock (_burstLock) _remake.Add(later.Id);
            Requeue(later.Id, DateTime.UtcNow);
        }
        return new(null, replaced, kept, todo.Count, todo.Count - 1);
    }

    /// <summary>The video files of a movie, an episode, a season or a show (every version), in watching order.</summary>
    private List<BaseItem> VideosOf(BaseItem root)
    {
        var videos = root is Video ? new List<BaseItem> { root }
            : _library.GetItemList(new InternalItemsQuery
            {
                AncestorIds = new[] { root.Id },
                IncludeItemTypes = new[] { Jellyfin.Data.Enums.BaseItemKind.Episode, Jellyfin.Data.Enums.BaseItemKind.Movie },
                IsVirtualItem = false,
                Recursive = true,
            }).ToList();
        return ShowOrder(videos.SelectMany(v => ItemRefresher.WithVersions(v, _library)).DistinctBy(i => i.Id).Where(SubtitleGenerator.IsCandidate)).ToList();
    }

    /// <summary>"Generate" for a whole season or show from the settings page: the episodes missing subtitles, the first right
    /// away as "Generate now", the others through the queue (nobody watching, the allowed hours, not while paused), even
    /// with new videos off or the library left out, as asked for by hand. Nothing is removed.</summary>
    public async Task<RemakeResult> GenerateAllAsync(Guid id, CancellationToken ct)
    {
        if (Plugin.Instance?.Configuration is not { } cfg) return new("Asubz is not initialised");
        var root = _library.GetItemById(id);
        if (root is null) return new("item not found");
        if (root is not (MediaBrowser.Controller.Entities.TV.Series or MediaBrowser.Controller.Entities.TV.Season))
            return new("only a season or a show (for one video, use Generate now)");
        var items = VideosOf(root);
        if (items.Count == 0) return new("no video file Asubz can process here (only movies and episodes; no disc folders, .strm or multi-part films)");
        var todo = items.Where(i => _generator.Missing(i, cfg).Count > 0).ToList();
        if (todo.Count == 0) return new("every episode here already has Asubz subtitles in all chosen languages");
        EngineClient? engine;
        try { engine = _generator.CreateEngine(cfg); }
        catch (EngineUnavailableException e) { return new(e.Message); }
        if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
            return new(EngineClient.Explain(cfg.EngineUrl, down.Problem, "start it, or untick \"Use a separate Asubz engine\""));
        _log.LogInformation("Asubz: generate all: {Videos} video(s) of {Name} without subtitles in every chosen language", todo.Count, root.Name);
        Start(todo.Take(1).ToList(), cfg);
        foreach (var later in todo.Skip(1))
        {
            _generator.Failures.Clear(later.Path);
            lock (_burstLock) _asked.Add(later.Id);
            Requeue(later.Id, DateTime.UtcNow);
        }
        return new(null, 0, 0, todo.Count, todo.Count - 1);
    }

    /// <summary>A show's videos in watching order: S01E01 first (it is made right away), specials (season 0) last; they
    /// came first, so "Make again" on a show began with a special (run 240).</summary>
    public static IEnumerable<BaseItem> ShowOrder(IEnumerable<BaseItem> items) =>
        items.OrderBy(i => i.ParentIndexNumber is null or 0 && i is MediaBrowser.Controller.Entities.TV.Episode)
            .ThenBy(i => i.ParentIndexNumber ?? 0).ThenBy(i => i.IndexNumber ?? 0).ThenBy(i => i.Path, StringComparer.Ordinal);

    /// <summary>Queued by "Make again": their own files are removed when the queue reaches them.</summary>
    private readonly HashSet<Guid> _remake = new();

    /// <summary>Queued by "Generate" for a season or show: made even with new videos off or the library left out.</summary>
    private readonly HashSet<Guid> _asked = new();

    /// <summary>The video's subtitles of ours in the languages it makes now: unchanged, edited, deleted by the user.</summary>
    private (int Current, int Edited, int Deleted) Plan(BaseItem item, PluginConfiguration cfg)
    {
        int cur = 0, ed = 0, del = 0;
        var store = _generator.Generated;
        var makeable = SubtitleGenerator.MakeableLanguages(cfg);
        foreach (var (sub, _) in store.Snapshot().Where(kv => PathCompare.Comparer.Equals(kv.Value.Media, item.Path)
                                                              && makeable.Contains(SubtitleNaming.Normalize(kv.Value.Lang) ?? kv.Value.Lang)))
            switch (store.Check(sub, verify: true))
            {
                case GeneratedStore.State.Current: cur++; break;
                case GeneratedStore.State.Edited: ed++; break;
                case GeneratedStore.State.Deleted: del++; break;
            }
        return (cur, ed, del);
    }

    /// <summary>Removes the videos' subtitles that Asubz made and nobody changed, in the languages it makes now, and lets
    /// deleted ones be made again. Returns how many were removed and how many were kept because they were edited.</summary>
    public (int Removed, int Kept) RemoveOwnSubtitles(IEnumerable<BaseItem> items, PluginConfiguration cfg)
    {
        int removed = 0, kept = 0;
        var store = _generator.Generated;
        // only languages it makes now: a file of a language unticked since (or one the GPU engine refuses) would be
        // deleted and never made again
        var makeable = SubtitleGenerator.MakeableLanguages(cfg);
        foreach (var item in items)
        {
            var changed = false;
            foreach (var (sub, e) in store.Snapshot().Where(kv => PathCompare.Comparer.Equals(kv.Value.Media, item.Path)
                                                                  && makeable.Contains(SubtitleNaming.Normalize(kv.Value.Lang) ?? kv.Value.Lang)))
            {
                if (store.RemoveForRemake(sub)) { removed++; changed = true; }
                else if (store.Check(sub) == GeneratedStore.State.Edited) kept++;
            }
            store.ForgetDeleted(item.Path);
            if (changed) _refresher?.Refresh(item);   // the listing drops the removed files now
        }
        return (removed, kept);
    }

    private string? Start(List<BaseItem> items, PluginConfiguration cfg)
    {
        foreach (var i in items) _generator.Failures.Clear(i.Path);   // asked for explicitly: try again even after 3 failures
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            foreach (var item in items)
            {
                try
                {
                    var engine = _generator.CreateEngine(cfg);
                    if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
                    { _log.LogWarning("Asubz: {Path} not generated: {Why}", item.Path, EngineClient.Explain(cfg.EngineUrl, down.Problem)); return; }
                    _log.LogInformation("Asubz: generating now: {Path}", item.Path);
                    if (await _generator.ProcessAsync(item, engine, null, ct).ConfigureAwait(false)) _refresher.Refresh(item);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception e) { _log.LogError(e, "Asubz: generating now failed for {Path}", item.Path); }
            }
        }, ct);
        return null;
    }

    public void Dispose() => _cts?.Dispose();
}
