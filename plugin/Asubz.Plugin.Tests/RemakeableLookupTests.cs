using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

[Collection("Plugin.Instance")]
public class RemakeableLookupTests
{
    [Fact]   // run 328: one lookup that threw broke the whole "Check made subtitles"
    public void A_video_that_cannot_be_looked_up_is_kept_and_the_others_are_remade()
    {
        var cfg = new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var dir = Directory.CreateTempSubdirectory("asubz-remakeable").FullName;
        try
        {
            var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object,
                new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
            var good = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Good.mkv") };
            var bad = Path.Combine(dir, "Bad.mkv");
            File.WriteAllText(good.Path, "video"); File.WriteAllText(bad, "video");
            var lib = new Mock<ILibraryManager>();
            lib.Setup(l => l.FindByPath(good.Path, false)).Returns(good);
            lib.Setup(l => l.FindByPath(bad, false)).Throws(new InvalidOperationException("database is locked"));
            var found = new[]
            {
                new SubtitleCheck.Finding(Path.Combine(dir, "Bad.sv.srt"), bad, "sv", "it has no subtitle lines"),
                new SubtitleCheck.Finding(Path.Combine(dir, "Good.sv.srt"), good.Path, "sv", "it has no subtitle lines"),
            };
            var r = SubtitleCheck.Remakeable(found, cfg, lib.Object, gen);
            Assert.Equal(good.Path, Assert.Single(r).Media);
        }
        finally { Directory.Delete(dir, true); }
    }
}
