using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

/// <summary>Run 53: translating from the video's own English subtitles.</summary>
public class EnglishTextTests
{
    [Fact]
    public void Srt_read_tolerates_bom_crlf_dots_and_odd_numbering()
    {
        var srt = "﻿1\r\n00:00:01,500 --> 00:00:03,000\r\nHello there.\r\nSecond line\r\n\r\n7\r\n00:00:04.2 --> 00:00:05.250\r\n\r\nAfter a blank line\r\n\r\n";
        var c = Srt.Read(srt);
        Assert.Equal(2, c.Count);
        Assert.Equal((1.5, 3.0, "Hello there.\nSecond line"), (c[0].Start, c[0].End, c[0].Text));
        Assert.Equal((4.2, 5.25, "After a blank line"), (c[1].Start, c[1].End, c[1].Text));
        Assert.Equal(c.Select(x => x.Text), Srt.Read(Srt.Write(c)).Select(x => x.Text));
    }

    [Fact]
    public void A_line_of_dialogue_that_is_only_a_number_is_kept()
    {
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nWhat year was it?\n1984\n\n2\n00:00:03,000 --> 00:00:04,000\nHow many?\n\n" +
                  "3\n00:00:05,000 --> 00:00:06,000\n12\n\n4\n00:00:07,000 --> 00:00:08,000\nNo blank line before the next number\n5\n00:00:09,000 --> 00:00:10,000\nEnd\n";
        var c = Srt.Read(srt);
        Assert.Equal(new[] { "What year was it?\n1984", "How many?", "12", "No blank line before the next number", "End" }, c.Select(x => x.Text));
    }

    [Fact]
    public void A_damaged_timing_line_does_not_throw()
    {
        var srt = "1\n99999999999:00:01,000 --> 99999999999:00:02,000\nBroken\n\n2\n00:00:03,000 --> 00:00:04,000\nFine\n";
        var c = Srt.Read(srt);
        Assert.Equal("Fine", Assert.Single(c).Text);
    }

    [Theory]
    [InlineData("<i>I know.</i>", "I know.")]
    [InlineData("{\\an8}Somewhere in Ohio", "Somewhere in Ohio")]
    [InlineData("[door slams]", "")]
    [InlineData("(LAUGHS) That's funny.", "That's funny.")]
    [InlineData("JOHN: Where are you?", "Where are you?")]
    [InlineData("- MAN 1: Go!\n- Now?", "- Go!\n- Now?")]
    [InlineData("♪ ♪", "")]
    [InlineData("<font color=\"#ffff00\">Dr. Who</font> said: no.", "Dr. Who said: no.")]
    [InlineData("<font size=\"20\">Wait\\hhere,\nplease.</font>", "Wait here,\nplease.")]   // ffmpeg's SRT of an ASS hard space
    [InlineData("<font size=\"20\">m 0 0 l 100 0 100 100 0 100</font>", "")]                    // an ASS drawing, as ffmpeg writes it
    [InlineData("<font size=\"20\">Hello m 0 0 l 10.5 0 b 1 2 3 4 5 6 there.</font>", "Hello there.")]
    [InlineData("I'm 5 6 ft and Room m 12 isn't it.", "I'm 5 6 ft and Room m 12 isn't it.")]          // not drawings
    [InlineData("AT 10:30 WE LEAVE.", "AT 10:30 WE LEAVE.")]                          // a time in captions in capitals, not a speaker
    [InlineData("JOHN: WHERE ARE YOU?", "WHERE ARE YOU?")]
    [InlineData("- MAN 2: IT'S 9:15 ALREADY.", "- IT'S 9:15 ALREADY.")]
    [InlineData(">> WHERE ARE YOU?\n>> AT HOME.", "- WHERE ARE YOU?\n- AT HOME.")]   // broadcast captions' speaker change
    [InlineData(">>> NEWS AT TEN.", "- NEWS AT TEN.")]
    public void Clean_keeps_only_what_is_said(string raw, string clean) => Assert.Equal(clean, EnglishText.Clean(raw));

