using Asubz.Plugin.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Asubz.Plugin.Api;

/// <summary>Admin-only endpoints used by the plugin's settings page.</summary>
[ApiController]
[Route("Asubz")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class AsubzController : ControllerBase
{
    private readonly SubtitleGenerator _generator;
    private readonly AutoProcessor _auto;
    private readonly WorkGate _work;
    private readonly MediaBrowser.Model.Tasks.ITaskManager? _tasks;

    private readonly MediaBrowser.Controller.Library.ILibraryManager? _library;

    public AsubzController(SubtitleGenerator generator, AutoProcessor auto, WorkGate work, MediaBrowser.Model.Tasks.ITaskManager? tasks = null,
        MediaBrowser.Controller.Library.ILibraryManager? library = null)
    { _generator = generator; _auto = auto; _work = work; _tasks = tasks; _library = library; }

    /// <summary>What "Check and remake subtitles" would make again: counts by reason and the first files. Changes nothing.</summary>
    [HttpGet("Check")]
    public ActionResult<object> Check()
    {
        var all = _generator.CheckFindings(_library, Plugin.Instance?.Configuration, HttpContext?.RequestAborted ?? CancellationToken.None);
        var found = _library is not null && Plugin.Instance?.Configuration is { } cfg ? SubtitleCheck.Remakeable(all, cfg, _library, _generator) : all;
        return Ok(new
        {
            files = _generator.Generated.Snapshot().Count,
            remake = found.Count,
            kept = all.Count - found.Count,   // could be better, but would not be made again: left alone
            videos = found.Select(f => f.Media).Distinct(PathCompare.Comparer).Count(),
            reasons = found.GroupBy(f => f.Reason.Split(" (")[0]).ToDictionary(g => g.Key, g => g.Count()),
            examples = found.Take(20).Select(f => new { f.Subtitle, f.Reason }),
        });
    }

    public sealed record NotifyTestBody(string? Url);

    /// <summary>Sends a test message to the webhook given (the settings page's value, saved or not).
    /// The address comes in the body: webhook addresses hold their secret (a Discord token), and Jellyfin writes a slow
    /// request's full URL, query included, to its log (run 197). The query form still works.</summary>
    [HttpPost("Notify/Test")]
    public async Task<ActionResult> NotifyTest([FromQuery] string? url, [FromBody] NotifyTestBody? body = null)
    {
        var problem = await _generator.Notify.TestAsync(body?.Url ?? url ?? Plugin.Instance?.Configuration.NotifyUrl).ConfigureAwait(false);
        return problem is null ? NoContent() : BadRequest(new { problem });
    }

    /// <summary>Starts "Check and remake subtitles (Asubz)".</summary>
    [HttpPost("Check/Remake")]
    public ActionResult Remake()
    {
        if (_tasks is null) return Problem("Jellyfin's task manager is not available");
        _tasks.QueueScheduledTask<Tasks.CheckSubtitlesTask>();
        return Accepted();
    }

    /// <summary>For the overview: what is happening now and what has been made.</summary>
    [HttpGet("Status")]
    public ActionResult<object> Status()
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        var made = _generator.Generated.Snapshot().Values.ToList();
        var failures = _generator.Failures.Snapshot().Values.ToList();
        return Ok(new
        {
            current = _generator.Current,
            waiting = _work.WaitReason(cfg),   // why background work would wait right now (null: it wouldn't)
            queued = _auto.QueuedCount,
            subtitles = made.Count,
            videos = made.Select(e => e.Media).Distinct(PathCompare.Comparer).Count(),
            byLanguage = made.GroupBy(e => e.Lang).ToDictionary(g => g.Key, g => g.Count()),
            failed = failures.Count,
            skipped = failures.Count(f => f.Attempts >= FailureStore.MaxAttempts && !(cfg.UseRemoteEngine && FailureStore.BuiltInOnly(f.LastError))),
            paused = cfg.Paused,
            task = TaskState(),
        });
    }

    /// <summary>The "Generate subtitles (Asubz)" task: running (and how far), and when it last finished.</summary>
    private object? TaskState()
    {
        var t = _tasks?.ScheduledTasks.FirstOrDefault(x => x.ScheduledTask is Tasks.GenerateSubtitlesTask);
        if (t is null) return null;
        return new
        {
            running = t.State == MediaBrowser.Model.Tasks.TaskState.Running,
            progress = t.CurrentProgress,
            lastEndUtc = t.LastExecutionResult is { } r ? DateTime.SpecifyKind(r.EndTimeUtc, DateTimeKind.Utc) : (DateTime?)null,   // sent with its Z
            lastStatus = t.LastExecutionResult?.Status.ToString(),
        };
    }

    /// <summary>Generate one item's subtitles now (in the background); 400 with the reason when it can't.</summary>
    [HttpPost("Generate/{itemId}")]
    public async Task<ActionResult> GenerateNow([FromRoute] Guid itemId) =>
        await _auto.GenerateNowAsync(itemId, HttpContext?.RequestAborted ?? CancellationToken.None).ConfigureAwait(false) is { } why
            ? BadRequest(new { problem = why }) : Accepted();

    /// <summary>Make one movie's, episode's, season's or show's subtitles again (Asubz's own unchanged files); 400 with the
    /// reason when nothing can be done.</summary>
    [HttpPost("Remake/{itemId}")]
    public async Task<ActionResult<object>> RemakeNow([FromRoute] Guid itemId)
    {
        var r = await _auto.RemakeNowAsync(itemId, HttpContext?.RequestAborted ?? CancellationToken.None).ConfigureAwait(false);
        return r.Problem is { } why ? BadRequest(new { problem = why, removed = r.Removed, kept = r.Kept })
                                    : Ok(new { removed = r.Removed, kept = r.Kept, videos = r.Videos, queued = r.Queued });
    }

    /// <summary>Generate the episodes of a season or show that miss subtitles (the first now, the rest queued); 400 with
    /// the reason when nothing can be done.</summary>
    [HttpPost("GenerateAll/{itemId}")]
    public async Task<ActionResult<object>> GenerateAll([FromRoute] Guid itemId)
    {
        var r = await _auto.GenerateAllAsync(itemId, HttpContext?.RequestAborted ?? CancellationToken.None).ConfigureAwait(false);
        return r.Problem is { } why ? BadRequest(new { problem = why }) : Ok(new { videos = r.Videos, queued = r.Queued });
    }

    /// <summary>Pause (?on=true) or resume (?on=false) background work; kept over a restart.</summary>
    [HttpPost("Pause")]
    public ActionResult Pause([FromQuery] bool on = true)
    {
        if (Plugin.Instance is not { } plugin) return Problem("plugin not initialised");
        plugin.Configuration.Paused = on;
        plugin.SaveConfiguration();
        Logging.AsubzLog.Instance?.Info(on ? "Asubz: background work paused from the settings page" : "Asubz: background work resumed");
        return NoContent();
    }

    /// <summary>Start the "Generate subtitles (Asubz)" task now, as Dashboard → Scheduled Tasks does.</summary>
    [HttpPost("RunTask")]
    public ActionResult RunTask()
    {
        if (_tasks is null) return Problem("Jellyfin's task manager is not available");
        _tasks.QueueScheduledTask<Tasks.GenerateSubtitlesTask>();
        return Accepted();
    }

    /// <summary>The library item of a media path, for the settings page's buttons (Retry, Make again, Show).</summary>
    /// A lookup that throws (a path the library refuses, the database busy) gives that row no buttons rather than
    /// breaking the whole list (run 311).
    private Guid? ItemOf(string path)
    {
        try { return _library?.FindByPath(path, false) is { } item && item.Id != Guid.Empty ? item.Id : null; }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public sealed record FailureDto(string Path, int Attempts, bool Skipped, string LastError, DateTime LastAttemptUtc, Guid? ItemId = null);

    [HttpGet("Failures")]
    public ActionResult<IEnumerable<FailureDto>> GetFailures() =>
        Ok(_generator.Failures.Snapshot()
            .Select(kv => new FailureDto(kv.Key, kv.Value.Attempts, kv.Value.Attempts >= FailureStore.MaxAttempts
                && !(Plugin.Instance?.Configuration.UseRemoteEngine == true && FailureStore.BuiltInOnly(kv.Value.LastError)), kv.Value.LastError, kv.Value.LastAttemptUtc))
            .OrderByDescending(f => f.LastAttemptUtc)
            .Select((f, i) => i < ShownWithButtons ? f with { ItemId = ItemOf(f.Path) } : f).ToList());

    /// <summary>The rows the page shows with buttons: their items are looked up, the rest (thousands, for the quality
    /// list) aren't.</summary>
    public const int ShownWithButtons = 40;

    public sealed record QualityDto(string Path, string Name, string Source, string? Model, int Words, double? UnsureShare, string Label, int BurnedLines, DateTime WhenUtc, Guid? ItemId = null);

    /// <summary>Per video, how sure the speech model was: least sure first.</summary>
    [HttpGet("Quality")]
    public ActionResult<IEnumerable<QualityDto>> GetQuality() =>
        Ok(_generator.Quality.Snapshot()
            .Select(kv => new QualityDto(kv.Key, kv.Value.Name, kv.Value.Source, kv.Value.Model, kv.Value.Words, kv.Value.UnsureShare,
                QualityStore.Label(kv.Value.UnsureShare), kv.Value.BurnedLines, kv.Value.WhenUtc))
            .OrderByDescending(q => q.UnsureShare ?? -1).ThenByDescending(q => q.WhenUtc)
            .Select((q, i) => i < ShownWithButtons ? q with { ItemId = ItemOf(q.Path) } : q).ToList());

    /// <summary>Clear one item (?path=...) or all, so they are retried on the next run.</summary>
    [HttpDelete("Failures")]
    public ActionResult<int> ClearFailures([FromQuery] string? path) => Ok(_generator.Failures.Clear(path));

    /// <summary>Asubz doesn't regenerate a subtitle the user deleted. This lets those (all, or one video's) be made again.</summary>
    [HttpDelete("Deleted")]
    public ActionResult<int> ForgetDeleted([FromQuery] string? path) => Ok(_generator.Generated.ForgetDeleted(path));

    /// <summary>The end of asubz.log, for the settings page.</summary>
    [HttpGet("Log")]
    [Produces("text/plain")]
    public ActionResult<string> GetLog([FromQuery] bool all = false)
    {
        if (Logging.AsubzLog.Instance is not { } log) return Content("(no Asubz log: Jellyfin's log folder is not known)", "text/plain");
        try
        {
            var text = all ? log.All() : log.Tail();   // all: the whole log with its rolled files, for "Download"
            return Content(text.Length > 0 ? text : "(the log is empty)", "text/plain");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Content("Could not read " + log.FilePath + ": " + e.Message, "text/plain");
        }
    }

    /// <summary>Empties asubz.log and deletes its rolled files.</summary>
    [HttpPost("ClearLog")]
    public ActionResult ClearLog()
    {
        Logging.AsubzLog.Instance?.Clear();
        Logging.AsubzLog.Instance?.Info("Log cleared from the settings page");
        return NoContent();
    }

    /// <summary>Disk used by the downloaded models, and how much of it the current settings don't use (run 136).</summary>
    [HttpGet("Models")]
    public ActionResult<object> ModelsOnDisk()
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        var keep = SubtitleGenerator.NeededModels(cfg).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var disk = _generator.Models.OnDisk();
        return Ok(new
        {
            totalMB = disk.Sum(d => d.Bytes) / 1048576,
            unusedMB = disk.Where(d => !keep.Contains(d.Key)).Sum(d => d.Bytes) / 1048576,
            unused = disk.Where(d => !keep.Contains(d.Key)).Select(d => d.Key).ToList(),
        });
    }

    [HttpPost("Models/RemoveUnused")]
    public async Task<ActionResult<object>> RemoveUnusedModels()
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        var freed = await _generator.RemoveUnusedModelsAsync(cfg).ConfigureAwait(false);
        if (freed is null) return Conflict(new { problem = "subtitles are being made right now; try again when it is idle" });
        Logging.AsubzLog.Instance?.Info($"Removed unused models from the settings page ({freed / 1048576} MB)");
        return Ok(new { freedMB = freed / 1048576 });
    }

    [HttpGet("Engine/Health")]
    public async Task<ActionResult<object>> EngineHealth(CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        if (cfg.UseRemoteEngine && EngineClient.UrlProblem(cfg.EngineUrl) is { } bad)
            return Ok(new { ok = false, builtIn = false, url = cfg.EngineUrl, problem = bad });
        EngineClient? engine;
        // an API key that can't be sent (a pasted tab or control character) is said on the page, not a bare 500 (run 160)
        try { engine = _generator.CreateEngine(cfg); }
        catch (EngineUnavailableException e) { return Ok(new { ok = false, builtIn = false, url = cfg.EngineUrl, problem = e.Message }); }
        if (engine is null)
        {
            var platformOk = Local.NativeLoader.NativePath() is not null;
            // the speech model plus a translation model for each wanted translation
            var sets = SubtitleGenerator.WantedLanguages(cfg).Where(l => l != "en").Select(Local.ModelStore.Translation)
                .Prepend(SubtitleGenerator.SpeechSet(cfg)).ToList();
            if (cfg.SpeakerDashes) sets.Add(Local.ModelStore.Speaker);   // fetched with the first transcription (run 128)
            if (cfg.LeaveOutLyrics) sets.Add(Local.ModelStore.Songs);
            // fetched only when a video in another language comes (run 119), so not counted as needed
            var other = cfg.TranscribeOtherLanguages && !_generator.Models.IsReady(Local.ModelStore.ParakeetV3) ? Local.ModelStore.ParakeetV3.TotalBytes / 1048576 : 0;
            var cohere = SubtitleGenerator.UsesCohere(cfg);
            var builtMissing = cohere ? Local.CohereModel.MissingBuiltBytes(_generator.Models.DirOf(Local.CohereModel.Files)) : 0;
            return Ok(new
            {
                ok = platformOk, builtIn = true, platform = Local.NativeLoader.Rid(), platformOk,
                // Cohere Transcribe 2: the weights rebuilt from its download count too (1.8 GB more on disk)
                modelReady = sets.All(_generator.Models.IsReady) && builtMissing == 0,
                modelMB = (sets.Sum(x => x.TotalBytes) + (cohere ? Local.CohereModel.BuiltBytes : 0)) / 1048576,
                missingMB = (sets.Where(x => !_generator.Models.IsReady(x)).Sum(x => x.TotalBytes) + builtMissing) / 1048576,
                threads = SubtitleGenerator.Threads(cfg),
                otherLanguagesMB = other,
                speech = cohere ? "cohere" : "parakeet", speechAuto = SubtitleGenerator.AutoSpeech(cfg),
            });
        }
        var (ok, problem) = await engine.CheckAsync(ct).ConfigureAwait(false);
        return Ok(new { ok, builtIn = false, url = cfg.EngineUrl, problem });
    }
}
