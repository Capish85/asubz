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
    /// to the scheduled task, which the user runs (or schedules) when it suits them.</summary>
    public const int BurstLimit = 20;
    public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(30);

    private readonly ILibraryManager _library;
    private readonly SubtitleGenerator _generator;
    private readonly ItemRefresher _refresher;
    private readonly ILogger<AutoProcessor> _log;
    private readonly Queue<DateTime> _recent = new();
    private readonly object _burstLock = new();
    private bool _burstLogged;
    private readonly Channel<(Guid Id, DateTime AddedUtc)> _queue = Channel.CreateUnbounded<(Guid, DateTime)>();
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public AutoProcessor(ILibraryManager library, SubtitleGenerator generator, ItemRefresher refresher, ILogger<AutoProcessor> log)
    {
        _library = library; _generator = generator; _refresher = refresher; _log = log;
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
        if (!SubtitleGenerator.IsCandidate(e.Item)) return;
        if (!AcceptBurst(DateTime.UtcNow))
        {
            if (!_burstLogged) _log.LogInformation("Asubz: many items are being added at once; they are left for the scheduled task 'Generate subtitles (Asubz)'");
            _burstLogged = true;
            return;
        }
        _queue.Writer.TryWrite((e.Item.Id, DateTime.UtcNow));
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

    private async Task RunAsync(CancellationToken ct)
    {
        await foreach (var (id, added) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var wait = added + Settle - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                var newItem = _library.GetItemById(id);
                if (newItem is null) continue;
                foreach (var item in ItemRefresher.WithVersions(newItem, _library).ToList())
                {
                    if (!SubtitleGenerator.IsCandidate(item)) continue;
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
                        _refresher.Refresh(item);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { _log.LogError(e, "Asubz: auto-processing failed for item {Id}", id); }
        }
    }

    public void Dispose() => _cts?.Dispose();
}
