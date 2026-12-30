using System.Reflection;
using System.Text.RegularExpressions;
using Asubz.Plugin.Configuration;
using Xunit;

/// <summary>The settings page's script and markup stay in step with each other and with PluginConfiguration.</summary>
public class ConfigPageTests
{
    private static readonly string Html = ReadPage();

    private static string ReadPage()
    {
        using var s = typeof(PluginConfiguration).Assembly.GetManifestResourceStream("Asubz.Plugin.Configuration.config.html")
            ?? throw new InvalidOperationException("config.html is not embedded");
        return new StreamReader(s).ReadToEnd();
    }

    [Fact]
    public void Every_setting_the_page_saves_exists_in_the_configuration()
    {
        var props = typeof(PluginConfiguration).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToHashSet();
        var saved = Regex.Matches(Html, @"\bc\.([A-Z]\w+)\s*=").Select(m => m.Groups[1].Value).ToList();
        var checkboxes = Regex.Match(Html, @"var ids = \[([^\]]*)\]").Groups[1].Value.Split(',').Select(x => x.Trim().Trim('\'')).ToList();
        Assert.NotEmpty(saved); Assert.NotEmpty(checkboxes);
        Assert.All(saved.Concat(checkboxes), n => Assert.Contains(n, props));
        Assert.All(checkboxes, n => Assert.Contains($"id=\"{n}\"", Html));
    }

    /// <summary>Run 288: one quality line without a share (null) threw in toFixed and left the whole list empty.</summary>
    [Fact]
    public void The_quality_list_copes_with_a_line_without_a_share()
    {
        var page = Html;
        var at = page.IndexOf("(v.UnsureShare * 100).toFixed", StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Contains("v.UnsureShare == null ?", page[Math.Max(0, at - 80)..at]);
    }

    [Fact]
    public void Every_element_the_script_looks_up_is_on_the_page()
    {
        var wanted = Regex.Matches(Html, @"q\('#(\w+)'\)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(wanted);
        Assert.All(wanted, id => Assert.Contains($"id=\"{id}\"", Html));
        var tabs = Regex.Matches(Html, @"class=""az-tab-btn[^""]*"" data-tab=""(\w+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(6, tabs.Count);
        Assert.All(tabs, t => Assert.Contains($"class=\"az-tab{(t == "overview" ? " az-active" : "")}\" data-tab=\"{t}\"", Html));
    }
}
