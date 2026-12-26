using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;
/// <summary>Run 186: every subtitle name Asubz writes (each language, tagged or not, beside the video or in the
/// metadata folder) is read back as its language, whatever the video is called.</summary>
public class OwnNamesReadBackTests(ITestOutputHelper o)
{
    [Fact]
    public void Every_name_asubz_writes_reads_back_as_its_language()
    {
        string[] langs = { "en", "sv", "es", "no", "nb", "da", "fi", "de", "fr", "nl", "it" };
        string[] stems = { "Film (2020)", "It", "Stephen.King.It", "Film.DE", "The.Office.US.S01E01", "Show S01E02.es-MX", "No", "De.Mo", "Film.en", "Film.2020.1080p.WEB-DL", "English.Teacher.S01E01", "Hi", "Show - S01E01 - SV", "a.b.c", "Film.sv.forced", "x" };
        var bad = new List<string>();
        foreach (var s in stems) foreach (var l in langs) foreach (var tag in new[] { false, true }) foreach (var folder in new string?[] { null, "/config/metadata/library/ab/abcdef" })
        {
            var media = Path.Combine("/media", s + ".mkv");
            var p = SubtitleNaming.PathFor(media, l, tag, folder);
            var got = SubtitleNaming.FromFileName(p, media);
            var want = SubtitleNaming.Normalize(l);
            if (got != want) bad.Add($"{Path.GetFileName(p)} -> {got ?? "null"} (want {want})");
        }
        foreach (var b in bad.Take(20)) o.WriteLine("  " + b);
        Assert.Empty(bad);
    }
}
