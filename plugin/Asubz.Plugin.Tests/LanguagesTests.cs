using Xunit;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;

namespace Asubz.Plugin.Tests;

/// <summary>Run 117: more target languages.</summary>
public class LanguagesTests
{
    [Theory]
    [InlineData("nor", "no")] [InlineData("nob", "no")] [InlineData("Norwegian", "no")] [InlineData("dan", "da")] [InlineData("fin", "fi")]
    [InlineData("ger", "de")] [InlineData("deu", "de")] [InlineData("fre", "fr")] [InlineData("fra", "fr")] [InlineData("dut", "nl")]
    [InlineData("ita", "it")] [InlineData("de-AT", "de")] [InlineData("fr-CA", "fr")] [InlineData("swe", "sv")] [InlineData("spa", "es")]
    [InlineData("por", null)] [InlineData("jpn", null)]
    public void Jellyfin_codes_map_to_our_languages(string code, string? expected) => Assert.Equal(expected, SubtitleNaming.Normalize(code));

    [Theory]
    [InlineData("Film (2020).de.srt", "de")] [InlineData("Film (2020).no.forced.srt", "no")] [InlineData("Film (2020).it.srt", "it")]
    [InlineData("Stephen.King.It.srt", null)] [InlineData("No.srt", null)] [InlineData("Film (2020).pt-BR.srt", null)]
    public void Language_tags_in_file_names(string file, string? expected) => Assert.Equal(expected, SubtitleNaming.FromFileName("/m/" + file, "/m/Film (2020).mkv"));

    [Fact]
    public void Picked_languages_are_wanted_in_a_fixed_order()
    {
        var cfg = new PluginConfiguration { GenerateSpanish = false, MoreLanguages = new[] { "it", "NO", "xx", "de" } };
        Assert.Equal(new[] { "en", "sv", "no", "de", "it" }, SubtitleGenerator.WantedLanguages(cfg));
        Assert.Equal(new[] { "en", "sv", "es" }, SubtitleGenerator.WantedLanguages(new PluginConfiguration { MoreLanguages = null! }));
    }

    [Fact]
    public void Every_language_has_a_pinned_model()
    {
        foreach (var l in Languages.All.Skip(1))
        {
            var m = ModelStore.Translation(l.Code);
            Assert.Contains("/resolve/", m.BaseUrl);
            Assert.All(m.Files, f => Assert.Matches("^[0-9a-f]{64}$", f.Sha256));
            Assert.Contains(m.Files, f => f.Name == "encoder_model_int8.onnx");
            Assert.Contains(m.Files, f => f.Name == "decoder_model_merged_int8.onnx");
        }
        Assert.Equal("nob", ModelStore.TranslationToken("no"));
        Assert.Null(ModelStore.TranslationToken("de"));
        Assert.Equal(Languages.All.Length - 1, Languages.All.Skip(1).Select(l => ModelStore.Translation(l.Code).Key).Distinct().Count());
    }

    [Fact]
    public void The_settings_page_offers_every_more_language()
    {
        var html = File.ReadAllText(Path.GetFullPath("../../../../Asubz.Plugin/Configuration/config.html"));
        foreach (var l in Languages.More) Assert.Contains($"data-lang=\"{l.Code}\"", html);
    }

