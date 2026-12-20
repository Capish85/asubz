using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using Xunit;

/// <summary>Deep-dive run 13: code matches what the README promises.</summary>
public class DeepDive13Tests
{
    [Fact]
    public void Multi_part_films_are_skipped_as_the_README_says()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-dd13").FullName;
        var cd1 = Path.Combine(dir, "Film-cd1.avi"); File.WriteAllText(cd1, "x");
        var cd2 = Path.Combine(dir, "Film-cd2.avi"); File.WriteAllText(cd2, "x");
        Assert.False(SubtitleGenerator.IsCandidate(new Movie { Path = cd1, AdditionalParts = new[] { cd2 } }));
        Assert.True(SubtitleGenerator.IsCandidate(new Movie { Path = cd1 }));
    }
}
