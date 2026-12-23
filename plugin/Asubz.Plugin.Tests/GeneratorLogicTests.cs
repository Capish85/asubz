using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

public class MissingLanguageTests
{
    private static MediaStream Sub(string? lang, bool forced = false) => new() { Type = MediaStreamType.Subtitle, Language = lang, IsForced = forced };

    [Fact]
    public void Forced_and_untagged_tracks_do_not_count_as_having_the_language()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "");
        var cfg = new PluginConfiguration { UseRemoteEngine = true };
        var missing = SubtitleGenerator.Missing(new[] { Sub("eng", forced: true), Sub(null), Sub("swe") }, media, cfg);
        Assert.Equal(new[] { "en", "es" }, missing);
    }

    [Fact]
    public void A_track_forced_only_by_its_title_does_not_count_either()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "");
        var cfg = new PluginConfiguration { UseRemoteEngine = true };
        var streams = new[]
        {
            Sub("eng"),
            new MediaStream { Type = MediaStreamType.Subtitle, Language = "swe", Title = "Swedish (Forced)" },
            new MediaStream { Type = MediaStreamType.Subtitle, Language = "spa", Title = "Spanish" },
        };
        Assert.Equal(new[] { "sv" }, SubtitleGenerator.Missing(streams, media, cfg));
    }

    [Fact]
    public void An_es_MX_file_counts_as_Spanish_though_Jellyfin_gives_it_no_language()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Futurama - S01E02 - The Series Has Landed WEBDL-1080p.mkv"); File.WriteAllText(media, "");
        MediaStream Ext(string? lang, string suffix, string? title = null) => new()
            { Type = MediaStreamType.Subtitle, Language = lang, IsExternal = true, Title = title, Path = Path.ChangeExtension(media, suffix + ".srt") };
        // as Jellyfin stored them on the server: es-MX has no language, only the title "es-MX"
        var streams = new[] { Ext("eng", "en"), Ext(null, "es-MX", "es-MX"), Ext("swe", "sv") };
        Assert.Empty(SubtitleGenerator.Missing(streams, media, new PluginConfiguration()));
        // "es-MX.hi.srt" (hearing impaired): Jellyfin stores it as Hindi
        var hi = new[] { Ext("eng", "en"), Ext("hin", "es-MX.hi", "es-MX"), Ext("swe", "sv") };
        Assert.Empty(SubtitleGenerator.Missing(hi, media, new PluginConfiguration()));
        // a real Hindi file stays Hindi
        Assert.Equal(new[] { "es" }, SubtitleGenerator.Missing(new[] { Ext("eng", "en"), Ext("hin", "hi"), Ext("swe", "sv") }, media, new PluginConfiguration()));

        Assert.Equal("es", SubtitleNaming.FromFileName(Path.Combine(dir, "Film.es-419.forced.srt"), Path.Combine(dir, "Film.mkv")));
        Assert.Equal("sv", SubtitleNaming.FromFileName(Path.Combine(dir, "Film.hi.sv_SE.srt"), Path.Combine(dir, "Film.mkv")));
        Assert.Null(SubtitleNaming.FromFileName(Path.Combine(dir, "Film.fr-CA.srt"), Path.Combine(dir, "Film.mkv")));
        // names that don't start with the video's (run 63): the tag after the title wins, not a title word
        Assert.Equal("sv", SubtitleNaming.FromFileName(Path.Combine(dir, "English.Teacher.S01E01.swe.srt"), Path.Combine(dir, "English Teacher - S01E01.mkv")));
        Assert.Null(SubtitleNaming.FromFileName(Path.Combine(dir, "English.Teacher.S01E01.fr.srt"), Path.Combine(dir, "English Teacher - S01E01.mkv")));
        Assert.Equal("en", SubtitleNaming.FromFileName(Path.Combine(dir, "Other Name.en.sdh.forced.srt"), Path.Combine(dir, "Film.mkv")));
        // an untagged file whose video name contains a language word: only the part after the video's name counts
        Assert.Null(SubtitleNaming.FromFileName(Path.Combine(dir, "The English Patient.srt"), Path.Combine(dir, "The English Patient.mkv")));
    }

    [Fact]
    public void Built_in_engine_asks_for_all_three_languages()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "");
        Assert.Equal(new[] { "en", "sv", "es" }, SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, new PluginConfiguration()));
        Assert.Equal(new[] { "sv", "es" }, SubtitleGenerator.Missing(new[] { Sub("eng") }, media, new PluginConfiguration()));
    }

    [Fact]
    public void Own_unindexed_output_counts_and_disabled_languages_are_ignored()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "");
        File.WriteAllText(Path.Combine(dir, "Film.en.asubz.srt"), "1");
        var cfg = new PluginConfiguration { UseRemoteEngine = true, GenerateSpanish = false };
        Assert.Equal(new[] { "sv" }, SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, cfg));
    }
}