    /// <summary>Each new model, loaded the way the plugin stores it, translates a line into the right language.</summary>
    [EnvFact("ASUBZ_MODELS_BENCH")]
    public void Each_new_model_translates()
    {
        var root = Environment.GetEnvironmentVariable("ASUBZ_MODELS_BENCH")!;
        var expect = new Dictionary<string, (string Dir, string Word)>
        {
            ["de"] = ("opus-de", "Haus"), ["fr"] = ("opus-fr", "maison"), ["da"] = ("opus-da", "hus"), ["fi"] = ("opus-fi", "talo"),
            ["nl"] = ("opus-nl", "huis"), ["it"] = ("opus-it", "casa"), ["no"] = ("tcbig-gmq", "hus"),
        };
        foreach (var (lang, (dir, word)) in expect)
        {
            using var mt = new OpusMt(Path.Combine(root, dir), 4, ModelStore.TranslationToken(lang));
            var t = mt.Translate("My house is very old.");
            Assert.Contains(word, t, StringComparison.OrdinalIgnoreCase);
        }
        using var nb = new OpusMt(Path.Combine(root, "tcbig-gmq"), 4, "nob");
        using var da = new OpusMt(Path.Combine(root, "tcbig-gmq"), 4, "dan");
        Assert.NotEqual(nb.Translate("I don't know what you want from me."), da.Translate("I don't know what you want from me."));
        Assert.Throws<InvalidDataException>(() => new OpusMt(Path.Combine(root, "opus-de"), 1, "nob"));
    }
}

/// <summary>Run 119: speech in other languages.</summary>
public class SpokenTests
{
    [Theory]
    [InlineData("swe", "sv")] [InlineData("sv-SE", "sv")] [InlineData("Swedish", "sv")] [InlineData("ger", "de")] [InlineData("rus", "ru")]
    [InlineData("cze", "cs")] [InlineData("eng", null)] [InlineData("jpn", null)] [InlineData("und", null)] [InlineData(null, null)] [InlineData("nor", null)]
    public void Audio_tags_map_to_spoken_languages(string? tag, string? code) => Assert.Equal(code, Spoken.Find(tag)?.Code);

    [Fact]
    public void Untagged_audio_goes_by_the_release_name()
    {
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Path = "/m/Film.2020.SWEDiSH.1080p.WEB.mkv" };
        Assert.Equal("Swedish", StreamPicker.ReleaseLanguage("/m/Film.2020.SWEDiSH.1080p.WEB.mkv"));
        Assert.Equal("Finnish", StreamPicker.ReleaseLanguage("/m/Film.2020.FiNNiSH.1080p.WEB.mkv"));
        Assert.Null(StreamPicker.ReleaseLanguage("/m/The.Swedish.Connection.2020.1080p.mkv"));
        Assert.Equal("sv", SubtitleGenerator.SpokenLanguage(item, new AudioCandidate(1, null, 2, true, null, false))?.Code);
        Assert.Equal("de", SubtitleGenerator.SpokenLanguage(item, new AudioCandidate(1, "deu", 2, true, null, false))?.Code);
    }

    [Fact]
    public void Every_spoken_language_has_a_pinned_model_into_english()
    {
        Assert.All(Spoken.All, l =>
        {
            Assert.Contains($"opus-mt-{l.Code}-en/resolve/", l.ToEnglish.BaseUrl);
            Assert.All(l.ToEnglish.Files, f => Assert.Matches("^[0-9a-f]{64}$", f.Sha256));
        });
        Assert.Equal(Spoken.All.Length, Spoken.All.Select(l => l.ToEnglish.Key).Distinct().Count());
        Assert.Contains("/resolve/", ModelStore.ParakeetV3.BaseUrl);
    }
}

public class OtherLanguageSkipTests
{
    [Fact]
    public void Turning_other_languages_on_lifts_the_old_skips_only()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var state = Path.Combine(dir, "state");
        var sv = Path.Combine(dir, "Svensk.mkv"); File.WriteAllText(sv, "x");
        var ja = Path.Combine(dir, "Anime.mkv"); File.WriteAllText(ja, "y");
        var f = new FailureStore(state, "0.6.0.0");
        f.RecordPermanent(sv, "audio is in 'swe'; the built-in engine only transcribes English (the GPU engine handles other languages)");
        f.RecordPermanent(ja, "audio is in 'jpn'; the built-in engine doesn't transcribe this language (the GPU engine handles every language)");
        Assert.True(f.ShouldSkip(sv));
        Assert.False(f.ShouldSkip(sv, otherLanguages: true));
        Assert.True(f.ShouldSkip(ja, otherLanguages: true));
        Assert.False(f.ShouldSkip(ja, remoteEngine: true));   // built-in only: the GPU engine takes it
        Assert.True(FailureStore.BuiltInOnly("audio is in 'jpn'; the built-in engine doesn't transcribe this language (the GPU engine handles every language)"));
    }
}

