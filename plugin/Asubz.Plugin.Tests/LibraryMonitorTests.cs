using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Run 36: each subtitle Asubz wrote into a movie folder made Jellyfin re-scan the whole movie library a minute
/// later. Jellyfin's folder watcher is now told about the write (as Jellyfin's own subtitle downloads do).</summary>
[Collection("Plugin.Instance")]
public class LibraryMonitorTests
{
    [Fact]
    public async Task The_folder_watcher_ignores_the_subtitle_files_Asubz_writes()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-monitor").FullName;
        var media = Path.Combine(dir, "Film (2026).mkv");
        File.WriteAllBytes(media, new byte[16]);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var monitor = new Mock<ILibraryMonitor>(MockBehavior.Strict);
        var calls = new List<string>();
        monitor.Setup(m => m.ReportFileSystemChangeBeginning(It.IsAny<string>())).Callback<string>(p => calls.Add("begin " + Path.GetFileName(p)));
        monitor.Setup(m => m.ReportFileSystemChangeComplete(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((p, refresh) => calls.Add($"done {Path.GetFileName(p)} refresh={refresh}"));
        var cfg = new PluginConfiguration();
        PluginWiringTests.EnsurePlugin(cfg);
        using var gen = new SubtitleGenerator(Mock.Of<IMediaSourceManager>(), Mock.Of<IMediaEncoder>(), Mock.Of<IHttpClientFactory>(),
            NullLogger<SubtitleGenerator>.Instance, monitor.Object);

        var dest = await gen.WriteSubtitleAsync(item, "sv", "1\n00:00:01,000 --> 00:00:02,000\nHej\n", cfg, CancellationToken.None);

        Assert.NotNull(dest);
        Assert.True(File.Exists(dest));
        var name = Path.GetFileName(dest);
        Assert.Equal(new[] { $"begin {name}.tmp", $"begin {name}", $"done {name}.tmp refresh=False", $"done {name} refresh=False" }, calls);
    }
}
