using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Deep-dive run 6: AutoProcessor (in-place upgrades, duplicate events, copies that keep timestamps).</summary>
[Collection("Plugin.Instance")]
public class DeepDive6Tests
{
    private const string Srt = "1\n00:00:00,000 --> 00:00:01,000\nHi\n";

    private static (AutoProcessor Ap, Mock<ILibraryManager> Lib, SubtitleGenerator Gen) Setup()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { AutoProcessNewItems = true, GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false });
        var lib = new Mock<ILibraryManager>();
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        return (ap, lib, gen);
    }

    private static Movie Film(out string media)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-dd6").FullName;
        media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "first release");
        return new Movie { Id = Guid.NewGuid(), Path = media };
    }

    [Fact]
    public async Task A_video_upgraded_in_place_is_queued_when_its_subtitle_became_stale()
    {
        var (ap, lib, gen) = Setup();
        var item = Film(out var media);
        var srt = SubtitleNaming.PathFor(media, "en", Asubz.Plugin.Plugin.Instance!.Configuration.TagGeneratedFiles);
        File.WriteAllText(srt, Srt);
        gen.Generated.Record(srt, media, "en", Srt);
        await ap.StartAsync(CancellationToken.None);
        try
        {
            lib.Raise(l => l.ItemUpdated += null, lib.Object, new ItemChangeEventArgs { Item = item });
            Assert.Equal(0, ap.QueuedCount);   // our own refresh / a metadata edit: nothing stale

            File.WriteAllText(media, "a better release, same name");
            File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(1));
            lib.Raise(l => l.ItemUpdated += null, lib.Object, new ItemChangeEventArgs { Item = item });
            Assert.Equal(1, ap.QueuedCount);
        }
        finally { await ap.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public void The_same_item_is_queued_once_and_uses_the_burst_allowance_once()
    {
        var (ap, _, _) = Setup();
        var id = Guid.NewGuid();
        var t = DateTime.UtcNow;
        Assert.True(ap.TryQueue(id, t));
        for (var i = 0; i < 50; i++) Assert.False(ap.TryQueue(id, t));
        Assert.Equal(1, ap.QueuedCount);
        // the 49 repeats did not use up the allowance for other items
        Assert.All(Enumerable.Range(0, AutoProcessor.BurstLimit - 1), _ => Assert.True(ap.TryQueue(Guid.NewGuid(), t)));
    }

    [Fact]
    public void A_copy_that_keeps_old_timestamps_is_not_settled_while_it_grows()
    {
        var f = Path.GetTempFileName();
        File.WriteAllText(f, "part");
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));   // timestamp copied from the source
        var before = new FileInfo(f).Length;
        File.AppendAllText(f, " more");
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));
        Assert.True(AutoProcessor.IsSettled(new FileInfo(f), DateTime.UtcNow));       // the old check alone would start now
        Assert.False(AutoProcessor.IsStable(before, new FileInfo(f), DateTime.UtcNow));
        Assert.True(AutoProcessor.IsStable(new FileInfo(f).Length, new FileInfo(f), DateTime.UtcNow));
    }
}