public class RequestedLanguageTests
{
    [Theory]
    [InlineData("nb", "nob", "no")] [InlineData("no", "nor", "no")] [InlineData(null, "nob", "no")] [InlineData("sv", "swe", "sv")]
    [InlineData("de", "ger", "de")] [InlineData("pt", "por", "pt")] [InlineData(null, null, null)]
    public void Jellyfin_language_requests_map_to_our_codes(string? two, string? three, string? expected) =>
        Assert.Equal(expected, Asubz.Plugin.Providers.AsubzSubtitleProvider.RequestedLanguage(two, three));
}

public class UpperCaseTagTests
{
    [Theory]
    [InlineData("/m/Film.DE.srt", "/m/Film.mkv", "de")]
    [InlineData("/m/Film.NO.forced.srt", "/m/Film.mkv", "no")]
    [InlineData("/m/Film.It.srt", "/m/Film.mkv", "it")]
    [InlineData("/m/Stephen.King.It.srt", "/m/Other.mkv", null)]
    [InlineData("/m/Stephen.King.It.srt", "/m/Stephen.King.It.mkv", null)]
    [InlineData("/m/Stephen.King.It.it.srt", "/m/Stephen.King.It.mkv", "it")]
    [InlineData("/m/It.Follows.No.srt", "/m/It.mkv", null)]
    [InlineData("/m/It.NO.srt", "/m/It.mkv", "no")]
    public void Upper_case_tags_after_the_video_name_are_languages(string sub, string media, string? expected) =>
        Assert.Equal(expected, Asubz.Plugin.Services.SubtitleNaming.FromFileName(sub, media));
}

public class EnglishShareTests
{
    private static List<Asubz.Plugin.Local.Word> Ws(string text, int times) =>
        Enumerable.Repeat(text.Split(' '), times).SelectMany(x => x).Select((t, i) => new Asubz.Plugin.Local.Word(i, i + 0.5, t)).ToList();

    [Fact]
    public void English_speech_is_told_from_swedish_and_german()
    {
        Assert.InRange(Asubz.Plugin.Local.LanguageCheck.EnglishShare(Ws("I don't know what you want from me, but it's not here.", 20))!.Value, 0.3, 1);
        Assert.InRange(Asubz.Plugin.Local.LanguageCheck.EnglishShare(Ws("Jag vet inte vad du vill, men det är inte här i dag.", 20))!.Value, 0, 0.05);
        Assert.InRange(Asubz.Plugin.Local.LanguageCheck.EnglishShare(Ws("Ich weiß nicht, was du willst, aber es ist nicht hier.", 20))!.Value, 0, 0.05);
        Assert.Null(Asubz.Plugin.Local.LanguageCheck.EnglishShare(Ws("Hello there.", 3)));
    }
}

public class ModelCacheDropTests
{
    private sealed class M : IDisposable { public bool Gone; public void Dispose() => Gone = true; }

    [Fact]
    public void Drop_releases_one_kind_only()
    {
        using var c = new Asubz.Plugin.Local.ModelCache(TimeSpan.FromMinutes(2));
        var a = c.Get("mt-sv", "k", () => new M()); var b = c.Get("mt-de", "k", () => new M());
        c.Drop("mt-de"); c.Drop("mt-xx");
        Assert.True(b.Gone); Assert.False(a.Gone); Assert.Equal(1, c.Count);
    }
}