    private static List<Cue> Lines(int n, double every = 6) =>
        Enumerable.Range(0, n).Select(i => new Cue(i * every, i * every + 2, i % 2 == 0 ? "We need to talk about this, it is important." : "I know, but not here and not now.")).ToList();

    [Fact]
    public void Sparse_partial_or_foreign_subtitles_are_not_used()
    {
        var hour = TimeSpan.FromMinutes(45).Ticks;
        Assert.Null(EnglishText.Unusable(Lines(450), hour));
        Assert.Contains("only 20 lines", EnglishText.Unusable(Lines(20), hour));
        Assert.Contains("forced or partial", EnglishText.Unusable(Lines(60, 45), hour));
        Assert.Contains("end at", EnglishText.Unusable(Lines(200, 3), hour));
        var gib = Enumerable.Range(0, 300).Select(i => new Cue(i * 9, i * 9 + 2, "Nani Sore Wa Kono Hokage Ga Iru Desu Ne Sasuke Kun")).ToList();
        Assert.Contains("English", EnglishText.Unusable(gib, hour));
    }

    private static MediaStream Sub(int index, string lang, string codec, string? title = null, bool forced = false, bool external = false, string? path = null, bool isDefault = false) =>
        new() { Index = index, Type = MediaStreamType.Subtitle, Language = lang, Codec = codec, Title = title, IsForced = forced, IsExternal = external, Path = path, IsDefault = isDefault };

