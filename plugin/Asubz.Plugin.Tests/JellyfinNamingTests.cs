using Asubz.Plugin.Services;
using Emby.Naming.Common;
using Emby.Naming.ExternalFiles;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Globalization;
using Moq;
using Xunit;

/// <summary>Our subtitle file names must be understood by Jellyfin's own external-file parser.</summary>
public class JellyfinNamingTests
{
    private static ExternalPathParser Parser()
    {
        var loc = new Mock<ILocalizationManager>();
        var cultures = new Dictionary<string, CultureDto>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new CultureDto("English", "English", "en", new[] { "eng" }),
            ["sv"] = new CultureDto("Swedish", "Swedish", "sv", new[] { "swe" }),
            ["es"] = new CultureDto("Spanish", "Spanish", "es", new[] { "spa" }),
        };
        loc.Setup(l => l.FindLanguageInfo(It.IsAny<string>()))
           .Returns((string s) => cultures.TryGetValue(s, out var c) ? c : null);
        return new ExternalPathParser(new NamingOptions(), loc.Object, DlnaProfileType.Subtitle);
    }

    [Theory]
    [InlineData("en", "eng")]
    [InlineData("sv", "swe")]
    [InlineData("es", "spa")]
    public void Tagged_name_is_parsed_with_language(string lang, string expected)
    {
        var path = SubtitleNaming.PathFor(Path.Combine("movies", "Foo (2020)", "Foo (2020).mkv"), lang, tag: true);
        var r = Parser().ParseFile(path, Path.GetFileNameWithoutExtension(path)[("Foo (2020)".Length)..]);  // as Jellyfin calls it
        Assert.NotNull(r);
        Assert.Equal(expected, r!.Language);
        Assert.False(r.IsForced);
        Assert.Equal("asubz", r.Title);   // shown in the player as e.g. "Swedish - asubz"
    }

    [Fact]
    public void Untagged_name_is_parsed_with_language()
    {
        var path = SubtitleNaming.PathFor(Path.Combine("tv", "Show", "Show S01E02.mp4"), "sv", tag: false);
        var r = Parser().ParseFile(path, Path.GetFileNameWithoutExtension(path)[("Show S01E02".Length)..]);
        Assert.Equal("swe", r!.Language);
    }
}