public class RefusedLanguageCheckTests
{
    [Fact]
    public void A_file_the_engine_cannot_make_now_is_not_removed_for_remaking()
    {
        var url = $"http://old-{Guid.NewGuid():N}.test:8765";
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = url, MoreLanguages = new[] { "de" } };
        Assert.True(Asubz.Plugin.Services.SubtitleCheck.WouldBeRemade("de", cfg, true, true, false));
        Asubz.Plugin.Services.EngineClient.Remember(url, new[] { "de" });
        Assert.False(Asubz.Plugin.Services.SubtitleCheck.WouldBeRemade("de", cfg, true, true, false));
        Assert.True(Asubz.Plugin.Services.SubtitleCheck.WouldBeRemade("sv", cfg, true, true, false));
        cfg.UseRemoteEngine = false;                                                  // the built-in engine makes German
        Assert.True(Asubz.Plugin.Services.SubtitleCheck.WouldBeRemade("de", cfg, true, true, false));
    }
}

public class SyncSamplesTests
{
    /// <summary>Run 132: the timing check's speech detector runs on the low-priority worker; the samples still come.</summary>
    [FfmpegFact]
    public async Task Samples_are_read_and_scored()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-sync").FullName;
        var video = Path.Combine(dir, "tone.mka");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg",
                   $"-v error -y -f lavfi -i sine=frequency=440:duration=300 -c:a flac \"{video}\"") { UseShellExecute = false })!)
            await p.WaitForExitAsync();
        var asm = typeof(Asubz.Plugin.Local.SileroVad).Assembly;
        using var ms = new MemoryStream();
        asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(n => n.EndsWith(".silero_vad_v6.onnx")))!.CopyTo(ms);
        using var vad = new Asubz.Plugin.Local.SileroVad(ms.ToArray());
        var s = await Asubz.Plugin.Services.SubtitleSync.SamplesAsync("ffmpeg", dir, video, 0, 1, 300, vad, CancellationToken.None, count: 2, length: 30);
        Assert.Equal(2, s.Count);
        Assert.All(s, x => Assert.InRange(x.Probs.Length, 900, 960));   // 30 s in 32 ms windows
        Assert.Empty(Directory.GetFiles(dir, "asubz-sync-*.wav"));
    }
}