    [Fact]
    public void Full_tracks_that_mention_signs_and_cc_titles_are_known()   // run 238
    {
        var video = new MediaStream { Index = 0, Type = MediaStreamType.Video };
        var full = EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "ass", "Signs & Songs"), Sub(2, "eng", "ass", "Full (Dialogue, Signs & Songs)") }, "/tv/x.mkv", null)!;
        Assert.Equal(2, full.FileIndex);
        Assert.Null(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "ass", "Signs & Songs") }, "/tv/x.mkv", null));
        Assert.Null(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "ass", "Full Commentary") }, "/tv/x.mkv", null));
        var plain = EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "subrip", "English (CC)", isDefault: true), Sub(2, "eng", "subrip", "English") }, "/tv/x.mkv", null)!;
        Assert.Equal(2, plain.FileIndex);
        Assert.True(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "subrip", "English [Hearing Impaired]") }, "/tv/x.mkv", null)!.HearingImpaired);
        Assert.False(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "subrip", "Accented") }, "/tv/x.mkv", null)!.HearingImpaired);
    }

    [Fact]
    public void Picks_a_full_english_text_track_without_sdh()
    {
        var video = new MediaStream { Index = 0, Type = MediaStreamType.Video };
        var streams = new List<MediaStream>
        {
            video,
            Sub(1, "eng", "PGSSUB"),
            Sub(2, "eng", "subrip", forced: true),
            Sub(3, "eng", "subrip", "SDH"),
            Sub(4, "eng", "subrip"),
            Sub(5, "swe", "subrip"),
        };
        var e = EnglishText.Pick(streams, "/tv/x.mkv", null)!;
        Assert.Equal(4, e.FileIndex);
        Assert.False(e.HearingImpaired);
        streams.RemoveAt(4);
        Assert.True(EnglishText.Pick(streams, "/tv/x.mkv", null)!.HearingImpaired);   // SDH is better than nothing
        // image subtitles are read now (on-screen text reader); a forced text track is still not the dialogue
        Assert.True(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "PGSSUB"), Sub(2, "eng", "subrip", forced: true) }, "/tv/x.mkv", null)!.Image);
        Assert.Null(EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "dvd_subtitle"), Sub(2, "eng", "subrip", forced: true) }, "/tv/x.mkv", null));
    }

    [Fact]
    public void Forced_signs_and_commentary_tracks_named_only_in_the_title_are_not_used()
    {
        var video = new MediaStream { Index = 0, Type = MediaStreamType.Video };
        var streams = new List<MediaStream>
        {
            video,
            Sub(1, "eng", "subrip", "English (Forced)", isDefault: true),
            Sub(2, "eng", "ass", "Signs & Songs"),
            Sub(3, "eng", "subrip", "Director's Commentary"),
            Sub(4, "eng", "subrip", "English"),
        };
        Assert.Equal(4, EnglishText.Pick(streams, "/m/Film.mkv", null)!.FileIndex);
        streams.RemoveAt(4);
        Assert.Null(EnglishText.Pick(streams, "/m/Film.mkv", null));
        Assert.Equal(1, EnglishText.Pick(new List<MediaStream> { video, Sub(1, "eng", "subrip", "Forcedly Funny") }, "/m/Film.mkv", null)?.FileIndex);   // whole words only
    }

    [Fact]
    public void A_film_named_Signs_keeps_its_subtitle_file_but_a_forced_file_is_skipped()
    {
        var streams = new List<MediaStream>
        {
            Sub(0, "", "subrip", external: true, path: "/m/Signs (2002)/Signs (2002).en.forced.srt"),
            Sub(1, "", "subrip", external: true, path: "/m/Signs (2002)/Signs (2002).en.srt"),
        };
        Assert.Equal("/m/Signs (2002)/Signs (2002).en.srt", EnglishText.Pick(streams, "/m/Signs (2002)/Signs (2002).mkv", null)!.ExternalPath);
    }

    [Fact]
    public void An_external_english_file_counts_but_not_our_own()
    {
        var streams = new List<MediaStream>
        {
            Sub(0, "", "subrip", external: true, path: "/tv/x.en.asubz.srt"),
            Sub(1, "", "subrip", external: true, path: "/tv/x.en.srt"),
        };
        var e = EnglishText.Pick(streams, "/tv/x.mkv", null)!;
        Assert.Equal("/tv/x.en.srt", e.ExternalPath);
        Assert.Null(e.FileIndex);
    }

    [Theory]
    [InlineData("- Vaknar bara när deras... - Deras vampyrkollegor väcker dem.", "- Vaknar bara när deras...\n- Deras vampyrkollegor väcker dem.")]
    [InlineData("- Var? - Här.", "- Var?\n- Här.")]
    [InlineData("Vi glömde väcka Jerry. - Okej.", "Vi glömde väcka Jerry. - Okej.")]   // no leading dash: one speaker
    public void Two_speakers_get_a_line_each(string text, string wrapped) => Assert.Equal(wrapped, CueBuilder.Wrap(text));

    [Theory]
    [InlineData("(car door shuts,\nengine starts)", "")]
    [InlineData("Gene: Hit it, Hugh! [ <i>Instrumental\ncover of \"Caribbean Queen\" plays]</i>", "Gene: Hit it, Hugh!")]
    [InlineData("[laughter\nand indistinct chatter] - Where were you?", "- Where were you?")]
    [InlineData("I'm here.\n(SIGHS) Finally.", "I'm here.\nFinally.")]
    public void A_sound_description_over_two_lines_is_removed(string cue, string expected)
    {
        // run 81: line by line, these were translated into the Swedish and Spanish files
        Assert.Equal(expected, EnglishText.Clean(cue));
    }
}

public class AllCapsEnglishTests
{
    private static string Srt(IEnumerable<string> lines) =>
        string.Concat(lines.Select((l, i) => $"{i + 1}\n00:{i / 60:00}:{i % 60:00},000 --> 00:{i / 60:00}:{i % 60:00},900\n{l}\n\n"));

    private static readonly string[] Talk =
    {
        "Where are you going this late at night?", "I told you I would be back before dinner.", "You never listen to a word I say.",
        "We have to get out of here right now.", "Did you see what he did to the car?", "I don't know what you want from me.",
        "Come on, we are going to be late again.", "She said that it was not her fault at all.", "Give me the keys and get in the back.",
        "Nobody is going to believe a story like that.",
    };

    [Fact]
    public void Closed_captions_in_capitals_read_as_english()
    {
        var caps = Srt(Enumerable.Range(0, 40).Select(i => Talk[i % Talk.Length].ToUpperInvariant()));
        Assert.False(Asubz.Plugin.Local.LanguageCheck.TextLooksForeign(caps));
        Assert.False(Asubz.Plugin.Local.LanguageCheck.TextLooksForeign(Srt(Enumerable.Range(0, 40).Select(i => Talk[i % Talk.Length]))));
    }

