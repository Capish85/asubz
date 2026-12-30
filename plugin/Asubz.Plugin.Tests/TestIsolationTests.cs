using System.Text.RegularExpressions;
using Xunit;

/// <summary>Run 269: tests that change the plugin's global settings must run one at a time (the "Plugin.Instance"
/// collection). Two classes outside it raced the queue tests and made Linux CI fail now and then (run 268).</summary>
public class TestIsolationTests
{
    private static string TestSources()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var here = Path.Combine(d.FullName, "plugin", "Asubz.Plugin.Tests");
            if (Directory.Exists(here)) return here;
            if (d.Name == "Asubz.Plugin.Tests" && Directory.GetFiles(d.FullName, "*.cs").Length > 0) return d.FullName;
        }
        throw new DirectoryNotFoundException("test sources not found");
    }

    [Fact]
    public void Every_class_that_sets_the_global_settings_is_in_the_collection()
    {
        var bad = new List<string>();
        foreach (var file in Directory.GetFiles(TestSources(), "*.cs"))
        {
            if (Path.GetFileName(file) == nameof(TestIsolationTests) + ".cs") continue;
            var lines = File.ReadAllLines(file);
            var starts = lines.Select((l, i) => (l, i)).Where(x => Regex.IsMatch(x.l, @"^public (sealed |static )?class \w+")).Select(x => x.i).ToList();
            for (var k = 0; k < starts.Count; k++)
            {
                var end = k + 1 < starts.Count ? starts[k + 1] : lines.Length;
                var body = string.Join('\n', lines[starts[k]..end]);
                if (!body.Contains("EnsurePlugin(", StringComparison.Ordinal) || Regex.IsMatch(lines[starts[k]], @"class PluginWiringTests\b")) continue;
                var attrs = new List<string>();
                for (var j = starts[k] - 1; j >= 0 && (lines[j].StartsWith('[') || lines[j].StartsWith("///")); j--) attrs.Add(lines[j]);
                if (!attrs.Any(a => a.Contains("Collection(\"Plugin.Instance\")", StringComparison.Ordinal)))
                    bad.Add($"{Path.GetFileName(file)}: {Regex.Match(lines[starts[k]], @"class (\w+)").Groups[1].Value}");
            }
        }
        Assert.True(bad.Count == 0, "outside [Collection(\"Plugin.Instance\")]: " + string.Join(", ", bad));
    }
}
