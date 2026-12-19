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

    private readonly ILibraryManager _library;
    private readonly SubtitleGenerator _generator;
    private readonly ILogger<AutoProcessor> _log;
    private readonly Channel<(Guid Id, DateTime AddedUtc)> _queue = Channel.CreateUnbounded<(Guid, DateTime)>();
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public AutoProcessor(ILibraryManager library, SubtitleGenerator generator, ILogger<AutoProcessor> log)
    {
        _library = library; _generator = generator; _log = log;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemAdded;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemAdded;
        _queue.Writer.TryComplete();
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { } }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (Plugin.Instance?.Configuration.AutoProcessNewItems != true) return;
        if (SubtitleGenerator.IsCandidate(e.Item)) _queue.Writer.TryWrite((e.Item.Id, DateTime.UtcNow));
    }

    /// <summary>File considered settled when unchanged for <see cref="Settle"/>.</summary>
    public static bool IsSettled(FileInfo f, DateTime nowUtc) => f.Exists && nowUtc - f.LastWriteTimeUtc >= Settle;

    private async Task RunAsync(CancellationToken ct)
    {
        await foreach (var (id, added) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var wait = added + Settle - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                var item = _library.GetItemById(id);
                if (item is null || !SubtitleGenerator.IsCandidate(item)) continue;
                for (var i = 0; i < 60 && !IsSettled(new FileInfo(item.Path), DateTime.UtcNow); i++)
                    await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);

                var cfg = Plugin.Instance!.Configuration;
                if (_generator.Missing(item, cfg).Count == 0) continue;
                var engine = _generator.CreateEngine(cfg);
                if (engine is not null && !await engine.IsHealthyAsync(ct).ConfigureAwait(false))
                {
                    _log.LogWarning("Asubz: engine unreachable, {Path} left for the scheduled task", item.Path);
                    continue;
                }
                if (await _generator.ProcessAsync(item, engine, null, ct).ConfigureAwait(false))
                    _library.QueueLibraryScan();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { _log.LogError(e, "Asubz: auto-processing failed for item {Id}", id); }
        }
    }

    public void Dispose() => _cts?.Dispose();
}
