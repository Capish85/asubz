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
    private readonly ILogger<GenerateSubtitlesTask> _log;

    public GenerateSubtitlesTask(ILibraryManager library, SubtitleGenerator generator, ILogger<GenerateSubtitlesTask> log)
    {
        _library = library; _generator = generator; _log = log;
    }

    public string Name => "Generate subtitles (Asubz)";
    public string Key => "AsubzGenerateSubtitles";
    public string Description => "Creates English, Swedish and Spanish subtitles from the audio of movies and episodes that lack them.";
    public string Category => "Asubz";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();   // manual until the user opts in

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Asubz is not initialised");
        if (SubtitleGenerator.WantedLanguages(cfg).Count == 0) { _log.LogInformation("Asubz: no languages selected"); return; }

        var engine = _generator.CreateEngine(cfg);   // null: built-in engine
        if (engine is not null && !await engine.IsHealthyAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException($"Asubz engine not reachable at {cfg.EngineUrl} (or turn off 'Use a separate engine' to use the built-in one)");

        var todo = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode },
                IsVirtualItem = false,
                Recursive = true,
            })
            .Where(SubtitleGenerator.IsCandidate)
            .Where(i => !_generator.Failures.ShouldSkip(i.Path))
            .Where(i => _generator.Missing(i, cfg).Count > 0)
            .ToList();
        if (cfg.MaxItemsPerRun > 0) todo = todo.Take(cfg.MaxItemsPerRun).ToList();
        _log.LogInformation("Asubz: {Count} item(s) need subtitles", todo.Count);

        int generated = 0, failed = 0;
        for (var n = 0; n < todo.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var item = todo[n];
            var idx = n;   // Progress<T> callbacks run later; don't capture the loop variable
            var itemProgress = new Progress<double>(p => progress.Report((idx + p / 100.0) * 100.0 / todo.Count));
            try
            {
                if (await _generator.ProcessAsync(item, engine, itemProgress, ct).ConfigureAwait(false)) generated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (EngineUnavailableException e)
            {
                _log.LogError(e, "Asubz: {Reason}; stopping this run (remaining items are retried next run)", e.Message);
                break;
            }
            catch (Exception e)
            {
                failed++;
                _log.LogError(e, "Asubz: failed for {Path}", item.Path);
            }
        }
        if (generated > 0) _library.QueueLibraryScan();   // lets Jellyfin index the new external subtitle files
        progress.Report(100);
        _log.LogInformation("Asubz: finished, generated for {Gen} item(s), {Failed} failed", generated, failed);
    }
}