public class UnusedModelTests
{
    [Fact]
    public void Only_model_folders_the_settings_do_not_use_are_removed()
    {
        var root = Path.Combine(Directory.CreateTempSubdirectory("asubz-models").FullName, "models");
        var store = new Asubz.Plugin.Local.ModelStore(root, new HttpClient(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        void Put(Asubz.Plugin.Local.ModelStore.ModelSet set, int bytes)
        {
            Directory.CreateDirectory(store.DirOf(set));
            File.WriteAllBytes(Path.Combine(store.DirOf(set), "x.onnx"), new byte[bytes]);
        }
        Put(Asubz.Plugin.Local.ModelStore.Parakeet, 1000);
        Put(Asubz.Plugin.Local.ModelStore.OpusEnSv, 500);
        Put(Asubz.Plugin.Local.CohereModel.Files, 3000);            // tried once, switched back
        Put(Asubz.Plugin.Local.ModelStore.OpusEnDe, 400);           // German unticked
        Directory.CreateDirectory(Path.Combine(root, "left-over")); // an old folder
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { SpeechModel = "parakeet", GenerateSpanish = false, SpeakerDashes = false, TranscribeOtherLanguages = false };
        var keep = Asubz.Plugin.Services.SubtitleGenerator.NeededModels(cfg);
        Assert.Equal(4900, store.OnDisk().Sum(d => d.Bytes));
        Assert.Equal(3400, store.RemoveExcept(keep));
        Assert.Equal(new[] { Asubz.Plugin.Local.ModelStore.Parakeet.Key, Asubz.Plugin.Local.ModelStore.OpusEnSv.Key }.OrderBy(k => k),
            store.OnDisk().Select(d => d.Key).OrderBy(k => k));
        Assert.True(File.Exists(Path.Combine(store.DirOf(Asubz.Plugin.Local.ModelStore.Parakeet), "x.onnx")));
    }

    [Fact]
    public void Settings_that_fetch_models_later_keep_them()
    {
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { SpeechModel = "cohere", MoreLanguages = new[] { "de" } };
        var keep = Asubz.Plugin.Services.SubtitleGenerator.NeededModels(cfg);
        Assert.Contains(Asubz.Plugin.Local.CohereModel.Files, keep);
        Assert.DoesNotContain(Asubz.Plugin.Local.ModelStore.Parakeet, keep);
        Assert.Contains(Asubz.Plugin.Local.ModelStore.OpusEnDe, keep);
        Assert.Contains(Asubz.Plugin.Local.ModelStore.ParakeetV3, keep);
        Assert.Contains(Asubz.Plugin.Local.ModelStore.OpusSvEn, keep);
        Assert.Contains(Asubz.Plugin.Local.ModelStore.Speaker, keep);
        Assert.Contains(Asubz.Plugin.Local.ModelStore.ScreenText, keep);
    }
}

public class AutoSpeechModelTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Automatic_picks_cohere_on_servers_with_8_gb_or_more()
    {
        Assert.False(Asubz.Plugin.Services.SubtitleGenerator.AutoPicksCohere(4 * GB));
        Assert.False(Asubz.Plugin.Services.SubtitleGenerator.AutoPicksCohere(null));       // can't tell: the lighter one
        Assert.True(Asubz.Plugin.Services.SubtitleGenerator.AutoPicksCohere(8 * GB - 300L * 1024 * 1024));   // "8 GB" as reported
        Assert.True(Asubz.Plugin.Services.SubtitleGenerator.AutoPicksCohere(16 * GB));
        Assert.Equal("auto", new Asubz.Plugin.Configuration.PluginConfiguration().SpeechModel);
    }

    [Fact]
    public void A_video_gets_parakeet_when_memory_or_disk_is_short()
    {
        var hour = 3600L * 16000;
        Assert.Null(Asubz.Plugin.Services.SubtitleGenerator.AutoFallback(6 * GB, hour, null));
        Assert.Contains("memory", Asubz.Plugin.Services.SubtitleGenerator.AutoFallback(2 * GB, hour, null));
        Assert.Contains("disk", Asubz.Plugin.Services.SubtitleGenerator.AutoFallback(6 * GB, hour, "not enough disk space"));
        Assert.Null(Asubz.Plugin.Services.SubtitleGenerator.AutoFallback(null, hour, null));   // can't tell: try, the later check stops it
    }

    [Fact]
    public void Explicit_choices_are_kept_and_automatic_keeps_parakeet_as_fallback()
    {
        Assert.False(Asubz.Plugin.Services.SubtitleGenerator.UsesCohere(new Asubz.Plugin.Configuration.PluginConfiguration { SpeechModel = "parakeet" }));
        Assert.True(Asubz.Plugin.Services.SubtitleGenerator.UsesCohere(new Asubz.Plugin.Configuration.PluginConfiguration { SpeechModel = "cohere" }));
        var auto = Asubz.Plugin.Services.SubtitleGenerator.NeededModels(new Asubz.Plugin.Configuration.PluginConfiguration());
        Assert.Contains(Asubz.Plugin.Local.ModelStore.Parakeet, auto);
    }
}

public class OlderSettingsTests
{
    [Fact]
    public void Settings_saved_before_the_speech_model_setting_keep_parakeet()
    {
        const string old = "<?xml version=\"1.0\"?>\n<PluginConfiguration xmlns:xsi=\"x\">\n  <UseRemoteEngine>false</UseRemoteEngine>\n</PluginConfiguration>";
        Assert.True(Asubz.Plugin.Plugin.LacksSpeechModel(old));
        Assert.False(Asubz.Plugin.Plugin.LacksSpeechModel(old.Replace("</PluginConfiguration>", "  <SpeechModel>auto</SpeechModel>\n</PluginConfiguration>")));
        Assert.False(Asubz.Plugin.Plugin.LacksSpeechModel(old.Replace("</PluginConfiguration>", "  <SpeechModel />\n</PluginConfiguration>")));
        Assert.False(Asubz.Plugin.Plugin.LacksSpeechModel(""));   // not a settings file: leave it
    }
}

public class AutoSpeechLoadedModelTests
{
    private const long MB = 1024L * 1024;

