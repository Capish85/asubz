using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using Asubz.Plugin.Local;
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
        MediaStream Ext(string? lang, string suffix, string? title = null)
        {
            var p = Path.ChangeExtension(media, suffix + ".srt"); File.WriteAllText(p, "");   // listed files exist (run 192)
            return new() { Type = MediaStreamType.Subtitle, Language = lang, IsExternal = true, Title = title, Path = p };
        }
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
        Assert.Null(SubtitleNaming.FromFileName(Path.Combine(dir, "Film.pt-BR.srt"), Path.Combine(dir, "Film.mkv")));
        // names that don't start with the video's (run 63): the tag after the title wins, not a title word
        Assert.Equal("sv", SubtitleNaming.FromFileName(Path.Combine(dir, "English.Teacher.S01E01.swe.srt"), Path.Combine(dir, "English Teacher - S01E01.mkv")));
        Assert.Null(SubtitleNaming.FromFileName(Path.Combine(dir, "English.Teacher.S01E01.pt.srt"), Path.Combine(dir, "English Teacher - S01E01.mkv")));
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
    public void A_failed_video_is_tried_once_more_after_an_update_but_a_permanent_skip_is_not()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var state = Path.Combine(dir, "state");
        var broken = Path.Combine(dir, "Broken.mkv"); File.WriteAllText(broken, "x");
        var silent = Path.Combine(dir, "Silent.mkv"); File.WriteAllText(silent, "y");
        var v1 = new FailureStore(state, "0.5.24.0");
        for (var i = 0; i < FailureStore.MaxAttempts; i++) v1.RecordFailure(broken, "ffmpeg failed");
        v1.RecordPermanent(silent, "the speech doesn't sound like English");
        Assert.True(v1.ShouldSkip(broken));

        var v2 = new FailureStore(state, "0.5.25.0");   // after the update
        Assert.False(v2.ShouldSkip(broken));            // one more attempt
        Assert.True(v2.ShouldSkip(silent));             // decided the same way by any version
        v2.RecordFailure(broken, "ffmpeg failed");
        Assert.True(v2.ShouldSkip(broken));             // once per version, not every run
        Assert.True(new FailureStore(state, "0.5.25.0").ShouldSkip(broken));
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

    private static List<Asubz.Plugin.Local.Word> Ws(string text) => text.Split(' ').Select((w, i) => new Asubz.Plugin.Local.Word(i * 0.1, i * 0.1 + 0.08, w)).ToList();

    [Theory]
    [InlineData("No, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no, no,", "No, no, no, no,")]
    [InlineData("Go! Go! Go!", "Go! Go! Go!")]
    [InlineData("I said no, no, no, no.", "I said no, no, no, no.")]
    [InlineData("come on come on come on come on come on come on now", "come on come on come on come on now")]
    public void A_decoder_loop_is_cut_but_real_repetition_kept(string text, string expected)
    {
        // run 83: Parakeet wrote "No," about 30 times in 2.4 s (Scrubs S02E07)
        Assert.Equal(expected, string.Join(' ', Asubz.Plugin.Local.LocalTranscriber.Derepeat(Ws(text)).Select(w => w.Text)));
    }

    [Fact]
    public void The_check_flags_old_and_damaged_files_only()
    {
        var now = new GeneratedStore.Entry { WrittenUtc = DateTime.UtcNow };
        var old = new GeneratedStore.Entry { WrittenUtc = SubtitleCheck.GuardsSinceUtc.AddHours(-7) };
        const string ok = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n\n2\n00:00:03,000 --> 00:00:04,000\nNej, nej, nej, nej, nej, nej.\n";
        Assert.Null(SubtitleCheck.Problem(now, ok));   // a real repetition today's version writes too: not flagged
        Assert.Contains("0.5.8.0", SubtitleCheck.Problem(old, ok));
        Assert.Null(SubtitleCheck.Problem(now, "1\n00:00:01,000 --> 00:00:03,000\nA.\n\n2\n00:00:02,000 --> 00:00:04,000\nB.\n"));   // run 172: a remake writes it the same
        Assert.Contains("no subtitle lines", SubtitleCheck.Problem(now, ""));
        // run 220: the reader sorted the lines first, so this was never found
        Assert.Contains("out of order", SubtitleCheck.Problem(now, "1\n00:00:05,000 --> 00:00:06,000\nB.\n\n2\n00:00:01,000 --> 00:00:02,000\nA.\n"));
        Assert.Null(SubtitleCheck.Problem(now, Asubz.Plugin.Local.Srt.Write(new[] { new Asubz.Plugin.Local.Cue(5, 6, "B."), new Asubz.Plugin.Local.Cue(1, 2, "A.") })));   // what Asubz writes: in order
        Assert.Contains("ends before it starts", SubtitleCheck.Problem(now, "1\n00:00:05,000 --> 00:00:04,000\nB.\n"));
    }

    [Fact]
    public void Remaking_removes_only_our_unchanged_file_and_lets_it_be_made_again()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-check").FullName;
        try
        {
            var media = Path.Combine(dir, "v.mkv"); File.WriteAllText(media, "x");
            var store = new GeneratedStore(Path.Combine(dir, "data"));
            string a = Path.Combine(dir, "v.sv.asubz.srt"), b = Path.Combine(dir, "v.es.asubz.srt");
            File.WriteAllText(a, "sv"); store.Record(a, media, "sv", "sv");
            File.WriteAllText(b, "es"); store.Record(b, media, "es", "es");
            File.WriteAllText(b, "es, edited by hand");
            Assert.True(store.RemoveForRemake(a));
            Assert.False(File.Exists(a));
            Assert.Equal(GeneratedStore.State.Unknown, store.Check(a));   // not "Deleted": it is made again
            Assert.False(store.RemoveForRemake(b));
            Assert.True(File.Exists(b));
            Assert.NotNull(store.Snapshot()[b].Version);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_task_runs_nightly_by_default_and_stops_at_its_hour_limit()
    {
        var t = new Asubz.Plugin.Tasks.GenerateSubtitlesTask(null!, null!, null!, null!, null!);
        var trig = Assert.Single(t.GetDefaultTriggers());
        Assert.Equal(MediaBrowser.Model.Tasks.TaskTriggerInfoType.DailyTrigger, trig.Type);
        Assert.Equal(TimeSpan.FromHours(2).Ticks, trig.TimeOfDayTicks);
        var start = new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc);
        Assert.False(Asubz.Plugin.Tasks.GenerateSubtitlesTask.OverTime(start, 6, start.AddHours(5.9)));
        Assert.True(Asubz.Plugin.Tasks.GenerateSubtitlesTask.OverTime(start, 6, start.AddHours(6)));
        Assert.False(Asubz.Plugin.Tasks.GenerateSubtitlesTask.OverTime(start, 0, start.AddDays(3)));   // 0: no limit
    }

    [Fact]
    public void A_video_is_left_out_only_when_all_its_libraries_are_turned_off()
    {
        Guid tv = Guid.NewGuid(), kids = Guid.NewGuid();
        var off = new[] { tv.ToString() };
        Assert.False(Libraries.Included(new[] { tv }, off));
        Assert.True(Libraries.Included(new[] { tv, kids }, off));   // also in a library that is on
        Assert.True(Libraries.Included(new[] { kids }, off));
        Assert.True(Libraries.Included(Array.Empty<Guid>(), off));   // library unknown: not left out
        Assert.True(Libraries.Included(new[] { tv }, new[] { tv.ToString("N").ToUpperInvariant() }) == false);   // any id format
    }

    [Fact]
    public void A_word_with_no_voice_under_it_is_dropped_only_when_the_model_was_unsure()
    {
        var probs = Enumerable.Repeat(0.9f, 100).Concat(Enumerable.Repeat(0.01f, 100)).ToArray();   // speech, then none
        const double w = 512.0 / 16000;
        var words = new List<Asubz.Plugin.Local.Word>
        {
            new(10 * w, 20 * w, "hello", 1, 0.4),    // speech under it: kept
            new(150 * w, 160 * w, "uh", 1, 0.4),     // no voice, unsure: dropped
            new(170 * w, 180 * w, "yes", 1, 0.95),   // no voice, but sure: kept
        };
        var res = Asubz.Plugin.Local.LocalTranscriber.DropSilent(words, probs, 0.05, 0.5);
        Assert.Equal(new[] { "hello", "yes" }, res.Select(x => x.Text));
    }

    [Fact]
    public void The_next_episode_follows_season_and_episode_order_and_skips_specials()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), sp = Guid.NewGuid();
        var eps = new List<(Guid, int?, int?)> { (c, 2, 1), (sp, 0, 1), (b, 1, 2), (a, 1, 1) };
        Assert.Equal(b, AutoProcessor.Next(eps, a));
        Assert.Equal(c, AutoProcessor.Next(eps, b));   // into the next season
        Assert.Null(AutoProcessor.Next(eps, c));        // the last one
        Assert.Null(AutoProcessor.Next(eps, sp));       // a special has no "next"
    }

    [Fact]
    public void Another_copy_of_the_same_episode_or_a_double_episode_is_not_next()
    {
        Guid e5hd = Guid.NewGuid(), e5uhd = Guid.NewGuid(), e6 = Guid.NewGuid(), e1e2 = Guid.NewGuid(), e2 = Guid.NewGuid(), e3 = Guid.NewGuid();
        var eps = new List<(Guid, int?, int?, int?)>
        {
            (e5hd, 1, 5, null), (e5uhd, 1, 5, null), (e6, 1, 6, null),   // 1080p and 4K copies of S01E05
            (e1e2, 2, 1, 2), (e2, 2, 2, null), (e3, 2, 3, null),         // S02E01-E02 in one file, and a stray E02
        };
        Assert.Equal(e6, AutoProcessor.Next(eps, e5hd));
        Assert.Equal(e6, AutoProcessor.Next(eps, e5uhd));
        Assert.Equal(e3, AutoProcessor.Next(eps, e1e2));
        Assert.Equal(e1e2, AutoProcessor.Next(eps, e6));   // into the next season, whatever the first file holds
    }

    [Fact]
    public void The_webhook_message_reads_as_text_and_carries_the_details()
    {
        var b = System.Text.Json.JsonSerializer.SerializeToElement(Notifier.Body("written", "Scrubs S02E07 · My First Step", @"E:\TV\x.mkv", new[] { "sv", "es" }, null));
        Assert.Equal("Asubz: subtitles ready for Scrubs S02E07 · My First Step (sv, es)", b.GetProperty("content").GetString());
        Assert.Equal(b.GetProperty("content").GetString(), b.GetProperty("text").GetString());
        Assert.Equal("written", b.GetProperty("event").GetString());
        var f = System.Text.Json.JsonSerializer.SerializeToElement(Notifier.Body("failed", "Film (2024)", "p", new[] { "en" }, "ffmpeg failed"));
        Assert.Equal("Asubz: could not make subtitles for Film (2024): ffmpeg failed", f.GetProperty("text").GetString());
    }

    [Fact]
    public void Failure_messages_are_capped_per_hour_with_a_note_on_the_last()
    {
        // run 326: a share that drops mid-run fails every video after it, one message each
        var n = new Notifier(new Moq.Mock<System.Net.Http.IHttpClientFactory>().Object, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var t0 = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc);
        var got = Enumerable.Range(0, 15).Select(i => n.FailedDue(t0.AddMinutes(i))).ToList();
        Assert.Equal(Enumerable.Repeat(Notifier.Due.Send, Notifier.FailedPerHour - 1), got.Take(Notifier.FailedPerHour - 1));
        Assert.Equal(Notifier.Due.Last, got[Notifier.FailedPerHour - 1]);
        Assert.All(got.Skip(Notifier.FailedPerHour), d => Assert.Equal(Notifier.Due.Hold, d));
        Assert.Equal(Notifier.Due.Send, n.FailedDue(t0.AddMinutes(61)));   // the first has left the hour
    }

    [Fact]
    public void A_stop_is_told_once_per_reason_and_messages_fit_discord_without_pinging()
    {
        var s = System.Text.Json.JsonSerializer.SerializeToElement(Notifier.Body("stopped", "", "", System.Array.Empty<string>(), "not enough disk space"));
        Assert.Equal("Asubz stopped: not enough disk space; the remaining videos are tried again later", s.GetProperty("content").GetString());
        Assert.Equal(0, s.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
        var longOne = System.Text.Json.JsonSerializer.SerializeToElement(Notifier.Body("failed", "@everyone", "p", new[] { "en" }, new string('x', 5000)));
        Assert.True(longOne.GetProperty("content").GetString()!.Length <= 2000);

        var n = new Notifier(new Moq.Mock<System.Net.Http.IHttpClientFactory>().Object, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var t0 = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc);
        Assert.True(n.StoppedDue("engine down", t0));
        Assert.False(n.StoppedDue("engine down", t0.AddHours(1)));    // every new video meets the same outage
        Assert.True(n.StoppedDue("disk full", t0.AddHours(1)));       // another reason is news
        Assert.True(n.StoppedDue("engine down", t0.AddHours(6)));
        // run 203: the same outage with a job id or an amount in it is still the same outage
        Assert.True(n.StoppedDue("the engine cancelled job 3f2a0c9e8b7d6a5f4e3d2c1b0a998877 (was it restarted or stopped?)", t0));
        Assert.False(n.StoppedDue("the engine cancelled job 00112233445566778899aabbccddeeff (was it restarted or stopped?)", t0.AddMinutes(5)));
        Assert.True(n.StoppedDue("the engine failed: CUDA out of memory. Tried to allocate 2.00 GiB", t0));
        Assert.False(n.StoppedDue("the engine failed: CUDA out of memory. Tried to allocate 1.50 GiB", t0.AddMinutes(5)));
    }

    private static (List<Cue> Cues, List<SubtitleSync.Sample> Samples) SyncCase()
    {
        // speech in irregular bursts over six 60 s samples; cues exactly over the speech
        var rnd = new Random(3); var cues = new List<Cue>(); double t = 0;
        while (t < 3600) { var len = 1 + rnd.NextDouble() * 3; cues.Add(new Cue(t, t + len, "x")); t += len + 0.5 + rnd.NextDouble() * 4; }
        var samples = SubtitleSync.Starts(3600, 6, 60).Select(s =>
        {
            var p = new float[(int)(60 / SubtitleSync.Frame)];
            for (var f = 0; f < p.Length; f++) { var at = s + (f + 0.5) * SubtitleSync.Frame; p[f] = cues.Any(c => c.Start <= at && at < c.End) ? 0.9f : 0.05f; }
            return new SubtitleSync.Sample(s, p);
        }).ToList();
        return (cues, samples);
    }

    /// <summary>Run 291: the server's own numbers. Bob's Burgers' weak matches keep their timing; real ones are corrected.</summary>
    [Theory]
    [InlineData(1.80, 0.13, 0.21, 4, false)]   // Bob's Burgers S12E16
    [InlineData(0.92, 0.10, 0.17, 5, false)]   // Bob's Burgers S12E12
    [InlineData(0.52, 0.29, 0.35, 5, true)]    // Superstore S03E08, the weakest accepted
    [InlineData(0.66, 0.60, 0.71, 6, true)]    // Futurama S06E03
    [InlineData(0.96, 0.238, 0.291, 4, true)]  // Jersey Shore S03E01 (DVD rip; the log rounds to 0.24 and 0.29)
    public void A_correction_needs_a_fit_worth_trusting(double shift, double before, double fit, int agree, bool apply) =>
        Assert.Equal(apply, SubtitleSync.Worth(new SubtitleSync.Result(shift, 1, fit, before, agree / 6.0, 6), 1300));

    [Theory]
    [InlineData(0.0, 1.0, false)]
    [InlineData(2.5, 1.0, true)]
    [InlineData(-1.7, 1.0, true)]
    [InlineData(0.0, 23.976 / 25, true)]
    public void English_subtitle_timing_is_corrected_only_when_it_is_off(double shift, double ratio, bool apply)
    {
        var (cues, samples) = SyncCase();
        var moved = cues.Select(c => new Cue(c.Start * ratio + shift, c.End * ratio + shift, c.Text)).ToList();
        var r = SubtitleSync.Estimate(moved, samples);
        Assert.Equal(apply, SubtitleSync.Worth(r, 3600));
        var back = SubtitleSync.Apply(moved, r);
        Assert.InRange(back[100].Start - cues[100].Start, -0.1, 0.1);
    }

    [Fact]
    public void Subtitles_that_fit_nowhere_are_left_alone()
    {
        var (cues, _) = SyncCase();
        var noise = SubtitleSync.Starts(3600, 6, 60).Select(s => new SubtitleSync.Sample(s, Enumerable.Repeat(0.02f, 1800).ToArray())).ToList();
        Assert.False(SubtitleSync.Worth(SubtitleSync.Estimate(cues, noise), 3600));
    }

    [Fact]
    public void The_search_dialog_offers_a_missing_language_but_never_to_the_automatic_task()
    {
        var id = Guid.NewGuid();
        var r = Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(false, "sv", id, new[] { "sv", "es" }, "swe", false);
        var one = Assert.Single(r);
        Assert.Equal(id.ToString("N") + "-sv", one.Id);   // the language travels with it (run 195)
        Assert.Equal("srt", one.Format);
        Assert.Contains("Swedish", one.Name);
        Assert.Empty(Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(true, "sv", id, new[] { "sv" }, "swe", false));   // automated
        Assert.Empty(Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(false, "en", id, new[] { "sv" }, "eng", false));  // not missing
        Assert.Empty(Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(false, "fr", id, new[] { "sv" }, "fre", false));  // not made
        Assert.Empty(Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(false, null, id, new[] { "sv" }, null, false));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]   // automatic work switched off: no next episode either
    [InlineData(true, false, false)]
    public void The_next_episode_is_only_queued_with_automatic_work_on(bool auto, bool next, bool expected) =>
        Assert.Equal(expected, AutoProcessor.WantsNextEpisode(new PluginConfiguration { AutoProcessNewItems = auto, QueueNextEpisode = next }));

    [Theory]
    [InlineData("sv", true, true, false, true)]
    [InlineData("es", true, true, false, false)]   // Spanish switched off: removing it would lose it for good
    [InlineData("sv", true, false, false, false)]  // library unticked
    [InlineData("sv", true, true, true, false)]    // video on the skip list
    [InlineData("sv", false, true, false, false)]  // video gone
    public void A_subtitle_is_only_removed_for_remaking_when_it_would_be_made_again(string lang, bool candidate, bool included, bool skipped, bool expected) =>
        Assert.Equal(expected, SubtitleCheck.WouldBeRemade(lang, new PluginConfiguration { GenerateSpanish = false }, candidate, included, skipped));
}

