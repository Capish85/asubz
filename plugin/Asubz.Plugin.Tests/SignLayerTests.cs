using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 242: a sign drawn in layers became the same line two or three times.</summary>
public class SignLayerTests
{
    [Fact]
    public void A_sign_drawn_in_layers_is_one_line()
    {
        var cues = new List<Cue>
        {
            new(10, 12, "KONOHA HOSPITAL"), new(10, 12, "KONOHA HOSPITAL"), new(10.001, 12.5, "KONOHA HOSPITAL"),
            new(10, 13, "Where is he?"),
            new(40, 41, "KONOHA HOSPITAL"),   // shown again later: its own line
            new(50, 51, "Yes."), new(50, 51, "Yes."),
        };
        var got = EnglishText.Layers(cues, c => c);
        Assert.Equal(new[] { "KONOHA HOSPITAL", "Where is he?", "KONOHA HOSPITAL", "Yes." }, got.Select(c => c.Text));
        Assert.Equal(12.5, got[0].End);
    }
}