    [Fact]
    public void Gibberish_with_capitals_mid_sentence_still_reads_foreign()
    {
        var gib = Srt(Enumerable.Range(0, 40).Select(i => i % 2 == 0 ? "Naruto Kun desu Ka sore wa Nani" : "Ore wa Hokage ni Naru dattebayo Sasuke"));
        Assert.True(Asubz.Plugin.Local.LanguageCheck.TextLooksForeign(gib));
    }
}

public class SentenceCaseTests
{
    [Theory]
    [InlineData("WHERE ARE YOU GOING?", "Where are you going?")]
    [InlineData("I'M HOME. I SAID I'LL WAIT.", "I'm home. I said I'll wait.")]
    [InlineData("- WHO IS IT?\n- IT'S ME.", "- Who is it?\n- It's me.")]
    [InlineData("WAIT... WHAT?! NO.", "Wait... What?! No.")]
    [InlineData("I SAW MR. SMITH AT THE U.S. EMBASSY.", "I saw Mr. Smith at the U.S. embassy.")]   // run 221
    [InlineData("CALL THE FBI AND DR. JONES.", "Call the FBI and Dr. Jones.")]
    [InlineData("IT'S 9 A.M. ON TV.", "It's 9 a.m. on TV.")]
    [InlineData("OK, I'M IN L.A. NOW.", "OK, I'm in L.A. now.")]
    [InlineData("I TOOK THE OKRA. NO TV.", "I took the okra. No TV.")]
    [InlineData("SHOW ME YOUR I.D.", "Show me your I.D.")]   // run 222
    [InlineData("HE'S A P.I. FROM D.C.", "He's a P.I. from D.C.")]
    [InlineData("GO TO ST. LOUIS.", "Go to St. Louis.")]
    [InlineData("MR. AND MRS. SMITH.", "Mr. and Mrs. Smith.")]
    [InlineData("IT'S OK'D BY THE CEO.", "It's OK'd by the CEO.")]
    [InlineData("WAIT... U.S.A.! U.S.A.!", "Wait... U.S.A.! U.S.A.!")]
    [InlineData("I WENT TO THE\nSTORE WITH HIM.", "I went to the\nstore with him.")]   // run 218: was "Store"
    [InlineData("I'M DONE.\nGO HOME.", "I'm done.\nGo home.")]
    [InlineData("HE SAID \"RUN.\" THEN HE LEFT.", "He said \"run.\" Then he left.")]
    public void Capitals_become_sentence_case(string caps, string want) => Assert.Equal(want, EnglishText.SentenceCase(caps));

    [Fact]
    public void Character_names_get_their_capital_back()
    {
        Assert.Equal("Where are you, Frank? Ask Karen-Page's sister.",
            EnglishText.SentenceCase("WHERE ARE YOU, FRANK? ASK KAREN-PAGE'S SISTER.", new[] { "Frank", "Karen-Page" }));
        Assert.Equal("The franklin stove.", EnglishText.SentenceCase("THE FRANKLIN STOVE.", new[] { "Frank" }));
    }

    [Fact]
    public void Only_a_file_mostly_in_capitals_counts()
    {
        Cue C(string t) => new(0, 1, t);
        var caps = Enumerable.Range(0, 30).Select(_ => C("WHERE ARE YOU GOING THIS LATE?")).ToList();
        Assert.True(EnglishText.MostlyCapitals(caps));
        var normal = Enumerable.Range(0, 30).Select(i => C(i % 5 == 0 ? "NO!" : "Where are you going this late?")).ToList();
        Assert.False(EnglishText.MostlyCapitals(normal));
    }
}

