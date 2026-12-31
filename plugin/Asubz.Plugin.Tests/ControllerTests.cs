using Asubz.Plugin.Api;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

[Collection("Plugin.Instance")]   // Plugin.Instance is global: tests that set it must not run in parallel
public class ControllerTests
{
    private static (AsubzController C, SubtitleGenerator G) Make(string engineUrl = "http://127.0.0.1:9")
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { UseRemoteEngine = true, EngineUrl = engineUrl });
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var g = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        return (new AsubzController(g, null!, null!), g);
    }

    [Fact]
    public void Controller_is_admin_only()
    {
        var a = (AuthorizeAttribute)Attribute.GetCustomAttribute(typeof(AsubzController), typeof(AuthorizeAttribute))!;
        Assert.Equal("RequiresElevation", a.Policy);
    }

    [Fact]
    public void Lists_and_clears_failures()
    {
        var (c, g) = Make();
        var f = Path.GetTempFileName();
        g.Failures.Clear();
        for (var i = 0; i < 3; i++) g.Failures.RecordFailure(f, "ffmpeg failed");
        var list = Assert.IsAssignableFrom<IEnumerable<AsubzController.FailureDto>>(((OkObjectResult)c.GetFailures().Result!).Value).ToList();
        var dto = Assert.Single(list, x => x.Path == f);
        Assert.True(dto.Skipped);
        Assert.Equal(1, ((OkObjectResult)c.ClearFailures(f).Result!).Value);
        Assert.False(g.Failures.ShouldSkip(f));
    }

    [Fact]   // run 311: one row's library lookup failing must not break the list
    public void A_failed_library_lookup_leaves_that_row_without_buttons()
    {
        var (_, g) = Make();
        g.Failures.Clear();
        var bad = Path.Combine(Path.GetTempPath(), "asubz-bad.mkv"); var good = Path.Combine(Path.GetTempPath(), "asubz-good.mkv");
        g.Failures.RecordFailure(bad, "x"); g.Failures.RecordFailure(good, "y");
        var lib = new Mock<ILibraryManager>();
        var film = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = good };
        lib.Setup(l => l.FindByPath(bad, false)).Throws(new InvalidOperationException("database is locked"));
        lib.Setup(l => l.FindByPath(good, false)).Returns(film);
        var c = new AsubzController(g, null!, null!, null, lib.Object);
        var list = Assert.IsAssignableFrom<IEnumerable<AsubzController.FailureDto>>(((OkObjectResult)c.GetFailures().Result!).Value).ToList();
        Assert.Null(Assert.Single(list, x => x.Path == bad).ItemId);
        Assert.Equal(film.Id, Assert.Single(list, x => x.Path == good).ItemId);
        g.Failures.Clear();
    }

    [Fact]
    public async Task Reports_unreachable_engine()
    {
        var (c, _) = Make();
        var r = (OkObjectResult)(await c.EngineHealth(CancellationToken.None)).Result!;
        Assert.Contains("ok = False", r.Value!.ToString());
    }

    [Fact]
    public async Task An_api_key_that_cannot_be_sent_is_reported_not_thrown()
    {
        var (c, _) = Make();
        Asubz.Plugin.Plugin.Instance!.Configuration.EngineApiKey = "abc\tdef";   // a pasted tab inside the key
        try
        {
            var r = (OkObjectResult)(await c.EngineHealth(CancellationToken.None)).Result!;
            Assert.Contains("ok = False", r.Value!.ToString());
            Assert.Contains("API key", r.Value!.ToString());
        }
        finally { Asubz.Plugin.Plugin.Instance!.Configuration.EngineApiKey = ""; }
    }
}