public class FailureStoreTests
{
    [Fact]
    public void Skips_after_three_failures_until_the_file_changes()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "Broken.mkv"); File.WriteAllText(media, "x");
        var store = new FailureStore(Path.Combine(dir, "state"));
        for (var i = 0; i < FailureStore.MaxAttempts - 1; i++) store.RecordFailure(media, "boom");
        Assert.False(store.ShouldSkip(media));
        store.RecordFailure(media, "boom");
        Assert.True(store.ShouldSkip(media));
        Assert.True(new FailureStore(Path.Combine(dir, "state")).ShouldSkip(media));   // persisted

        File.WriteAllText(media, "replaced with a good copy");
        Assert.False(store.ShouldSkip(media));
    }

    [Fact]
    public void Success_clears_and_corrupt_state_is_tolerated()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "A.mkv"); File.WriteAllText(media, "x");
        var state = Path.Combine(dir, "state"); Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "failures.json"), "{not json");
        var store = new FailureStore(state);
        for (var i = 0; i < 5; i++) store.RecordFailure(media, new string('e', 2000));
        Assert.True(store.ShouldSkip(media));
        Assert.True(store.Snapshot()[media].LastError.Length <= 500);
        store.RecordSuccess(media);
        Assert.False(store.ShouldSkip(media));
    }
}

public class AutoProcessorTests
{
    [Fact]
    public void File_must_be_unchanged_for_the_settle_time()
    {
        var f = new FileInfo(Path.GetTempFileName());
        Assert.False(AutoProcessor.IsSettled(f, DateTime.UtcNow));
        Assert.True(AutoProcessor.IsSettled(f, DateTime.UtcNow + AutoProcessor.Settle + TimeSpan.FromSeconds(1)));
        Assert.False(AutoProcessor.IsSettled(new FileInfo(Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid())), DateTime.UtcNow));
    }
}

public class IncompleteFileTests
{
    private static long Ticks(double seconds) => TimeSpan.FromSeconds(seconds).Ticks;

    [Fact]
    public void A_partly_downloaded_video_is_recognised()
    {
        // the server's Naruto 093: 23:36 in the header, 54 s of audio in the file
        Assert.Equal("the file looks incomplete: 0:54 of audio in a 0:23:36 video", SubtitleGenerator.Incomplete(54.5, Ticks(1416.5)));
    }

    [Fact]
    public void Complete_videos_and_unknown_lengths_pass()
    {
        Assert.Null(SubtitleGenerator.Incomplete(1410, Ticks(1416.5)));   // audio a little shorter than the video
        Assert.Null(SubtitleGenerator.Incomplete(40, Ticks(150)));        // short clip: under two minutes missing
        Assert.Null(SubtitleGenerator.Incomplete(700, Ticks(1400)));      // half is the limit
        Assert.Null(SubtitleGenerator.Incomplete(54, null));
        Assert.Null(SubtitleGenerator.Incomplete(54, 0));
    }
}

/// <summary>Run 70: videos skipped only because the built-in engine can't do them are offered to the GPU engine.</summary>
public class BuiltInOnlySkipTests
{
    [Fact]
    public void A_not_english_skip_does_not_apply_to_the_separate_engine()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-skip").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "x");
        var other = Path.Combine(dir, "Other.mkv"); File.WriteAllText(other, "y");
        var store = new FailureStore(Path.Combine(dir, "data"));
        store.RecordPermanent(media, "audio is in 'dan'; the built-in engine only transcribes English (the GPU engine handles other languages)");
        store.RecordPermanent(other, "no speech found");

        Assert.True(store.ShouldSkip(media));
        Assert.False(store.ShouldSkip(media, remoteEngine: true));
        Assert.True(store.ShouldSkip(media));   // kept: back on the built-in engine it is skipped again
        Assert.True(store.ShouldSkip(other, remoteEngine: true));   // reasons that hold for any engine still skip

        store.RecordFailure(media, "engine said: CUDA out of memory");   // the GPU engine tried and failed for real
        Assert.True(store.ShouldSkip(media, remoteEngine: true));
    }
}
