using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Microsoft.ML.OnnxRuntime.Tensors;
using Xunit;

public class BurnedInTests
{
    private static Word W(double s, string t, double p) => new(s, s + 0.3, t, 1, p);

    [Fact]
    public void Unsure_finds_low_confidence_runs_only()
    {
        var words = new List<Word>
        {
            W(1.0, "We", 0.98), W(1.4, "ride", 0.95), W(1.8, "tonight.", 0.97),       // English
            W(5.0, "Shivana.", 0.4), W(5.4, "Shivanada.", 0.35), W(5.8, "Kai", 0.5),  // Chakobsa guessed
            W(9.0, "Hmm", 0.3),                                                        // one word: not a stretch
        };
        var u = BurnedIn.Unsure(words);
        Assert.Single(u);
        Assert.Equal(5.0, u[0].A, 3); Assert.Equal(6.1, u[0].B, 3);
    }

    [Fact]
    public void Merge_pads_joins_and_caps()
    {
        var m = BurnedIn.Merge(new[] { (10.0, 12.0), (12.5, 13.0), (30.0, 31.0) }, pad: 0.5, max: 100);
        Assert.Equal(new[] { (9.5, 13.5), (29.5, 31.5) }, m);
        Assert.Single(BurnedIn.Merge(new[] { (10.0, 12.0), (30.0, 31.0) }, pad: 0.5, max: 3.5));
    }

    [Fact]
    public void Frames_of_one_line_become_one_cue_with_the_usual_reading()
    {
        var f = new List<BurnedIn.Seen>
        {
            new(100.0, "We bless our brother, Jamis", 0.98),
            new(100.5, "We bless our brother, Jamls", 0.97),     // a misread letter
            new(101.0, "We bless our brother, Jamis", 0.99),
            new(101.5, "noise", 0.40),                          // a bad frame in between
            new(102.0, "We bless our brother, Jamis", 0.98),
            new(102.5, "To the well, our water we return", 0.99),
            new(103.0, "To the well, our water we return", 0.99),
            new(110.0, "E", 0.95),                              // too short
        };
        var c = BurnedIn.Lines(f);
        Assert.Equal(2, c.Count);
        Assert.Equal("We bless our brother, Jamis.", c[0].Text);   // full stop added
        Assert.Equal(99.75, c[0].Start, 3);
        Assert.True(c[0].End <= c[1].Start);                    // the next line replaces it
        Assert.Equal("To the well, our water we return.", c[1].Text);
        Assert.Equal(103.5, c[1].End, 3);
    }

    [Fact]
    public void Lines_without_an_end_get_a_full_stop_unless_the_next_goes_on()
    {
        var l = BurnedIn.Punctuate(new List<Cue>
        {
            new(1, 2, "His presence today, watching over"), new(2.1, 3, "a spectacle of blood and honor"),
            new(5, 6, "He does!"), new(8, 9, "Muad'Dib"),
        });
        Assert.Equal(new[] { "His presence today, watching over", "a spectacle of blood and honor.", "He does!", "Muad'Dib." }, l.Select(c => c.Text));
        // run 233: cut off, an ellipsis, not "-."; it still ends the line for the translator
        var cut = BurnedIn.Punctuate(new List<Cue> { new(1, 2, "I was gonna-"), new(2.2, 3, "Don't.") });
        Assert.Equal("I was gonna…", cut[0].Text);
        Assert.Equal(2, CueTranslator.Units(cut).Count);
        // so the translator takes each line on its own, not with what is said next
        Assert.Equal(2, CueTranslator.Units(new List<Cue> { new(1, 2, "We bless our brother, Jamis."), new(2.2, 3, "Thank you.") }).Count);
    }

    [Fact]
    public void Wordless_finds_speech_the_model_wrote_nothing_for()
    {
        var words = new List<Word> { W(10.0, "Hello", 0.9), W(10.4, "there.", 0.9) };   // 10.0-10.7
        var w = BurnedIn.Wordless(new[] { (8.0, 14.0), (20.0, 20.5) }, words);
        Assert.Equal(2, w.Count);
        Assert.Equal((8.0, 9.8), (w[0].A, Math.Round(w[0].B, 3)));
        Assert.Equal((10.9, 14.0), (Math.Round(w[1].A, 3), w[1].B));
    }

