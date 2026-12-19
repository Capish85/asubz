using Asubz.Plugin.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>Generates missing subtitles for one item. Shared by the scheduled task and the new-item auto processor;
/// a gate makes sure only one item is extracted/transcribed at a time.</summary>
public sealed class SubtitleGenerator
{
    private readonly IMediaSourceManager _sources;
    private readonly IMediaEncoder _encoder;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<SubtitleGenerator> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FailureStore? _failures;

    public SubtitleGenerator(IMediaSourceManager sources, IMediaEncoder encoder, IHttpClientFactory http, ILogger<SubtitleGenerator> log)
    {
        _sources = sources; _encoder = encoder; _http = http; _log = log;
    }

    public FailureStore Failures => _failures ??= new FailureStore(Plugin.Instance?.DataFolderPath ?? Path.Combine(Path.GetTempPath(), "asubz"));

    public static List<string> WantedLanguages(PluginConfiguration cfg)
    {
        var w = new List<string>();
        if (cfg.GenerateEnglish) w.Add("en");
        if (cfg.GenerateSwedish) w.Add("sv");
        if (cfg.GenerateSpanish) w.Add("es");
        return w;
    }

    public static bool IsCandidate(BaseItem item) =>
        item is MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Episode
        && !item.IsVirtualItem && !string.IsNullOrEmpty(item.Path) && File.Exists(item.Path);

    /// <summary>Languages still missing. Forced-only tracks (foreign-dialogue parts) and untagged tracks don't count.</summary>
    public static List<string> Missing(IEnumerable<MediaStream> streams, string mediaPath, PluginConfiguration cfg)
    {
        var have = streams.Where(s => s.Type == MediaStreamType.Subtitle && !s.IsForced)
            .Select(s => SubtitleNaming.Normalize(s.Language)).OfType<string>().ToHashSet();
        var wanted = WantedLanguages(cfg);
        // our own earlier output that Jellyfin has not indexed yet
        foreach (var l in wanted.Where(l => File.Exists(SubtitleNaming.PathFor(mediaPath, l, cfg.TagGeneratedFiles)))) have.Add(l);
        return wanted.Where(l => !have.Contains(l)).ToList();
    }

    public List<string> Missing(BaseItem item, PluginConfiguration cfg) => Missing(_sources.GetMediaStreams(item.Id), item.Path, cfg);

    public EngineClient CreateEngine(PluginConfiguration cfg) =>
        new(_http.CreateClient("Asubz"), cfg.EngineUrl, cfg.EngineApiKey, _log);

    /// <returns>true when subtitles were written. Throws on failure (recorded in <see cref="Failures"/>).</returns>
    public async Task<bool> ProcessAsync(BaseItem item, EngineClient engine, IProgress<double>? progress, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Asubz is not initialised");
        if (!IsCandidate(item) || Failures.ShouldSkip(item.Path)) return false;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var streams = _sources.GetMediaStreams(item.Id);
            var missing = Missing(streams, item.Path, cfg);   // re-check inside the gate: the other worker may have done it
            if (missing.Count == 0) return false;

            var audio = StreamPicker.Pick(streams.Where(s => s.Type == MediaStreamType.Audio).Select(s =>
                new AudioCandidate(s.Index, s.Language, s.Channels ?? 2, s.IsDefault, s.Title, false)));
            if (audio is null) throw new InvalidOperationException("no audio stream");

            var tmp = Path.Combine(Path.GetTempPath(), $"asubz-{Guid.NewGuid():N}.flac");
            try
            {
                progress?.Report(0);
                _log.LogInformation("Asubz: {Path}: extracting audio stream {Idx} ({Ch} ch)", item.Path, audio.Index, audio.Channels);
                await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, audio.Channels, tmp, ct).ConfigureAwait(false);
                progress?.Report(5);

                // The engine always produces English first; sv/es are translated from it.
                var id = await engine.SubmitAsync(tmp, missing.Where(l => l != "en"), ct).ConfigureAwait(false);
                File.Delete(tmp);
                var st = await engine.WaitAsync(id, TimeSpan.FromMinutes(Math.Max(5, cfg.JobTimeoutMinutes)),
                    s => progress?.Report(5 + 90 * s.Progress), ct).ConfigureAwait(false);

                foreach (var lang in missing)
                {
                    var srt = await engine.GetSrtAsync(id, lang, ct).ConfigureAwait(false);
                    var dest = SubtitleNaming.PathFor(item.Path, lang, cfg.TagGeneratedFiles);
                    await File.WriteAllTextAsync(dest + ".tmp", srt, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
                    File.Move(dest + ".tmp", dest, overwrite: false);   // never replace an existing file
                    _log.LogInformation("Asubz: wrote {Dest} (spoken language {Lang})", dest, st.Language);
                }
                await engine.DeleteAsync(id).ConfigureAwait(false);
                Failures.RecordSuccess(item.Path);
                progress?.Report(100);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (EngineUnavailableException) { throw; }   // engine outage: not this file's fault
            catch (Exception e)
            {
                Failures.RecordFailure(item.Path, e.Message);
                throw;
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
                foreach (var l in missing) { var t = SubtitleNaming.PathFor(item.Path, l, cfg.TagGeneratedFiles) + ".tmp"; if (File.Exists(t)) File.Delete(t); }
            }
        }
        finally { _gate.Release(); }
    }
}