public class AttachedDashTests
{
    [Fact]
    public void An_attached_dialogue_dash_is_written_apart_so_each_speaker_gets_a_line()
    {
        Assert.Equal("- Who is it?\n- It's me.", EnglishText.Clean("-Who is it?\n-It's me."));
        // the translation of the flattened unit, rewrapped: one speaker per line
        Assert.Equal("- Vem är det där ute i mörkret?\n- Det är bara jag, öppna dörren.",
            CueBuilder.Wrap("- Vem är det där ute i mörkret? - Det är bara jag, öppna dörren."));
        Assert.Equal("-10 degrees tonight.", EnglishText.Clean("-10 degrees tonight."));   // a minus, not a dash
        Assert.Equal("- ♪ The nights are mine ♪\n- Dorothy.", EnglishText.Clean("-♪ The nights are mine ♪\n- Dorothy."));   // run 181
        Assert.Equal("- Är skyddsanordningen fortfarande aktuell?\n- Runt klockan.",   // 43 characters: still one speaker a line
            CueBuilder.Wrap("- Är skyddsanordningen fortfarande aktuell? - Runt klockan."));
    }
}

public class ItalicLinesTests
{
    [Fact]
    public void Italic_lines_are_translated_without_tags_and_come_back_italic()
    {
        var seen = new List<string>();
        var cues = new List<Cue> { new(1, 3, "Where are you going?"), new(3.2, 6, "<i>I knew then that he was lying.</i>"), new(6.2, 8, "Home.") };
        var o = CueTranslator.Translate(cues, t => { seen.AddRange(t); return t.Select(x => x.ToUpperInvariant()).ToArray(); });
        Assert.DoesNotContain(seen, s => s.Contains('<'));
        Assert.Equal(3, seen.Count);   // the italic line is a unit of its own
        Assert.Equal("WHERE ARE YOU GOING?", o[0].Text);
        Assert.Equal("<i>I KNEW THEN THAT HE WAS LYING.</i>", o[1].Text.Replace('\n', ' '));
        Assert.Equal("HOME.", o[2].Text);
    }

    [Fact]
    public void The_reader_marks_only_wholly_italic_lines()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-italic").FullName;
        try
        {
            var srt = Path.Combine(dir, "Film.en.srt");
            var lines = Enumerable.Range(0, 40).Select(i => i switch
            {
                3 => "<i>Long ago, on a desert world,</i>\n<i>a war began.</i>",
                5 => "He said <i>never</i> again.",
                _ => $"This is the line number {i} of the film's dialogue.",
            });
            File.WriteAllText(srt, string.Concat(lines.Select((l, i) => $"{i + 1}\n00:00:{i:00},000 --> 00:00:{i:00},900\n{l}\n\n")));
            var (got, why) = new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, srt, "Film.en.srt", false), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(got is not null, why);
            Assert.Equal("<i>Long ago, on a desert world,\na war began.</i>", got![3].Text);
            Assert.Equal("He said never again.", got[5].Text);   // italics inside a line: not marked
            Assert.Equal(1, got.Count(c => c.Text.StartsWith("<i>")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]   // run 316: read whole, a misnamed huge file would take the server's memory
    public async Task A_subtitle_file_too_large_to_be_one_is_skipped_unread()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-big").FullName;
        try
        {
            var srt = Path.Combine(dir, "Film.en.srt");
            using (var f = new FileStream(srt, FileMode.Create)) f.SetLength(EnglishText.Reader.MaxSrtBytes + 1);   // sparse: no real disk
            var (got, why) = await new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, srt, "Film.en.srt", false), null, CancellationToken.None);
            Assert.Null(got);
            Assert.Contains("too large to be a subtitle file", why);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SubtitleEncodingTests
{
    [FfmpegFact]
    public async Task A_utf16_vtt_file_is_read_instead_of_refused()
    {
        // run 267: ffmpeg refuses a UTF-16 .vtt ("Invalid data found when processing input")
        var dir = Directory.CreateTempSubdirectory("asubz-u16").FullName;
        try
        {
            var vtt = Path.Combine(dir, "Film.en.vtt");
            var body = "WEBVTT\n\n" + string.Concat(Enumerable.Range(0, 40).Select(i =>
                $"00:00:{i:00}.000 --> 00:00:{i:00}.900\n{(i == 2 ? "I don\u2019t know\u2026 caf\u00e9." : $"This is the line number {i} of the film.")}\n\n"));
            foreach (var enc in new System.Text.Encoding[] { new System.Text.UnicodeEncoding(false, true), new System.Text.UnicodeEncoding(true, true) })
            {
                await File.WriteAllBytesAsync(vtt, enc.GetPreamble().Concat(enc.GetBytes(body)).ToArray());
                var (got, why) = await new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                    new EnglishText(null, vtt, "Film.en.vtt", false), null, CancellationToken.None);
                Assert.True(got is not null, why);
                Assert.Equal("I don\u2019t know\u2026 caf\u00e9.", got![2].Text);
            }
            Assert.Single(Directory.GetFiles(dir));   // the UTF-8 copy is gone
        }
        finally { Directory.Delete(dir, true); }
    }