    [Fact]
    public void Long_windows_are_read_in_pieces()
    {
        var m = BurnedIn.Merge(new[] { (100.0, 145.0) }, pad: 0);
        Assert.Equal(new[] { (100.0, 120.0), (120.0, 140.0), (140.0, 145.0) }, m);
    }

    [Fact]
    public async Task Reading_stops_when_someone_starts_watching()
    {
        await Assert.ThrowsAsync<YieldException>(() => BurnedIn.ReadAsync("ffmpeg-not-run", "v.mkv", 1920, 1080, new[] { (1.0, 2.0) }, null!,
            CancellationToken.None, () => true));
    }

    [Fact]
    public void Same_tolerates_a_few_misread_letters()
    {
        Assert.True(BurnedIn.Same("Stilgar taught him well", "Stilgar faught him wel"));
        Assert.False(BurnedIn.Same("Stilgar taught him well", "He needs names, Stilgar"));
        Assert.False(BurnedIn.Same("", "x"));
    }

    [Fact]
    public void Guesses_under_a_burned_line_are_dropped_and_heard_lines_not_added_twice()
    {
        var words = new List<Word>
        {
            W(1.0, "I'm", 0.98), W(1.4, "here", 0.97), W(1.8, "to", 0.96), W(2.2, "learn.", 0.97),
            W(5.0, "Sovirushai", 0.4), W(5.4, "Hulud", 0.5), W(5.8, "leda", 0.3),
        };
        var burned = new List<Cue> { new(0.9, 2.6, "I'm here to learn"), new(4.9, 6.3, "Will not Shai-Hulud know the Mahdi") };
        var kept = BurnedIn.DropCovered(words, burned);
        Assert.Equal(4, kept.Count);                            // the confident English stays, the guesses go
        var add = BurnedIn.NotHeard(burned, kept);
        Assert.Equal("Will not Shai-Hulud know the Mahdi", Assert.Single(add).Text);
        var all = BurnedIn.WithBurned(CueBuilder.Build(kept), add);
        Assert.Equal("Will not Shai-Hulud know the Mahdi", all[^1].Text);
    }

    [Fact]
    public void Uncovered_speech_is_where_the_subtitle_file_has_no_line()
    {
        var cues = new List<Cue> { new(10, 12, "Hello."), new(20, 22, "Bye.") };
        var u = BurnedIn.Uncovered(new[] { (10.5, 11.5), (14.0, 16.0), (17.0, 17.5), (21.0, 25.0) }, cues);
        Assert.Equal(new[] { (14.0, 16.0) }, u);
    }

    [Fact]
    public void Only_centred_lines_count_as_subtitles()
    {
        var l = new List<ScreenText.Line> { new("He doesn't know", 0.99, 330, 10, 630, 40), new("EXIT", 0.99, 20, 10, 90, 40) };
        Assert.Equal("He doesn't know", Assert.Single(BurnedIn.Centred(l, 960)).Text);
    }

    [Fact]
    public void Band_follows_the_picture_shape()
    {
        Assert.Equal(174, BurnedIn.BandHeight(1920, 1080));   // 172.8, made even
        Assert.Equal(230, BurnedIn.BandHeight(1440, 1080));   // 4:3
        Assert.Equal(174, BurnedIn.BandHeight(0, 0));         // unknown: taken as 1080p
        var args = BurnedIn.FrameArgs("v.mkv", 12.5, 3, 172);
        Assert.Contains("fps=2,crop=iw:ih*0.32:0:ih*0.68,scale=960:172", args);
        Assert.Equal("12.50", args[args.ToList().IndexOf("-ss") + 1]);
    }

    [Fact]
    public void Ctc_decoding_merges_repeats_and_drops_blanks()
    {
        var chars = ScreenText.Chars("a\nb\n");
        Assert.Equal(new[] { "", "a", "b", " " }, chars);
        // steps: a a blank a b space b
        int[] best = { 1, 1, 0, 1, 2, 3, 2 };
        var t = new DenseTensor<float>(new[] { 1, best.Length, 4 });
        for (var i = 0; i < best.Length; i++) t[0, i, best[i]] = 0.9f;
        var (text, conf) = ScreenText.Decode(t, chars);
        Assert.Equal("aab b", text);
        Assert.Equal(0.9, conf, 3);
    }
}

