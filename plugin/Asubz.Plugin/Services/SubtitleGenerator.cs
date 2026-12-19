using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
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
    private ModelStore? _models;

    public SubtitleGenerator(IMediaSourceManager sources, IMediaEncoder encoder, IHttpClientFactory http, ILogger<SubtitleGenerator> log)
    {
        _sources = sources; _encoder = encoder; _http = http; _log = log;
    }

    private static string DataFolder => Plugin.Instance?.DataFolderPath ?? Path.Combine(Path.GetTempPath(), "asubz");

    public FailureStore Failures => _failures ??= new FailureStore(DataFolder);

    public ModelStore Models => _models ??= new ModelStore(Path.Combine(DataFolder, "models"), CreateDownloadClient(), _log);

    private HttpClient CreateDownloadClient()
    {
        var c = _http.CreateClient("AsubzModels");
        c.Timeout = Timeout.InfiniteTimeSpan;   // the encoder is ~600 MB; cancellation comes from the task's token
        return c;
    }

    /// <summary>The built-in engine only produces English so far; Swedish/Spanish need the remote engine for now.</summary>
    public static bool BuiltInCanTranslate => false;

    public static List<string> WantedLanguages(PluginConfiguration cfg)
    {
        var w = new List<string>();
        var translate = cfg.UseRemoteEngine || BuiltInCanTranslate;
        if (cfg.GenerateEnglish) w.Add("en");
        if (cfg.GenerateSwedish && translate) w.Add("sv");
        if (cfg.GenerateSpanish && translate) w.Add("es");
        return w;
    }

    public static int Threads(PluginConfiguration cfg) =>
        cfg.CpuThreads > 0 ? cfg.CpuThreads : Math.Max(1, Environment.ProcessorCount / 2);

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

    /// <summary>Client for the remote engine, or null when the built-in engine is used.</summary>
    public EngineClient? CreateEngine(PluginConfiguration cfg) =>
        cfg.UseRemoteEngine ? new(_http.CreateClient("Asubz"), cfg.EngineUrl, cfg.EngineApiKey, _log) : null;

    /// <param name="engine">Remote engine client, or null for the built-in engine.</param>
    /// <returns>true when subtitles were written. Throws on failure (recorded in <see cref="Failures"/>).</returns>
    public async Task<bool> ProcessAsync(BaseItem item, EngineClient? engine, IProgress<double>? progress, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Asubz is not initialised");
        if (!IsCandidate(item) || Failures.ShouldSkip(item.Path)) return false;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var streams = _sources.GetMediaStreams(item.Id);
            var missing = Missing(streams, item.Path, cfg);   // re-check inside the gate: the other worker may have done it
            if (missing.Count == 0) return false;

            // external audio files have their own index space; only streams inside the media file can be mapped
            var audio = StreamPicker.Pick(streams.Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal).Select(s =>
                new AudioCandidate(s.Index, s.Language, s.Channels ?? 2, s.IsDefault, s.Title, false)));
            if (audio is null) throw new InvalidOperationException("no audio stream");

            string? tmp = null;
            try
            {
                progress?.Report(0);
                var srts = engine is null
                    ? await BuiltInAsync(item, audio, cfg, missing, f => tmp = f, progress, ct).ConfigureAwait(false)
                    : await RemoteAsync(item, audio, engine, cfg, missing, f => tmp = f, progress, ct).ConfigureAwait(false);

                foreach (var lang in missing)
                {
                    if (!srts.TryGetValue(lang, out var srt)) continue;
                    var dest = SubtitleNaming.PathFor(item.Path, lang, cfg.TagGeneratedFiles);
                    await File.WriteAllTextAsync(dest + ".tmp", srt, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
                    File.Move(dest + ".tmp", dest, overwrite: false);   // never replace an existing file
                    _log.LogInformation("Asubz: wrote {Dest}", dest);
                }
                Failures.RecordSuccess(item.Path);
                progress?.Report(100);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (EngineUnavailableException) { throw; }   // engine outage / model download: not this file's fault
            catch (Exception e)
            {
                Failures.RecordFailure(item.Path, e.Message);
                throw;
            }
            finally
            {
                if (tmp is not null && File.Exists(tmp)) File.Delete(tmp);
                foreach (var l in missing) { var t = SubtitleNaming.PathFor(item.Path, l, cfg.TagGeneratedFiles) + ".tmp"; if (File.Exists(t)) File.Delete(t); }
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<Dictionary<string, string>> BuiltInAsync(BaseItem item, AudioCandidate audio, PluginConfiguration cfg,
        List<string> missing, Action<string> setTmp, IProgress<double>? progress, CancellationToken ct)
    {
        string modelDir;
        try
        {
            if (!Models.IsReady()) _log.LogInformation("Asubz: first run, downloading the speech model ({MB} MB)", ModelStore.TotalBytes / 1048576);
            modelDir = await Models.EnsureParakeetAsync(new Progress<double>(p => progress?.Report(5 * p)), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new EngineUnavailableException($"could not download the speech model: {e.Message}", e);
        }

        var wav = Path.Combine(Path.GetTempPath(), $"asubz-{Guid.NewGuid():N}.wav");
        setTmp(wav);
        _log.LogInformation("Asubz: {Path}: extracting audio stream {Idx} ({Ch} ch)", item.Path, audio.Index, audio.Channels);
        await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, audio.Channels, wav, ct).ConfigureAwait(false);
        var pcm = Wav.ReadMono16k(wav);
        File.Delete(wav);
        progress?.Report(10);

        var threads = Threads(cfg);
        var started = DateTime.UtcNow;
        var cues = await Task.Run(() =>
        {
            LocalTranscriber tr;
            try { tr = new LocalTranscriber(modelDir, threads); }
            catch (Exception e) when (e is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new EngineUnavailableException($"the built-in speech engine cannot run on this platform ({Local.NativeLoader.Rid()}): {e.Message}", e);
            }
            using (tr) return tr.Transcribe(pcm, new Progress<double>(p => progress?.Report(10 + 85 * p)), ct);
        }, ct).ConfigureAwait(false);
        _log.LogInformation("Asubz: {Path}: {Cues} English cues in {Sec:F0} s ({Threads} threads)", item.Path, cues.Count, (DateTime.UtcNow - started).TotalSeconds, threads);

        var srts = new Dictionary<string, string>();
        if (missing.Contains("en")) srts["en"] = Srt.Write(cues);
        return srts;
    }

    private async Task<Dictionary<string, string>> RemoteAsync(BaseItem item, AudioCandidate audio, EngineClient engine, PluginConfiguration cfg,
        List<string> missing, Action<string> setTmp, IProgress<double>? progress, CancellationToken ct)
    {
        var flac = Path.Combine(Path.GetTempPath(), $"asubz-{Guid.NewGuid():N}.flac");
        setTmp(flac);
        _log.LogInformation("Asubz: {Path}: extracting audio stream {Idx} ({Ch} ch)", item.Path, audio.Index, audio.Channels);
        await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, audio.Channels, flac, ct).ConfigureAwait(false);
        progress?.Report(5);

        // The engine always produces English first; sv/es are translated from it.
        var id = await engine.SubmitAsync(flac, missing.Where(l => l != "en"), ct).ConfigureAwait(false);
        File.Delete(flac);
        var st = await engine.WaitAsync(id, TimeSpan.FromMinutes(Math.Max(5, cfg.JobTimeoutMinutes)),
            s => progress?.Report(5 + 90 * s.Progress), ct).ConfigureAwait(false);
        _log.LogInformation("Asubz: {Path}: engine finished (spoken language {Lang})", item.Path, st.Language);

        var srts = new Dictionary<string, string>();
        foreach (var lang in missing) srts[lang] = await engine.GetSrtAsync(id, lang, ct).ConfigureAwait(false);
        await engine.DeleteAsync(id).ConfigureAwait(false);
        return srts;
    }
}
