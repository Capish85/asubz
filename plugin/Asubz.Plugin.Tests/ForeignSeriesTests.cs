using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Run 296: untagged episodes of a series whose untagged episodes weren't English are skipped unread.</summary>
public class ForeignSeriesTests
{
    private static SubtitleGenerator Gen() => new(new Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
        new Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);

    private static readonly AudioCandidate Untagged = new(1, null, 2, true, null, false);
    private static readonly AudioCandidate Japanese = new(1, "jpn", 2, true, null, false);
    private static readonly AudioCandidate English = new(1, "eng", 2, true, null, false);

    [Fact]
    public void After_three_foreign_untagged_episodes_the_rest_are_skipped_unread()
    {
        using var gen = Gen();
        var series = Guid.NewGuid();
        Episode Ep(int n) => new() { Id = Guid.NewGuid(), SeriesId = series, Path = $"One_Piece_{n}.mkv" };
        for (var n = 831; n < 833; n++) { gen.NoteForeignEpisode(Ep(n)); Assert.Null(gen.ForeignSeries(Ep(900), Untagged)); }
        gen.NoteForeignEpisode(Ep(833));
        Assert.Contains("3 other untagged episodes", gen.ForeignSeries(Ep(900), Untagged));
        Assert.Null(gen.ForeignSeries(Ep(900), English));    // tagged English: handled as usual
        Assert.Null(gen.ForeignSeries(Ep(900), Japanese));   // tagged: the tag decides, as before
        Assert.Null(gen.ForeignSeries(new Episode { Id = Guid.NewGuid(), SeriesId = Guid.NewGuid(), Path = "Other.mkv" }, Untagged));   // another series
        var film = new Movie { Id = Guid.NewGuid(), Path = "Film.mkv" };
        gen.NoteForeignEpisode(film); gen.NoteForeignEpisode(film); gen.NoteForeignEpisode(film);
        Assert.Null(gen.ForeignSeries(film, Untagged));   // films have no series
    }

    [Fact]
    public void An_episode_skipped_for_its_series_is_heard_once_after_an_update()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-fs").FullName;
        var media = Path.Combine(dir, "One_Piece_900.mkv"); File.WriteAllText(media, "v");
        var state = Directory.CreateTempSubdirectory("asubz-fs-state").FullName;
        using (var gen = Gen())
        {
            var series = Guid.NewGuid();
            for (var n = 0; n < 3; n++) gen.NoteForeignEpisode(new Episode { Id = Guid.NewGuid(), SeriesId = series, Path = $"e{n}.mkv" });
            new FailureStore(state, "0.6.5.0").RecordPermanent(media, gen.ForeignSeries(new Episode { Id = Guid.NewGuid(), SeriesId = series, Path = media }, Untagged)!);
        }
        Assert.True(new FailureStore(state, "0.6.5.0").ShouldSkip(media));
        Assert.False(new FailureStore(state, "0.6.6.0").ShouldSkip(media));   // updated: heard once
        // a verdict on its own audio stays as it was
        var heard = Path.Combine(dir, "One_Piece_831.mkv"); File.WriteAllText(heard, "v");
        new FailureStore(state, "0.6.5.0").RecordPermanent(heard, "the speech doesn't sound like English (61 % of the letters are not Latin script)");
        Assert.True(new FailureStore(state, "0.6.6.0").ShouldSkip(heard));
    }
}