public class ForcedTrackTests
{
    private static MediaBrowser.Model.Entities.MediaStream Sub(int i, bool forced, string? title = null, string? path = null) => new()
    {
        Index = i, Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Language = "eng", Codec = "subrip", IsForced = forced,
        Title = title, IsExternal = path is not null, Path = path,
    };

    [Fact]
    public void Picks_an_english_forced_track_by_flag_or_name_but_not_commentary()
    {
        var media = Path.Combine(Path.GetTempPath(), "m", "Film.mkv");   // a path of this platform (CI runs on Linux)
        Assert.Equal("track 1", EnglishText.PickForced(new[] { Sub(0, false), Sub(1, true) }, media, null)!.Label);
        Assert.Equal("Film.en.forced.srt", EnglishText.PickForced(new[] { Sub(0, false, path: Path.Combine(Path.GetTempPath(), "m", "Film.en.forced.srt")) }, media, null)!.Label);
        Assert.Null(EnglishText.PickForced(new[] { Sub(0, true, "Commentary") }, media, null));
        Assert.Null(EnglishText.PickForced(new[] { Sub(0, false) }, media, null));
    }

    [Fact]
    public void Forced_lines_the_dialogue_subtitles_have_are_not_added_twice()
    {
        var cues = new List<Asubz.Plugin.Local.Cue> { new(10, 12, "Hello.") };
        var forced = new List<Asubz.Plugin.Local.Cue> { new(10.5, 11.5, "Hello."), new(20, 22, "We bless our brother.") };
        Assert.Equal("We bless our brother.", Assert.Single(BurnedIn.Between(forced, cues)).Text);
        Assert.Equal(new[] { (30.0, 32.0) }, BurnedIn.Outside(new[] { (20.5, 21.0), (30.0, 32.0) }, forced));
    }
}

public class HardsubAndCreditsTests
{
    private static Asubz.Plugin.Local.Word W(double s, string t) => new(s, s + 0.4, t, 1, 0.95);

    [Fact]
    public void Words_in_the_intro_and_credits_are_left_out_unless_the_markers_look_wrong()
    {
        var words = Enumerable.Range(0, 10).Select(i => W(i * 10, "w" + i)).ToList();   // 0..90 s
        Assert.Equal(8, BurnedIn.OutsideOf(words, new[] { (0.0, 15.0) }).Count);
        Assert.Equal(10, BurnedIn.OutsideOf(words, new[] { (0.0, 75.0) }).Count);       // would take 8 of 10: ignored
        Assert.Equal(10, BurnedIn.OutsideOf(words, Array.Empty<(double, double)>()).Count);
    }

    [Fact]
    public void Probes_skip_the_opening_titles_and_the_credits()
    {
        var t = BurnedIn.ProbeTimes(1000);
        Assert.Equal(40, t.Count);
        Assert.Equal(80, t[0], 3); Assert.Equal(880, t[^1], 3);
    }

    [Fact]
    public void English_lines_are_told_from_other_languages()
    {
        Assert.True(BurnedIn.EnglishShare(new[] { "I don't know what you want from me", "Where is the car?" }) > 0.25);
        Assert.True(BurnedIn.EnglishShare(new[] { "Jag vet inte vad du vill", "Var är bilen?" }) < 0.1);
        Assert.True(BurnedIn.EnglishShare(new[] { "No sé lo que quieres de mí", "¿Dónde está el coche?" }) < 0.15);
        var english = Enumerable.Range(0, 5).Select(i => new BurnedIn.Seen(i * 10, "I told you it was not me", 0.97)).ToList();
        Assert.Equal(5, BurnedIn.HardsubHits(english));
        var swedish = english.Select(f => f with { Text = "Jag sa ju att det inte var jag" }).ToList();
        Assert.Equal(0, BurnedIn.HardsubHits(swedish));
    }

    [Fact]
    public void Videos_skipped_as_not_english_get_one_look_from_the_version_that_reads_hardsubs()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var state = Path.Combine(dir, "state");
        var film = Path.Combine(dir, "Parasite.mkv"); File.WriteAllText(film, "x");
        var other = Path.Combine(dir, "Silent.mkv"); File.WriteAllText(other, "y");
        var old = new FailureStore(state, "0.5.23.0");
        old.RecordPermanent(film, "audio is in 'kor'; the built-in engine only transcribes English (the GPU engine handles other languages)");
        old.RecordPermanent(other, "no speech found");
        Assert.True(new FailureStore(state, "0.5.24.0").ShouldSkip(film));      // not yet the version that reads hardsubs
        var now = new FailureStore(state, "0.6.0.0");
        Assert.False(now.ShouldSkip(film));                                     // one more look
        Assert.True(now.ShouldSkip(other));
        now.RecordPermanent(film, "audio is in 'kor'; the built-in engine only transcribes English (the GPU engine handles other languages)");
        Assert.True(new FailureStore(state, "0.6.1.0").ShouldSkip(film));       // looked at: skipped again
    }
}

