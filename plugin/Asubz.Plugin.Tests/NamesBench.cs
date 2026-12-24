using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Name fixing, run by hand: words of ASUBZ_NAMES_WORDS (AccuracyBench output) fixed with the roles in
/// ASUBZ_NAMES_ROLES (| separated); word matches against the official subtitles ASUBZ_NAMES_REF (json [start,end,text]).</summary>
public class NamesBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_NAMES_WORDS", "ASUBZ_NAMES_ROLES", "ASUBZ_NAMES_REF")]
    public void Fix_names()
    {
        var words = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_NAMES_WORDS")!))!
            .Select(w => new Word(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString()!, 1, w[3].GetDouble())).ToList();
        var refs = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_NAMES_REF")!))!
            .Select(r => (A: r[0].GetDouble(), B: r[1].GetDouble(), T: r[2].GetString()!)).ToList();
        var names = Names.FromRoles(Environment.GetEnvironmentVariable("ASUBZ_NAMES_ROLES")!.Split('|'));
        output.WriteLine("names: " + string.Join(", ", names));
        var fixedWords = Names.Fix(words, names);
        static string N(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        int Hits(List<Word> ws) => refs.Sum(r =>
        {
            var got = ws.Where(w => w.Start > r.A - 0.5 && w.End < r.B + 0.5).Select(w => N(w.Text)).ToList();
            return r.T.Split(' ').Select(N).Count(x => x.Length > 0 && got.Remove(x));
        });
        output.WriteLine($"official words matched: {Hits(words)} -> {Hits(fixedWords)}");
        var changes = fixedWords.Where(f => !words.Any(w => w.Start == f.Start && w.Text == f.Text))
            .Select(f => $"{string.Join(' ', words.Where(w => w.Start >= f.Start && w.End <= f.End).Select(w => w.Text))} -> {f.Text}").ToList();
        output.WriteLine($"{changes.Count} changes: " + string.Join("; ", changes.GroupBy(c => c).Select(g => $"{g.Key} ×{g.Count()}")));
    }
}