    [FfmpegFact]
    public async Task A_windows_1252_vtt_file_is_converted_by_ffmpeg_instead_of_refused()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-enc").FullName;
        try
        {
            var vtt = Path.Combine(dir, "Film.en.vtt");
            var body = "WEBVTT\n\n" + string.Concat(Enumerable.Range(0, 40).Select(i =>
                $"00:00:{i:00}.000 --> 00:00:{i:00}.900\n{(i == 2 ? "I don\u2019t know\u2026 caf\u00e9." : $"This is the line number {i} of the film.")}\n\n"));
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            await File.WriteAllBytesAsync(vtt, System.Text.Encoding.GetEncoding(1252).GetBytes(body));
            var (got, why) = await new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, vtt, "Film.en.vtt", false), null, CancellationToken.None);
            Assert.True(got is not null, why);
            Assert.Equal("I don\u2019t know\u2026 caf\u00e9.", got![2].Text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Decode_reads_utf8_utf16_and_windows_1252()
    {
        const string text = "I don\u2019t know\u2026 caf\u00e9 \u2013 \u201cyes\u201d";
        Assert.Equal(text, Srt.Decode(System.Text.Encoding.UTF8.GetBytes(text)));
        Assert.Equal(text, Srt.Decode(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(text)).ToArray()));
        Assert.Equal(text, Srt.Decode(System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes(text)).ToArray()));
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Assert.Equal(text, Srt.Decode(System.Text.Encoding.GetEncoding(1252).GetBytes(text)));
    }

    [Fact]
    public void A_windows_1252_srt_file_is_read_without_broken_characters()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-enc").FullName;
        try
        {
            var srt = Path.Combine(dir, "Film.en.srt");
            var body = string.Concat(Enumerable.Range(0, 40).Select(i =>
                $"{i + 1}\r\n00:00:{i:00},000 --> 00:00:{i:00},900\r\n{(i == 2 ? "I don\u2019t know\u2026 caf\u00e9." : $"This is the line number {i} of the film.")}\r\n\r\n"));
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            File.WriteAllBytes(srt, System.Text.Encoding.GetEncoding(1252).GetBytes(body));
            var (got, why) = new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, srt, "Film.en.srt", false), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(got is not null, why);
            Assert.Equal("I don\u2019t know\u2026 caf\u00e9.", got![2].Text);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class TopPlacementTests
{
    [Fact]
    public void Lines_at_the_top_are_translated_without_the_tag_and_go_back_to_the_top()
    {
        var seen = new List<string>();
        var cues = new List<Cue> { new(1, 3, "Where are you going?"), new(3.2, 6, "{\\an8}<i>I knew then that he was lying.</i>"), new(6.2, 8, "{\\an8}CORFU, GREECE") };
        var o = CueTranslator.Translate(cues, t => { seen.AddRange(t); return t.Select(x => x.ToUpperInvariant()).ToArray(); });
        Assert.DoesNotContain(seen, s => s.Contains('{') || s.Contains('<'));
        Assert.Equal("WHERE ARE YOU GOING?", o[0].Text);
        Assert.Equal("{\\an8}<i>I KNEW THEN THAT HE WAS LYING.</i>", o[1].Text.Replace('\n', ' '));
        Assert.Equal("{\\an8}CORFU, GREECE", o[2].Text);
        Assert.Equal("I knew.", Placement.Plain("{\\an8}<i>I knew.</i>"));
    }

    [Fact]
    public void The_reader_keeps_top_placement()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-top").FullName;
        try
        {
            var srt = Path.Combine(dir, "Film.en.srt");
            var lines = Enumerable.Range(0, 40).Select(i => i switch
            {
                3 => "{\\an8}CORFU, GREECE",
                4 => "{\\an8}<i>Long ago, on a desert world.</i>",
                5 => "{\\an2}At the bottom, as always.",
                _ => $"This is the line number {i} of the film's dialogue.",
            });
            File.WriteAllText(srt, string.Concat(lines.Select((l, i) => $"{i + 1}\n00:00:{i:00},000 --> 00:00:{i:00},900\n{l}\n\n")));
            var (got, why) = new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, srt, "Film.en.srt", false), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(got is not null, why);
            Assert.Equal("{\\an8}CORFU, GREECE", got![3].Text);
            Assert.Equal("{\\an8}<i>Long ago, on a desert world.</i>", got[4].Text);
            Assert.Equal("At the bottom, as always.", got[5].Text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]   // run 217: "LOVE IS BLIND: SWEDEN" in a .bench file became "SWEDEN"
    [InlineData("LOVE IS BLIND: SWEDEN", "LOVE IS BLIND: SWEDEN")]
    [InlineData("CHAPTER ONE: THE FALL", "CHAPTER ONE: THE FALL")]
    [InlineData("JOHN: Where are you?", "Where are you?")]
    [InlineData("JOHN: NO!", "NO!")]
    [InlineData("MAN ON RADIO: Stay inside.", "Stay inside.")]
    [InlineData("LOIS: [Singing]", "")]
    public void A_title_card_in_a_mixed_case_file_keeps_its_first_part(string line, string expected)
    {
        Assert.Equal(expected, EnglishText.Clean(line, mixedCase: true));
    }

    [Fact]
    public void In_a_file_in_capitals_a_long_label_still_goes()
    {
        Assert.Equal("STAY INSIDE.", EnglishText.Clean("MAN ON RADIO: STAY INSIDE."));
    }

    [Fact]   // run 219: run 217 judged the file by its raw lines, whose tags are lower case
    public void A_capitals_file_with_font_tags_still_loses_its_long_speaker_labels()
    {
        var dir = Path.Combine(Path.GetTempPath(), "asubz-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var srt = Path.Combine(dir, "Film.en.srt");
            var lines = Enumerable.Range(0, 40).Select(i => i == 3 ? "MAN ON RADIO: STAY INSIDE." : $"THIS IS LINE {i} OF THE FILM.");
            File.WriteAllText(srt, string.Concat(lines.Select((l, i) =>
                $"{i + 1}\n00:00:{i:00},000 --> 00:00:{i:00},900\n<font face=\"Arial\" color=\"#ffffff\">{l}</font>\n\n")));
            var (got, why) = new EnglishText.Reader("ffmpeg", dir).ReadAsync(Path.Combine(dir, "Film.mkv"),
                new EnglishText(null, srt, "Film.en.srt", false), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(got is not null, why);
            Assert.Equal("Stay inside.", got![3].Text);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>Run 278. Reads the settable <see cref="EnglishText.Reader.Timeout"/>: in the collection, so a test that changes it later can't race this one.</summary>
[Collection("Plugin.Instance")]
public class SubtitleReadLimitTests
{
    [Fact]
    public void A_large_file_gets_longer_to_have_its_subtitle_track_read()
    {
        var was = EnglishText.Reader.Timeout;
        Assert.Equal(TimeSpan.FromMinutes(10), was);
        Assert.Equal(was, EnglishText.Reader.LimitFor(0));
        Assert.Equal(was, EnglishText.Reader.LimitFor(-1));
        Assert.InRange(EnglishText.Reader.LimitFor(2_000_000_000).TotalMinutes, 11.6, 11.8);   // an episode: barely more
        Assert.InRange(EnglishText.Reader.LimitFor(60_000_000_000).TotalMinutes, 59, 61);    // a 4K remux: an hour, not 10 min
    }
}
