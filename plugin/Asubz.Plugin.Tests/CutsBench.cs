using System.Globalization;
using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Shot changes, run by hand: cue edges of the official subtitles (ASUBZ_CUTS_REF json) and of cues built from
/// ASUBZ_CUTS_WORDS, against the cut times in ASUBZ_CUTS (one per line), inside ASUBZ_CUTS_RANGE ("from,to" s).</summary>
public class CutsBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_CUTS", "ASUBZ_CUTS_REF", "ASUBZ_CUTS_WORDS", "ASUBZ_CUTS_RANGE")]
    public void Cue_edges_near_cuts()
    {
        var range = Environment.GetEnvironmentVariable("ASUBZ_CUTS_RANGE")!.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        var cuts = File.ReadAllLines(Environment.GetEnvironmentVariable("ASUBZ_CUTS")!).Where(l => l.Trim().Length > 0).Select(l => double.Parse(l, CultureInfo.InvariantCulture)).ToList();
        var refs = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_CUTS_REF")!))!
            .Select(r => new Cue(r[0].GetDouble(), r[1].GetDouble(), r[2].GetString()!)).Where(c => c.Start >= range[0] && c.End <= range[1]).ToList();
        var words = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_CUTS_WORDS")!))!
            .Select(w => new Word(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString()!, 1, w[3].GetDouble())).Where(w => w.Start >= range[0] && w.End <= range[1]).ToList();
        var ours = CueBuilder.Build(words);
        void Show(string name, List<Cue> cues)
        {
            // an edge "crosses" a cut when the cut is inside the cue less than 0.5 s from that edge
            int startsNear = cues.Count(c => cuts.Any(k => k > c.Start && k - c.Start < 0.5 && k < c.End));
            int endsNear = cues.Count(c => cuts.Any(k => k < c.End && c.End - k < 0.5 && k > c.Start));
            int startOn = cues.Count(c => cuts.Any(k => Math.Abs(k - c.Start) < 0.05)), endOn = cues.Count(c => cuts.Any(k => Math.Abs(k - c.End) < 0.1));
            output.WriteLine($"{name}: {cues.Count} cues; start on a cut {startOn}, end on a cut {endOn}; cut just after the start {startsNear}, just before the end {endsNear}");
        }
        Show("official", refs);
        Show("ours", ours);
        foreach (var hold in new[] { 0.3, 0.6, 1.0, 1.5 }) Show($"ours snapped, hold {hold}", ShotChanges.Snap(ours, cuts, hold));
    }

    [EnvFact("ASUBZ_CUTS_VIDEO")]
    public async Task Reader_finds_cuts()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cuts = await Asubz.Plugin.Services.ShotChangeReader.ReadAsync("ffmpeg", Environment.GetEnvironmentVariable("ASUBZ_CUTS_VIDEO")!, CancellationToken.None);
        output.WriteLine($"{cuts.Count} cuts in {sw.Elapsed.TotalSeconds:F1} s; first {string.Join(", ", cuts.Take(5).Select(c => c.ToString("F2")))}");
    }
}