public class NotifierCutTests
{
    [Fact]
    public void A_long_message_is_not_cut_inside_an_emoji()
    {
        foreach (var pad in new[] { 0, 1 })
        {
            // the error is placed so that an emoji straddles the cut for one of the two pads
            var prefix = "Asubz: could not make subtitles for X: ";
            var error = new string('a', Asubz.Plugin.Services.Notifier.MaxText - prefix.Length - 1 + pad) + "😀" + new string('b', 200);
            var body = Asubz.Plugin.Services.Notifier.Body("failed", "X", "/x.mkv", Array.Empty<string>(), error);
            var text = (string)body.GetType().GetProperty("text")!.GetValue(body)!;
            Assert.EndsWith("…", text);
            for (var i = 0; i < text.Length; i++)
                if (char.IsHighSurrogate(text[i])) Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]));
                else Assert.False(char.IsLowSurrogate(text[i]) && (i == 0 || !char.IsHighSurrogate(text[i - 1])));
        }
    }
}

public class FailureSidecarTests
{
    [Fact]
    public void Another_versions_subtitle_does_not_lift_a_not_english_skip()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-versions").FullName;
        try
        {
            var film = Path.Combine(dir, "Film (2020).mkv"); File.WriteAllText(film, "v");
            File.WriteAllText(Path.Combine(dir, "Film (2020) - 4K.mkv"), "v4k");
            File.WriteAllText(Path.Combine(dir, "Film (2020) - 4K.en.srt"), "1\n00:00:01,000 --> 00:00:02,000\nHi\n");
            var store = new Asubz.Plugin.Services.FailureStore(Path.Combine(dir, "data"), "0.6.2.0");
            store.RecordPermanent(film, "the built-in engine only transcribes English", Array.Empty<string>());
            Assert.True(store.ShouldSkip(film));
            Assert.True(store.ShouldSkip(film));   // stays skipped run after run
            // its own English subtitle still lifts it
            File.WriteAllText(Path.Combine(dir, "Film (2020).en.srt"), "1\n00:00:01,000 --> 00:00:02,000\nHi\n");
            Assert.False(store.ShouldSkip(film));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class EngineTargetsFieldTests
{
    [Fact]
    public void No_targets_is_sent_as_a_lone_comma_not_an_empty_field()
    {
        Assert.Equal(",", Asubz.Plugin.Services.EngineClient.TargetsField(Array.Empty<string>()));
        Assert.Equal("sv,es", Asubz.Plugin.Services.EngineClient.TargetsField(new[] { "sv", "es" }));
    }
}

public class RetimeFormatsTests
{
    [Fact]
    public void Every_time_the_reader_accepts_is_moved_the_same_way()
    {
        var srt = "1\r\n0:0:1,5 --> 0:00:02,50\r\nShort times.\r\n\r\n2\r\n00:00:03.250 --> 00:00:04,000\r\nA dot.\r\n\r\n3\r\n00:00:05,000 --> 00:00:06,000\r\nFull.\r\n\r\n4 00:00:07,000 --> 00:00:08,000\r\nNumber on the time line.\r\n";
        var r = new Asubz.Plugin.Services.SubtitleSync.Result(1.0, 1.0, 0.9, 0.2, 1, 6);
        var after = System.Text.Encoding.Latin1.GetString(Asubz.Plugin.Services.SubtitleSync.Retime(System.Text.Encoding.Latin1.GetBytes(srt), r));
        var want = Asubz.Plugin.Services.SubtitleSync.Apply(Asubz.Plugin.Local.Srt.Read(srt), r);
        var got = Asubz.Plugin.Local.Srt.Read(after);
        Assert.Equal(want.Select(c => (c.Start, c.End, c.Text)), got.Select(c => (c.Start, c.End, c.Text)));
        Assert.Contains("Short times.\r\n", after);   // text and line ends untouched
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_utf16_file_is_retimed_and_stays_utf16(bool bigEndian)
    {
        var srt = "1\r\n00:00:01,000 --> 00:00:02,000\r\nI don\u2019t know.\r\n";
        var enc = new System.Text.UnicodeEncoding(bigEndian, true);
        var bytes = enc.GetPreamble().Concat(enc.GetBytes(srt)).ToArray();
        var after = Asubz.Plugin.Services.SubtitleSync.Retime(bytes, new Asubz.Plugin.Services.SubtitleSync.Result(1.0, 1.0, 0.9, 0.2, 1, 6));
        Assert.Equal(enc.GetPreamble(), after.Take(2));
        Assert.Equal("1\r\n00:00:02,000 --> 00:00:03,000\r\nI don\u2019t know.\r\n", enc.GetString(after, 2, after.Length - 2));
    }
}

public class LyricMarksTests
{
    [Theory]
    [InlineData("♪ Happy birthday to you ♪")]
    [InlineData("♫ Happy birthday to you ♫")]
    [InlineData("# Happy birthday to you #")]
    [InlineData("♪♪ Happy birthday to you")]
    public void Any_common_lyric_mark_is_kept_out_of_the_translation_and_put_back(string line)
    {
        var seen = new List<string>();
        var cues = new List<Asubz.Plugin.Local.Cue> { new(1, 3, "Where are you going?"), new(4, 7, line), new(8, 9, "Home.") };
        var o = Asubz.Plugin.Local.CueTranslator.Translate(cues, t => { seen.AddRange(t); return t.Select(x => x.ToUpperInvariant()).ToArray(); });
        Assert.Contains("HAPPY BIRTHDAY TO YOU", seen.Select(s => s.ToUpperInvariant()));
        Assert.DoesNotContain(seen, s => s.Contains('♪') || s.Contains('♫') || s.Contains('#'));
        Assert.Equal("♪ HAPPY BIRTHDAY TO YOU ♪", o[1].Text);
    }
}

public class OverlapTests
{
    [Fact]
    public void Small_overlaps_are_trimmed_and_a_sign_during_dialogue_is_kept()
    {
        var cues = new List<Asubz.Plugin.Local.Cue> { new(1, 4, "We have to go now."), new(2, 3.5, "DANGER: KEEP OUT"),
            new(5, 7, "Where?"), new(6.9, 9, "Out of here, before they come back.") };
        var t = Asubz.Plugin.Local.CueTranslator.Translate(cues, x => x.ToArray());
        Assert.Equal(4.0, t[0].End);     // the sign inside the line: meant, kept
        Assert.Equal(6.9, t[2].End, 3);  // 0.1 s into the next line: trimmed
    }

    [Fact]
    public void An_overlap_is_not_a_reason_to_remake_a_file()
    {
        var srt = "1\n00:00:01,000 --> 00:00:04,000\nWe have to go.\n\n2\n00:00:02,000 --> 00:00:03,500\nDANGER\n";
        Assert.Null(SubtitleCheck.Problem(new GeneratedStore.Entry { WrittenUtc = DateTime.UtcNow }, srt));
        Assert.NotNull(SubtitleCheck.Problem(new GeneratedStore.Entry { WrittenUtc = DateTime.UtcNow }, "1\n00:00:04,000 --> 00:00:01,000\nBack.\n"));
    }
}

public class EngineFeatureTests
{
    [Theory]
    [InlineData("{\"ok\":true,\"features\":[\"styles\"]}", true)]
    [InlineData("{\"ok\":true}", false)]                         // an engine older than run 175
    [InlineData("{\"ok\":true,\"features\":\"styles\"}", false)]
    [InlineData("[]", false)]
    public void Styles_go_only_to_an_engine_that_lists_them(string health, bool expected)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(health);
        Assert.Equal(expected, EngineClient.HasFeature(doc.RootElement, "styles"));
    }
}


public class ContinuedSentenceTests
{
    [Fact]
    public void A_sentence_carried_over_after_dots_is_translated_as_one()
    {
        var cues = new List<Asubz.Plugin.Local.Cue> { new(1, 2, "I was going to..."), new(2.1, 3, "...the store."),
            new(3.1, 4, "Wait..."), new(4.1, 5, "What?"), new(5.1, 6, "You know..."), new(6.1, 7, "maybe not.") };
        Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2 }, new[] { 3 }, new[] { 4, 5 } },
            Asubz.Plugin.Local.CueTranslator.Units(cues).Select(u => u.ToArray()).ToArray());
    }
}

public class ShortCommonWordNameTests
{
    [Fact]
    public void A_short_common_word_is_not_taken_for_a_name_even_when_unsure()
    {
        var names = Asubz.Plugin.Local.Names.FromRoles(new[] { "Leto Atreides", "Liet Kynes", "Rabban" });
        var words = new List<Asubz.Plugin.Local.Word> { new(0, 0.3, "Let's", 1, 0.4), new(0.4, 0.7, "lies?", 1, 0.4), new(1, 1.4, "Raban,", 1, 0.5) };
        Assert.Equal(new[] { "Let's", "lies?", "Rabban," }, Asubz.Plugin.Local.Names.Fix(words, names).Select(w => w.Text));
    }
}