public class NamesTests
{
    private static Asubz.Plugin.Local.Word W(double s, string t, double p) => new(s, s + 0.3, t, 1, p);

    [Fact]
    public void Role_words_that_are_names_are_kept()
    {
        var n = Asubz.Plugin.Local.Names.FromRoles(new[] { "Paul Atreides", "Princess Irulan", "Feyd-Rautha", "Baron Harkonnen", "Producer", null, "Jo" });
        Assert.Equal(new[] { "Atreides", "Irulan", "Feyd-Rautha", "Harkonnen" }, n);
    }

    [Fact]
    public void Misheard_names_are_fixed_but_words_plurals_and_neighbours_are_not()
    {
        var names = new List<string> { "Jamis", "Stilgar", "Rabban", "Chani", "Harkonnen", "Feyd-Rautha" };
        var words = new List<Asubz.Plugin.Local.Word>
        {
            W(0, "Ejamis.", 0.5), W(1, "Stogar?", 0.88), W(2, "Raban's", 0.6), W(3, "the", 0.99), W(3.4, "Harkonnens", 0.9),
            W(4, "Chani.", 0.9), W(4.4, "I", 0.9),                 // already right: the next word stays
            W(5, "chain", 0.98),                                     // a confident common word
            W(6, "Feyd", 0.5), W(6.35, "Rautha!", 0.5),              // two words that are one name
            W(7, "Ejamis'", 0.5), W(7.4, "Jamis'", 0.5),              // possessive
        };
        var f = Asubz.Plugin.Local.Names.Fix(words, names).Select(w => w.Text).ToList();
        Assert.Equal(new[] { "Jamis.", "Stilgar?", "Rabban's", "the", "Harkonnens", "Chani.", "I", "chain", "Feyd-Rautha!", "Jamis'", "Jamis'" }, f);
    }
}

public class LyricsTests
{
    private static Asubz.Plugin.Local.Word W(double s, double len, string t) => new(s, s + len, t, 1, 0.9);

    [Fact]
    public void Drawn_out_words_where_the_vad_hears_no_speech_are_sung()
    {
        var probs = new float[(int)(20 / (512.0 / 16000))];
        for (var i = 0; i < probs.Length; i++) probs[i] = i * 512.0 / 16000 < 10 ? 0.9f : 0.05f;   // speech, then music
        var words = new List<Asubz.Plugin.Local.Word>
        {
            W(1, 0.2, "Where"), W(1.25, 0.15, "are"), W(1.45, 0.2, "you"), W(1.7, 0.3, "going?"),            // spoken
            W(11, 0.6, "Don't"), W(11.7, 0.5, "let"), W(12.3, 0.6, "him"), W(13, 0.5, "go."),                 // sung
            W(15, 0.6, "Move!"), W(15.7, 0.6, "Get"), W(16.4, 0.6, "down!"),                                  // shouted over noise
        };
        var sung = Asubz.Plugin.Local.Lyrics.Phrases(words, probs);
        Assert.Single(sung);
        Assert.Empty(Asubz.Plugin.Local.Lyrics.Sung(words, probs));   // one phrase alone is no song
        Assert.Equal(11, sung[0].A, 3);
        var cues = new List<Asubz.Plugin.Local.Cue> { new(1, 2, "Where are you going?"), new(11, 13.5, "Don't let him go.") };
        Assert.Equal(1, Asubz.Plugin.Local.Lyrics.Mark(cues, sung));
        Assert.Equal("♪ Don't let him go. ♪", cues[1].Text);
        Assert.Equal("Where are you going?", cues[0].Text);
    }

    [Fact]   // run 360: lines shouted or cried minutes apart were marked as lyrics
    public void Only_sung_phrases_close_together_make_a_song()
    {
        var song = new List<(double A, double B)> { (100, 104), (105, 109), (112, 115), (300, 303), (600, 603), (610, 612) };
        Assert.Equal(new[] { 100.0, 105, 112 }, Asubz.Plugin.Local.Lyrics.InSongs(song).Select(p => p.A));
        Assert.Empty(Asubz.Plugin.Local.Lyrics.InSongs(new List<(double A, double B)>()));
    }

