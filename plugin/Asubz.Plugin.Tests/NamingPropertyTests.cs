using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 253: whatever the video is called, the file Asubz writes is read back as its language (else it would
/// not count, and the language was made again on every run).</summary>
public class NamingPropertyTests
{
    private static readonly string[] Words = { "It", "No", "De", "English", "Swedish", "Teacher", "Follows", "Fr", "the", "2021", "1080p",
        "S01E02", "(2020)", "[x265]", "HI", "sdh", "Forced", "es-MX", "pt-BR", "Ä", "Café", "da", "fi", "nl", "Spanish", "Norsk", "it", "no", "a" };

    [Fact]
    public void What_Asubz_writes_is_read_as_its_language()
    {
        var rnd = new Random(253);
        var langs = Asubz.Plugin.Local.Languages.All.Select(l => l.Code).ToList();
        for (var run = 0; run < 20000; run++)
        {
            var n = rnd.Next(1, 7);
            var sep = rnd.Next(3) switch { 0 => ".", 1 => " ", _ => "_" };
            var stem = string.Join(sep, Enumerable.Range(0, n).Select(_ => Words[rnd.Next(Words.Length)]));
            var media = Path.Combine(Path.GetTempPath(), "lib", stem + (rnd.Next(2) == 0 ? ".mkv" : ".mp4"));
            var lang = langs[rnd.Next(langs.Count)];
            var tag = rnd.Next(2) == 0;
            var sub = SubtitleNaming.PathFor(media, lang, tag);
            Assert.True(SubtitleNaming.FromFileName(sub, media) == lang, $"{Path.GetFileName(sub)} beside {Path.GetFileName(media)}");
            Assert.Equal(tag, SubtitleNaming.IsAsubzFile(sub));
        }
    }

    [Fact]
    public void Names_other_tools_give_are_read_as_their_language()
    {
        var rnd = new Random(2531);
        var all = Asubz.Plugin.Local.Languages.All.ToList();
        string[] flags = { "", ".forced", ".SDH", ".hi", ".cc", ".default", ".2", ".foreign" };
        for (var run = 0; run < 20000; run++)
        {
            var n = rnd.Next(1, 7);
            var stem = string.Join(".", Enumerable.Range(0, n).Select(_ => Words[rnd.Next(Words.Length)]));
            var media = Path.Combine(Path.GetTempPath(), "lib", stem + ".mkv");
            var l = all[rnd.Next(all.Count)];
            var names = new List<string> { l.Code, l.Code.ToUpperInvariant(), l.Code + "-" + (rnd.Next(2) == 0 ? "XX" : "419") };
            names.AddRange(l.Aliases.Where(a => a.Length >= 3));
            var tagText = names[rnd.Next(names.Count)];
            var sub = Path.Combine(Path.GetDirectoryName(media)!, $"{stem}.{tagText}{flags[rnd.Next(flags.Length)]}.srt");
            Assert.True(SubtitleNaming.FromFileName(sub, media) == l.Code, $"{Path.GetFileName(sub)} beside {Path.GetFileName(media)}: {SubtitleNaming.FromFileName(sub, media) ?? "none"}");
        }
    }
}
