using System.Text.Json;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using Xunit;

namespace Asubz.Plugin.Tests;

/// <summary>Run 363: song lyrics are left out where a sound model hears singing; musicals keep them.</summary>
public class SongCheckTests
{
    private static Word W(double s, double e, string t) => new(s, e, t, 1, 0.9);

    [Fact]
    public void Words_inside_sung_phrases_are_left_out()
    {
        var words = new List<Word> { W(1, 1.5, "Hello."), W(10, 11, "Don't"), W(11.2, 12, "they"), W(12.1, 13, "know"), W(20, 20.5, "Right.") };
        Assert.Equal(new[] { "Hello.", "Right." }, Lyrics.Without(words, new List<(double A, double B)> { (10, 13) }).Select(w => w.Text));
        Assert.Equal(5, Lyrics.Without(words, new List<(double A, double B)>()).Count);
    }

    [Fact]   // run 364: the lyrics of subtitles read (a foreign film's English ones, burned-in text)
    public void Lyric_lines_of_a_text_are_left_out_and_the_dialogue_beside_them_kept()
    {
        var cues = new List<Cue>
        {
            new(1, 2, "♪ Don't they know ♪"),
            new(3, 4, "- Where is he?\n- ♪ it's the end of the world ♪"),
            new(5, 6, "We're #1 fans."),
            new(7, 8, "# Happy birthday #"),
            new(9, 10, "♪ ♪"),
            new(11, 12, "Two lines\nof dialogue."),
        };
        var left = Lyrics.WithoutMarked(cues);
        Assert.Equal(new[] { "Where is he?", "We're #1 fans.", "Two lines\nof dialogue." }, left.Select(c => c.Text));
        Assert.Equal(3, left[0].Start);
        Assert.Same(cues[5], left[2]);   // untouched cues stay as they are
    }

    [Fact]
    public void Musicals_keep_their_songs()
    {
        Assert.True(SubtitleGenerator.Musical(new Movie { Genres = new[] { "Drama", "Musical" } }));
        Assert.True(SubtitleGenerator.Musical(new Movie { Genres = new[] { "music" } }));
        Assert.False(SubtitleGenerator.Musical(new Movie { Genres = new[] { "Action", "Science Fiction" } }));
        Assert.False(SubtitleGenerator.Musical(new Movie()));
    }

    /// <summary>ASUBZ_CED_DIR: CED tiny's model.int8.onnx (or tiny.model.int8.onnx), its test sounds t1/t3 and t3.feats.json
    /// from the numpy reference the measurements used.</summary>
    [EnvFact("ASUBZ_CED_DIR")]
    public void The_features_and_scores_match_the_reference_the_measurements_used()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_CED_DIR")!;
        var pcm = Wav.ReadMono16k(Path.Combine(dir, "t3.wav"));
        var (feats, frames) = SongCheck.Features(pcm.Select(s => s / 32768f).ToArray());
        var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "t3.feats.json"))).RootElement;
        Assert.Equal(reference.GetProperty("frames").GetInt32(), frames);
        var first = reference.GetProperty("first").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var mid = reference.GetProperty("mid").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        for (var b = 0; b < 64; b++)
        {
            Assert.InRange(feats[b * frames] - first[b], -0.01, 0.01);
            Assert.InRange(feats[b * frames + frames / 2] - mid[b], -0.01, 0.01);
        }
        var model = File.Exists(Path.Combine(dir, "model.int8.onnx")) ? "model.int8.onnx" : "tiny.model.int8.onnx";
        using var check = new SongCheck(Path.Combine(dir, model), 2);
        Assert.InRange(check.Singing(pcm, 2), 0.7f, 0.76f);   // a cappella: 0.731 in the reference
        Assert.True(check.Singing(Wav.ReadMono16k(Path.Combine(dir, "t1.wav")), 2) < SongCheck.Threshold);   // a cat
        Assert.Single(check.Confirm(new List<(double A, double B)> { (2, 5) }, pcm, CancellationToken.None));
        Assert.Equal(0, check.Singing(new short[200], 0));
    }
}