    [Fact]
    public void Lyrics_are_translated_without_the_marks_and_apart_from_speech()
    {
        var cues = new List<Asubz.Plugin.Local.Cue> { new(0, 2, "♪ Don't let him go ♪"), new(2.2, 4, "Who sings that?"), new(5, 6, "♪ ♪") };
        var seen = new List<string>();
        var outp = Asubz.Plugin.Local.CueTranslator.Translate(cues, t => { seen.AddRange(t); return t.Select(x => x.ToUpperInvariant()).ToArray(); });
        Assert.Equal(new[] { "Don't let him go", "Who sings that?", "♪ ♪" }, seen);
        Assert.Equal("♪ DON'T LET HIM GO ♪", outp[0].Text);
        Assert.Equal("WHO SINGS THAT?", outp[1].Text);
        Assert.Equal("♪ ♪", outp[2].Text);
    }
}

public class ShotChangeTests
{
    [Fact]
    public void Ends_move_onto_nearby_cuts_without_overlap_or_short_cues()
    {
        var cues = new List<Asubz.Plugin.Local.Cue>
        {
            new(10.2, 12.5, "a"),   // cut at 10.0 before the start: starts stay; cut at 12.3 just before the end
            new(13.0, 14.6, "b"),   // cut at 15.0 just after the end, but c starts at 15.0: not held
            new(15.0, 16.2, "c"),   // cut at 15.4: moving the end there would leave under 1 s
            new(17.0, 18.6, "d"),   // cut at 19.0: held on to it
        };
        var s = Asubz.Plugin.Local.ShotChanges.Snap(cues, new[] { 10.0, 12.3, 15.0, 15.4, 19.0 });
        Assert.Equal((10.2, 12.3), (s[0].Start, s[0].End));
        Assert.Equal((13.0, 14.6), (s[1].Start, s[1].End));
        Assert.Equal((15.0, 16.2), (s[2].Start, s[2].End));
        Assert.Equal((17.0, 19.0), (s[3].Start, s[3].End));
        Assert.Equal(12.5, cues[0].End);   // the input is left as it was
        // a long line is not moved back to a cut that would make it too fast to read
        var fast = Asubz.Plugin.Local.ShotChanges.Snap(new[] { new Asubz.Plugin.Local.Cue(0, 2.4, new string('x', 40)) }, new[] { 2.1 });
        Assert.Equal(2.4, fast[0].End);
    }

    [Fact]
    public void Showinfo_lines_give_times()
    {
        Assert.Equal(12.345, Asubz.Plugin.Services.ShotChangeReader.Time("[Parsed_showinfo_2 @ 0x1] n:  3 pts: 1 pts_time:12.345  duration: 1"));
        Assert.Null(Asubz.Plugin.Services.ShotChangeReader.Time("frame=  100 fps= 50 time=00:00:04.00"));
        Assert.Contains("scale=160:-2:flags=fast_bilinear,select='gt(scene,0.3)',showinfo", Asubz.Plugin.Services.ShotChangeReader.Args("v.mkv"));
        Assert.False(Asubz.Plugin.Services.ShotChangeReader.TooBig(1920, 1080));
        Assert.False(Asubz.Plugin.Services.ShotChangeReader.TooBig(null, null));
        Assert.True(Asubz.Plugin.Services.ShotChangeReader.TooBig(3840, 1606));
    }
}

public class RetimeTests
{
    [Fact]
    public void Only_the_times_change_byte_for_byte()
    {
        var latin1 = System.Text.Encoding.Latin1;
        var srt = "1\r\n00:00:01,000 --> 00:00:02,500\r\n<i>Café</i> 10:00:00,000 --> stays\r\n\r\n2\r\n00:59:59,900 --> 01:00:01,000 X1:10 Y1:20\r\nB\r\n";
        var bytes = latin1.GetBytes(srt);   // a Latin-1 file, not UTF-8
        var r = new Asubz.Plugin.Services.SubtitleSync.Result(2.5, 1.0, 0.5, 0.2, 1, 6);
        var outp = latin1.GetString(Asubz.Plugin.Services.SubtitleSync.Retime(bytes, r));
        Assert.Equal("1\r\n00:00:03,500 --> 00:00:05,000\r\n<i>Café</i> 10:00:00,000 --> stays\r\n\r\n2\r\n01:00:02,400 --> 01:00:03,500 X1:10 Y1:20\r\nB\r\n", outp);
        var early = new Asubz.Plugin.Services.SubtitleSync.Result(-5, 1.0, 0.5, 0.2, 1, 6);
        Assert.StartsWith("1\r\n00:00:00,000 --> 00:00:00,000", latin1.GetString(Asubz.Plugin.Services.SubtitleSync.Retime(bytes, early)));
    }
}

