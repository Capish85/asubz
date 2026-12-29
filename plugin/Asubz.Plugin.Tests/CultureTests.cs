using System.Globalization;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 250: the server's language must not change what Asubz writes or how it reads names and numbers
/// (Swedish writes 0,5; Turkish upper-cases "i" to "İ"; Arabic has its own digits).</summary>
[Collection("culture")]
public class CultureTests
{
    private static string Everything()
    {
        var cues = new List<Cue> { new(1.5, 3.25, "Where is the station?"), new(4, 5.125, "<i>It's 10:30, İstanbul time.</i>") };
        var sync = new SubtitleSync.Result(-0.34, 1.0417, 0.63, 0.5, 1, 6);
        return string.Join("|", new[]
        {
            Srt.Write(cues), string.Join(";", Srt.Read(Srt.Write(cues)).Select(c => $"{c.Start.ToString(CultureInfo.InvariantCulture)}")),
            SubtitleSync.Note(sync, true), SubtitleSync.Note(sync, false),
            System.Text.Encoding.UTF8.GetString(SubtitleSync.Retime(System.Text.Encoding.UTF8.GetBytes(Srt.Write(cues)), sync)),
            string.Join(" ", ShotChangeReader.Args("v.mkv")),
            SubtitleNaming.FromFileName("/m/Film.SWE.srt", "/m/Film.mkv") ?? "-", SubtitleNaming.FromFileName("/m/Film.it.srt", "/m/Film.mkv") ?? "-",
            SubtitleNaming.Normalize("TUR") ?? "-", SubtitleNaming.Normalize("ita") ?? "-",
            StreamPicker.ReleaseLanguage("/m/Film.2021.FiNNiSH.1080p.mkv") ?? "-", StreamPicker.ReleaseLanguage("/m/Film.2021.LATiNO.mkv") ?? "-",
            EnglishText.SentenceCase("I THINK IT'S IN ISTANBUL, MR. SMITH. OK?"), EnglishText.Clean("JOHN: -Hi! (sighs)"),
            CueBuilder.Wrap("The station is closed tonight, so we will have to walk."),
        });
    }

    [Theory]
    [InlineData("sv-SE")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("de-DE")]
    public void The_servers_language_changes_nothing(string culture)
    {
        var (cur, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            var want = Everything();
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Equal(want, Everything());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (cur, ui); }
    }
}
