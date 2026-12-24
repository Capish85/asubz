using Xunit;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;

namespace Asubz.Plugin.Tests;

/// <summary>Run 117: more target languages.</summary>
public class LanguagesTests
{
    [Theory]
    [InlineData("nor", "no")] [InlineData("nob", "no")] [InlineData("Norwegian", "no")] [InlineData("dan", "da")] [InlineData("fin", "fi")]
    [InlineData("ger", "de")] [InlineData("deu", "de")] [InlineData("fre", "fr")] [InlineData("fra", "fr")] [InlineData("dut", "nl")]
    [InlineData("ita", "it")] [InlineData("de-AT", "de")] [InlineData("fr-CA", "fr")] [InlineData("swe", "sv")] [InlineData("spa", "es")]
    [InlineData("por", null)] [InlineData("jpn", null)]
    public void Jellyfin_codes_map_to_our_languages(string code, string? expected) => Assert.Equal(expected, SubtitleNaming.Normalize(code));

    [Theory]
    [InlineData("Film (2020).de.srt", "de")] [InlineData("Film (2020).no.forced.srt", "no")] [InlineData("Film (2020).it.srt", "it")]
    [InlineData("Stephen.King.It.srt", null)] [InlineData("No.srt", null)] [InlineData("Film (2020).pt-BR.srt", null)]
    public void Language_tags_in_file_names(string file, string? expected) => Assert.Equal(expected, SubtitleNaming.FromFileName("/m/" + file, "/m/Film (2020).mkv"));

    [Fact]
    public void Picked_languages_are_wanted_in_a_fixed_order()
    {
        var cfg = new PluginConfiguration { GenerateSpanish = false, MoreLanguages = new[] { "it", "NO", "xx", "de" } };
        Assert.Equal(new[] { "en", "sv", "no", "de", "it" }, SubtitleGenerator.WantedLanguages(cfg));
        Assert.Equal(new[] { "en", "sv", "es" }, SubtitleGenerator.WantedLanguages(new PluginConfiguration { MoreLanguages = null! }));
    }

    [Fact]
    public void Every_language_has_a_pinned_model()
    {
        foreach (var l in Languages.All.Skip(1))
        {
            var m = ModelStore.Translation(l.Code);
            Assert.Contains("/resolve/", m.BaseUrl);
            Assert.All(m.Files, f => Assert.Matches("^[0-9a-f]{64}$", f.Sha256));
            Assert.Contains(m.Files, f => f.Name == "encoder_model_int8.onnx");
            Assert.Contains(m.Files, f => f.Name == "decoder_model_merged_int8.onnx");
        }
        Assert.Equal("nob", ModelStore.TranslationToken("no"));
        Assert.Null(ModelStore.TranslationToken("de"));
        Assert.Equal(Languages.All.Length - 1, Languages.All.Skip(1).Select(l => ModelStore.Translation(l.Code).Key).Distinct().Count());
    }

    [Fact]
    public void The_settings_page_offers_every_more_language()
    {
        var html = File.ReadAllText(Path.GetFullPath("../../../../Asubz.Plugin/Configuration/config.html"));
        foreach (var l in Languages.More) Assert.Contains($"data-lang=\"{l.Code}\"", html);
    }

    /// <summary>Each new model, loaded the way the plugin stores it, translates a line into the right language.</summary>
    [EnvFact("ASUBZ_MODELS_BENCH")]
    public void Each_new_model_translates()
    {
        var root = Environment.GetEnvironmentVariable("ASUBZ_MODELS_BENCH")!;
        var expect = new Dictionary<string, (string Dir, string Word)>
        {
            ["de"] = ("opus-de", "Haus"), ["fr"] = ("opus-fr", "maison"), ["da"] = ("opus-da", "hus"), ["fi"] = ("opus-fi", "talo"),
            ["nl"] = ("opus-nl", "huis"), ["it"] = ("opus-it", "casa"), ["no"] = ("tcbig-gmq", "hus"),
        };
        foreach (var (lang, (dir, word)) in expect)
        {
            using var mt = new OpusMt(Path.Combine(root, dir), 4, ModelStore.TranslationToken(lang));
            var t = mt.Translate("My house is very old.");
            Assert.Contains(word, t, StringComparison.OrdinalIgnoreCase);
        }
        using var nb = new OpusMt(Path.Combine(root, "tcbig-gmq"), 4, "nob");
        using var da = new OpusMt(Path.Combine(root, "tcbig-gmq"), 4, "dan");
        Assert.NotEqual(nb.Translate("I don't know what you want from me."), da.Translate("I don't know what you want from me."));
        Assert.Throws<InvalidDataException>(() => new OpusMt(Path.Combine(root, "opus-de"), 1, "nob"));
    }
}