public class QualityStoreTests
{
    [Fact]
    public void Entries_are_kept_and_labelled()
    {
        var dir = Path.Combine(Path.GetTempPath(), "asubz-q-" + Guid.NewGuid().ToString("N"));
        try
        {
            var words = Enumerable.Range(0, 100).Select(i => new Asubz.Plugin.Local.Word(i, i + 0.5, "w", 1, i < 5 ? 0.3 : 0.95)).ToList();
            Assert.Equal(0.05, Asubz.Plugin.Services.QualityStore.UnsureShareOf(words)!.Value, 6);
            Assert.Equal("fair", Asubz.Plugin.Services.QualityStore.Label(0.05));
            Assert.Equal("good", Asubz.Plugin.Services.QualityStore.Label(0.02));
            Assert.Equal("check", Asubz.Plugin.Services.QualityStore.Label(0.12));
            Assert.Equal("", Asubz.Plugin.Services.QualityStore.Label(null));
            new Asubz.Plugin.Services.QualityStore(dir).Set("/m/a.mkv", new() { Name = "A", Source = "transcribed", UnsureShare = 0.05, WhenUtc = DateTime.UtcNow });
            var again = new Asubz.Plugin.Services.QualityStore(dir).Snapshot();
            Assert.Equal("A", again["/m/a.mkv"].Name);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class ShotChangeReaderStopTests
{
    [EnvFact("ASUBZ_CUTS_VIDEO")]
    public async Task Playback_stops_it_and_says_so()
    {
        var calls = 0;
        await Assert.ThrowsAsync<Asubz.Plugin.Services.YieldException>(() =>
            Asubz.Plugin.Services.ShotChangeReader.ReadAsync("ffmpeg", Environment.GetEnvironmentVariable("ASUBZ_CUTS_VIDEO")!, CancellationToken.None, () => ++calls >= 1));
    }
}

public class NotEnglishSidecarTests
{
    [Fact]
    public void English_subtitles_added_later_lift_a_not_english_skip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "asubz-side-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var media = Path.Combine(dir, "Film (2020).mkv");
            File.WriteAllText(media, "video");
            File.WriteAllText(Path.Combine(dir, "Film (2020).sv.asubz.srt"), "ours");   // Asubz's own: not counted
            var store = new Asubz.Plugin.Services.FailureStore(Path.Combine(dir, "data"), "0.6.0.0");
            store.RecordPermanent(media, "audio is in 'kor'; the built-in engine only transcribes English (the GPU engine handles other languages)");
            Assert.True(store.ShouldSkip(media));
            File.WriteAllText(Path.Combine(dir, "Other film.en.srt"), "x");                // another video's: not counted
            Assert.True(store.ShouldSkip(media));
            File.WriteAllText(Path.Combine(dir, "Film (2020).en.srt"), "1\n00:00:01,000 --> 00:00:02,000\nHi\n");
            Assert.False(store.ShouldSkip(media));
            // a file Jellyfin doesn't list yet is left out of the record, so it lifts the skip again later
            store.RecordPermanent(media, "audio is in 'kor'; the built-in engine only transcribes English (the GPU engine handles other languages)", Array.Empty<string>());
            Assert.False(store.ShouldSkip(media));
            store.RecordPermanent(media, "audio is in 'kor'; the built-in engine only transcribes English (the GPU engine handles other languages)", new[] { Path.Combine(dir, "Film (2020).en.srt") });
            Assert.True(store.ShouldSkip(media));
            // other permanent skips stay
            store.RecordPermanent(media, "no speech found");
            File.WriteAllText(Path.Combine(dir, "Film (2020).es.srt"), "x");
            Assert.True(store.ShouldSkip(media));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
