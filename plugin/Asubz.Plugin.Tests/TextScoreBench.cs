using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Runs the shipped text check over real subtitle files (one path per line in ASUBZ_TEXTSCORE_LIST) and writes
/// score, verdict and path to ASUBZ_TEXTSCORE_OUT. Deep-dive run 47.</summary>
public class TextScoreBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_TEXTSCORE_LIST", "ASUBZ_TEXTSCORE_OUT")]
    public void Score_real_files()
    {
        var lines = File.ReadAllLines(Environment.GetEnvironmentVariable("ASUBZ_TEXTSCORE_LIST")!)
            .Where(l => l.Length > 0)
            .Select(p => { var s = LanguageCheck.TextScore(File.ReadAllText(p)); return $"{(s is { } v ? v.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "-")}\t{(LanguageCheck.TextLooksForeign(File.ReadAllText(p)) ? "FOREIGN" : "ok")}\t{p}"; });
        File.WriteAllLines(Environment.GetEnvironmentVariable("ASUBZ_TEXTSCORE_OUT")!, lines);
        output.WriteLine("done");
    }
}
