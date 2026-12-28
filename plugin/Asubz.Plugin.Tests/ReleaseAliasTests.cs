using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 237: TRUEFRENCH, CASTELLANO and LATINO releases were taken for English.</summary>
public class ReleaseAliasTests
{
    [Theory]
    [InlineData("/m/Film.2021.TRUEFRENCH.1080p.WEB.x264.mkv", "French")]
    [InlineData("/m/Film.2021.CASTELLANO.1080p.BluRay.mkv", "Spanish")]
    [InlineData("/tv/Show/Show.S01E01.LATiNO.WEB-DL.mkv", "Spanish")]
    [InlineData("/m/Latino Review (2020)/Latino Review (2020).mkv", null)]   // a title word, not a tag
    public void Release_words_for_a_language_count(string path, string? want)
    {
        Assert.Equal(want, StreamPicker.ReleaseLanguage(path));
        if (want is not null) Assert.NotNull(Spoken.Find(want));
    }
}
