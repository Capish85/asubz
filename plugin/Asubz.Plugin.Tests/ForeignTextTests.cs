using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 46: subtitles 0.5.4 made from Japanese audio (untagged, or tagged English by the release) read as
/// "Kimio Yobukato mote atogolo daio." They are found by their text and removed with their translations.</summary>
public class ForeignTextTests
{
    private const string Gibberish = "Masamano Saibo Isha Guna Di Kenba Oto not a spice teshimai. Gisella Fueta So Kodi, Zanen " +
        "Nanga Rasono Kokoloniwa Kinjits to Hui in Sarateshimata Yetoku Du Maja Kin Satono Genin Chuni Hatewa Ombuno Monotachino " +
        "Nato Kalamo Yukukmi Samazokushte Solon Shinkok Nanoa. Kimio Yobukato mote atogolo daio. Oh, oh no, Shregum Sandoma Momugaro Trinigash. ";
    private const string English = "So I went down to the station and asked them about it, and they said the train was late again. " +
        "Honestly, I don't know why we keep doing this. We could just drive to Boston on Friday and see Mike there. " +
        "Yeah, but then who's going to look after the dog? You know how she gets when we leave her alone for a weekend. ";

    private static string Srt(string text, int repeat)
    {
        var lines = string.Concat(Enumerable.Repeat(text, repeat)).Split(' ');
        var sb = new System.Text.StringBuilder();
        for (int i = 0, n = 1; i < lines.Length; i += 8, n++)
            sb.Append($"{n}\n00:00:{n % 60:00},000 --> 00:00:{n % 60:00},900\n{string.Join(' ', lines.Skip(i).Take(8))}\n\n");
        return sb.ToString();
    }

    [Fact]
    public void English_and_gibberish_fall_on_either_side_of_the_threshold()
    {
        Assert.InRange(LanguageCheck.TextScore(Srt(English, 6))!.Value, 0, 0.09);
        Assert.True(LanguageCheck.TextScore(Srt(Gibberish, 6)) > 0.3);
        Assert.False(LanguageCheck.TextLooksForeign(Srt(English, 6)));
        Assert.True(LanguageCheck.TextLooksForeign(Srt(Gibberish, 6)));
        Assert.Null(LanguageCheck.TextScore(Srt(Gibberish, 1)));   // too short to judge
    }

    [Fact]
    public void A_gibberish_English_subtitle_is_removed_with_its_translations_but_edited_files_and_other_videos_stay()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-foreign").FullName;
        var store = new GeneratedStore(Path.Combine(dir, "data"));
        string Make(string video, string lang, string text)
        {
            var media = Path.Combine(dir, video + ".mkv");
            if (!File.Exists(media)) File.WriteAllBytes(media, new byte[8]);
            var sub = Path.Combine(dir, $"{video}.{lang}.asubz.srt");
            File.WriteAllText(sub, text); store.Record(sub, media, lang, text);
            return sub;
        }
        var en = Make("Anime 01", "en", Srt(Gibberish, 6));
        var sv = Make("Anime 01", "sv", "svensk text");
        var es = Make("Anime 01", "es", "texto");
        File.AppendAllText(es, "\nfixed by hand");   // edited: never touched
        var good = Make("Show S01E01", "en", Srt(English, 6));
        var goodSv = Make("Show S01E01", "sv", "svensk text");

        var removed = store.RemoveForeign(LanguageCheck.TextLooksForeign);

        Assert.Equal(new[] { Path.Combine(dir, "Anime 01.mkv") }, removed);
        Assert.False(File.Exists(en) || File.Exists(sv));
        Assert.True(File.Exists(es) && File.Exists(good) && File.Exists(goodSv));
    }
}
