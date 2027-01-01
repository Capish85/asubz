using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Asubz.Plugin.Tasks;

/// <summary>Scans the library for movies/episodes missing en/sv/es subtitles and generates them via the Asubz engine.</summary>
public sealed class GenerateSubtitlesTask : IScheduledTask
{
    private readonly ILibraryManager _library;
    private readonly SubtitleGenerator _generator;
    private readonly ItemRefresher _refresher;
    private readonly WorkGate _gate;
    private readonly ILogger<GenerateSubtitlesTask> _log;

    public GenerateSubtitlesTask(ILibraryManager library, SubtitleGenerator generator, ItemRefresher refresher, WorkGate gate, ILogger<GenerateSubtitlesTask> log)
    {
        _library = library; _generator = generator; _refresher = refresher; _gate = gate; _log = log;
    }

    public string Name => "Generate subtitles (Asubz)";
    public string Key => "AsubzGenerateSubtitles";
    public string Description => "Creates English, Swedish and Spanish subtitles from the audio of movies and episodes that lack them.";
    public string Category => "Asubz";

    /// <summary>Nightly at 02:00, so videos left to the task (many added at once, or while the engine was down) are done
    /// without anyone starting it; Jellyfin uses this only until the user changes the task's schedule.</summary>
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(2).Ticks },
    };

    /// <summary>The settings that decide which engine a run uses differ.</summary>
    public static bool EngineChanged(Configuration.PluginConfiguration was, Configuration.PluginConfiguration now) =>
        was.UseRemoteEngine != now.UseRemoteEngine
        || (now.UseRemoteEngine && (!string.Equals(was.EngineUrl?.Trim(), now.EngineUrl?.Trim(), StringComparison.OrdinalIgnoreCase)
                                    || was.EngineApiKey != now.EngineApiKey));

    /// <summary>True once a run that started at <paramref name="startedUtc"/> has used its <paramref name="hours"/>.</summary>
    /// In hours, not as a TimeSpan: a limit of hundreds of millions of hours (typed to mean "never") overflowed it and every
    /// run failed before its first video (run 266).
    public static bool OverTime(DateTime startedUtc, int hours, DateTime nowUtc) => hours > 0 && (nowUtc - startedUtc).TotalHours >= hours;

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Asubz is not initialised");
        if (SubtitleGenerator.WantedLanguages(cfg).Count == 0) { _log.LogInformation("Asubz: no languages selected"); return; }

        var engine = _generator.CreateEngine(cfg);   // null: built-in engine
        if (engine is not null && await engine.CheckAsync(ct).ConfigureAwait(false) is { Ok: false } down)
            throw new InvalidOperationException("Asubz: " + EngineClient.Explain(cfg.EngineUrl, down.Problem, "or turn off 'Use a separate engine' to use the built-in one"));

        _generator.CleanTempFiles();
        var orphans = _generator.Generated.CleanOrphans();
        _generator.Failures.NoteMoved();   // skips follow a video whose folder was moved or renamed (run 255)
        if (orphans > 0) _log.LogInformation("Asubz: removed {Count} generated subtitle(s) whose video is gone", orphans);
        if (_generator.Quality.ForgetGone() is > 0 and var unlisted)
            _log.LogInformation("Asubz: {Count} video(s) whose file is gone left the quality list", unlisted);
        foreach (var video in _generator.Generated.RemoveForeign(Local.LanguageCheck.TextLooksForeign))
        {
            const string why = "an earlier English subtitle read like another language spelled as English (removed with its translations)";
            _generator.Failures.RecordPermanent(video, why);
            _log.LogInformation("Asubz: {Path}: removed our subtitles, {Reason}", video, why);
            // Jellyfin's watcher is told to look away (QuietPaths), so the video is refreshed here to drop the subtitles
            // a lookup or refresh that throws only leaves the old entry listed until Jellyfin's next scan; it ended the
            // run before its first video (run 323)
            try { if (_library.FindByPath(video, false) is { } gone) _refresher.Refresh(gone); }
            catch (Exception e) when (e is not OperationCanceledException) { _log.LogDebug(e, "Asubz: could not refresh {Path}", video); }
        }

        var candidates = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
                IsVirtualItem = false,
                Recursive = true,
            })
            .SelectMany(i => ItemRefresher.WithVersions(i, _library))   // every version of a movie, not only the primary file
            .DistinctBy(i => i.Id)
            .Where(SubtitleGenerator.IsCandidate)
            .Where(i => Libraries.Included(i, _library, cfg.ExcludedLibraries))
            .Where(i => !_generator.Failures.ShouldSkip(i.Path, cfg.UseRemoteEngine, cfg.TranscribeOtherLanguages))
            .Where(i => NeedsWork(i, cfg));
        var todo = WorkOrder(candidates).ToList();
        _generator.Generated.SaveLearned();
        if (cfg.MaxItemsPerRun > 0) todo = todo.Take(cfg.MaxItemsPerRun).ToList();
        _log.LogInformation("Asubz: {Count} item(s) need subtitles", todo.Count);

        int generated = 0, failed = 0;
        EngineUnavailableException? outage = null;
        var started = DateTime.UtcNow;
        for (var n = 0; n < todo.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            if (OverTime(started, Plugin.Instance?.Configuration.RunHourLimit ?? 0, DateTime.UtcNow))
            {
                _log.LogInformation("Asubz: stopping after {Hours} hours (the run limit); {Left} item(s) are left for the next run",
                    Plugin.Instance!.Configuration.RunHourLimit, todo.Count - n);
                break;
            }
            var item = todo[n];
            var idx = n;   // Progress<T> callbacks run later; don't capture the loop variable
            var itemProgress = new SyncProgress(p => progress.Report((idx + p / 100.0) * 100.0 / todo.Count));
            // nobody watching, inside the allowed hours. The wait can be long (the allowed hours closed mid-run: until
            // they open the next night), so the run limit ends it: before, the run waited all day, did one more video
            // the next night and only then stopped (run 258)
            bool Over() => OverTime(started, Plugin.Instance?.Configuration.RunHourLimit ?? 0, DateTime.UtcNow);
            if (!await _gate.WaitAsync(ct, Over).ConfigureAwait(false) || Over())
            {
                _log.LogInformation("Asubz: stopping after {Hours} hours (the run limit, reached while waiting); {Left} item(s) are left for the next run",
                    Plugin.Instance!.Configuration.RunHourLimit, todo.Count - n);
                break;
            }
            // the settings as they are now (saving the page replaces them): a library left out, or the other engine chosen,
            // during a run of up to six hours applied only to the next run (run 260)
            var live = Plugin.Instance?.Configuration ?? cfg;
            if (!Libraries.Included(item, _library, live.ExcludedLibraries)) continue;
            if (EngineChanged(cfg, live))
            {
                _log.LogInformation("Asubz: the engine setting changed during the run; using the new one from here");
                cfg = live;
                try { engine = _generator.CreateEngine(live); }
                catch (EngineUnavailableException e)   // a key that can't be sent (run 160)
                {
                    _log.LogError(e, "Asubz: {Reason}; stopping this run (remaining items are retried next run)", e.Message);
                    outage = e;
                    break;
                }
            }
            try
            {
                if (await _generator.ProcessAsync(item, engine, itemProgress, ct, _gate.ShouldYield).ConfigureAwait(false))
                {
                    generated++;
                    _refresher.Refresh(item);   // lets Jellyfin index the new subtitle files of this item
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (YieldException)
            {
                // someone started watching while this item's audio was being read: wait, then do the same item again
                _log.LogInformation("Asubz: {Path}: stopped, someone started watching; it is redone when nobody is", item.Path);
                n--;
            }
            catch (ItemNotReadyException e)
            {
                _log.LogInformation("Asubz: {Path}: skipped this run, {Reason}", item.Path, e.Message);
                if (e.Unread)
                {
                    _refresher.ReadAgain(item);
                    _log.LogInformation("Asubz: {Path}: asked Jellyfin to read the file again", item.Path);
                }
            }
            catch (EngineUnavailableException e)
            {
                _log.LogError(e, "Asubz: {Reason}; stopping this run (remaining items are retried next run)", e.Message);
                outage = e;
                _generator.Notify.SendStopped(cfg.NotifyUrl, e.Message);
                break;
            }
            catch (Exception e)
            {
                failed++;
                _log.LogError(e, "Asubz: failed for {Path}", item.Path);
            }
        }
        _log.LogInformation("Asubz: finished, generated for {Gen} item(s), {Failed} failed", generated, failed);
        // make the dashboard show the run as failed, with the reason, instead of "Completed"
        if (outage is not null) throw new InvalidOperationException($"Asubz stopped: {outage.Message}", outage);
        progress.Report(100);
    }

    /// <summary>One video that can't be looked at (an unreadable file, a broken entry in Jellyfin) must not stop the run
    /// for the whole library: it is logged and left out (run 74).</summary>
    private bool NeedsWork(BaseItem item, Configuration.PluginConfiguration cfg)
    {
        try { return _generator.Missing(item, cfg).Count > 0; }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning("Asubz: {Path}: left out of this run, could not check its subtitles ({Error})", item.Path, e.Message);
            return false;
        }
    }

    /// <summary>Newest additions first, so something added today gets subtitles today instead of after days of backlog
    /// (and a per-run limit takes the newest); within one addition, by path, so a season goes episode by episode.
    /// Without an order the database's own came out: episode 1 of every series, then episode 2 of every series...</summary>
    public static IEnumerable<BaseItem> WorkOrder(IEnumerable<BaseItem> items) =>
        items.OrderByDescending(i => i.DateCreated.Date).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase);
}
