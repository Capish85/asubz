using Asubz.Plugin.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Tasks;

/// <summary>Removes the Asubz subtitles <see cref="SubtitleCheck"/> flags (only Asubz's own, unchanged files) and starts
/// "Generate subtitles (Asubz)" to make them again, which waits for the allowed hours and for nobody watching.</summary>
public sealed class CheckSubtitlesTask : IScheduledTask
{
    private readonly SubtitleGenerator _generator;
    private readonly ITaskManager _tasks;
    private readonly ILibraryManager _library;
    private readonly ItemRefresher _refresher;
    private readonly ILogger<CheckSubtitlesTask> _log;

    public CheckSubtitlesTask(SubtitleGenerator generator, ITaskManager tasks, ILibraryManager library, ItemRefresher refresher, ILogger<CheckSubtitlesTask> log)
    {
        _generator = generator; _tasks = tasks; _library = library; _refresher = refresher; _log = log;
    }

    public string Name => "Check and remake subtitles (Asubz)";
    public string Key => "AsubzCheckSubtitles";
    public string Description => "Looks over the subtitles Asubz made and makes again the ones a newer version would improve (damaged, or made before 0.5.8.0). Files someone edited are never touched.";
    public string Category => "Asubz";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken ct)
    {
        var all = _generator.CheckFindings(_library, Plugin.Instance?.Configuration, ct);
        _generator.Generated.SaveLearned();   // the file stamps the review confirmed: not hashed again next time (as run 148)
        var found = Plugin.Instance?.Configuration is { } cfg ? SubtitleCheck.Remakeable(all, cfg, _library, _generator) : new List<SubtitleCheck.Finding>();
        if (found.Count < all.Count)
            _log.LogInformation("Asubz: {Kept} subtitle(s) that could be better are kept: they would not be made again (language switched off, library unticked or video skipped)", all.Count - found.Count);
        var removed = 0;
        var videos = new HashSet<string>(PathCompare.Comparer);
        for (var i = 0; i < found.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = found[i];
            if (_generator.Generated.RemoveForRemake(f.Subtitle))
            {
                removed++; videos.Add(f.Media);
                _log.LogInformation("Asubz: {Path}: removed to be made again, {Reason}", f.Subtitle, f.Reason);
            }
            progress.Report(100.0 * (i + 1) / Math.Max(1, found.Count));
        }
        _log.LogInformation("Asubz: checked the subtitles Asubz made: {Removed} removed to be made again, for {Videos} video(s)", removed, videos.Count);
        // queued first: a lookup below that threw left the videos without their removed files until the next night (run 328)
        if (removed > 0) _tasks.QueueIfNotRunning<GenerateSubtitlesTask>();
        // the video's listing drops the removed files now, not only once the new ones are written
        foreach (var v in videos)
            try { if (_library.FindByPath(v, false) is { } item) _refresher.Refresh(item); }
            catch (Exception e) when (e is not OperationCanceledException) { _log.LogDebug(e, "Asubz: could not refresh {Path}", v); }
        return Task.CompletedTask;
    }
}