    [Fact]
    public void A_loaded_speech_model_does_not_count_against_cohere()
    {
        const string c = "/m/cohere", p = "/m/parakeet";
        Assert.Null(Asubz.Plugin.Services.SubtitleGenerator.FreeForCohere(1500 * MB, c + "|6", c, p));   // already loaded: no memory reason
        Assert.Equal(2800 * MB, Asubz.Plugin.Services.SubtitleGenerator.FreeForCohere(1500 * MB, p + "|6", c, p));
        Assert.Equal(1500 * MB, Asubz.Plugin.Services.SubtitleGenerator.FreeForCohere(1500 * MB, null, c, p));
        Assert.Equal(1500 * MB, Asubz.Plugin.Services.SubtitleGenerator.FreeForCohere(1500 * MB, "/m/parakeet-v3|6", c, p));
        Assert.Null(Asubz.Plugin.Services.SubtitleGenerator.AutoFallback(
            Asubz.Plugin.Services.SubtitleGenerator.FreeForCohere(1500 * MB, c + "|6", c, p), 2700L * 16000, null));
    }
}

public class GeneratedStampTests
{
    private static (Asubz.Plugin.Services.GeneratedStore Store, string Media, string Sub, string Dir) Make()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-stamp").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "video");
        var sub = Path.Combine(dir, "Film.en.asubz.srt");
        const string text = "1\n00:00:01,000 --> 00:00:02,000\nHello there.\n";
        File.WriteAllText(sub, text);
        var store = new Asubz.Plugin.Services.GeneratedStore(Path.Combine(dir, "data"));
        store.Record(sub, media, "en", text);
        return (store, media, sub, dir);
    }

    [Fact]
    public void Listing_trusts_an_unchanged_stamp_but_deleting_reads_the_file()
    {
        var (store, _, sub, dir) = Make();
        try
        {
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Current, store.Check(sub));
            // same length, same modification time, different content: only a full read can tell
            var t = File.GetLastWriteTimeUtc(sub);
            File.WriteAllText(sub, File.ReadAllText(sub).Replace("Hello", "Jello"));
            File.SetLastWriteTimeUtc(sub, t);
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Current, store.Check(sub));             // listing: not read
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Edited, store.Check(sub, verify: true)); // before deleting
            Assert.False(store.RemoveForRemake(sub));
            Assert.True(File.Exists(sub));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_edit_that_changes_the_stamp_is_seen_when_listing()
    {
        var (store, _, sub, dir) = Make();
        try
        {
            File.AppendAllText(sub, "\n2\n00:00:03,000 --> 00:00:04,000\nMine.\n");
            File.SetLastWriteTimeUtc(sub, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Edited, store.Check(sub));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Entries_from_before_the_stamp_are_read_once_then_trusted()
    {
        var (store, media, sub, dir) = Make();
        try
        {
            var e = store.Snapshot()[sub]; e.SubSize = 0; e.SubMTimeTicks = 0;   // as an entry written by 0.6.1.0
            store.Record(Path.Combine(dir, "other.srt"), media, "sv", "x");      // saves the store with the zeroed stamp
            Assert.Equal(0, new Asubz.Plugin.Services.GeneratedStore(Path.Combine(dir, "data")).Snapshot()[sub].SubSize);
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Current, store.Check(sub));
            Assert.True(store.Snapshot()[sub].SubSize > 0);
            store.SaveLearned();   // survives a restart (run 148)
            Assert.True(new Asubz.Plugin.Services.GeneratedStore(Path.Combine(dir, "data")).Snapshot()[sub].SubSize > 0);
            // a replaced video still makes it stale
            File.WriteAllText(media, "a different release"); File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(2));
            Assert.Equal(Asubz.Plugin.Services.GeneratedStore.State.Stale, store.Check(sub));
            Assert.True(store.RemoveStale(sub));
        }
        finally { Directory.Delete(dir, true); }
    }
}
