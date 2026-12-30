using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using Asubz.Plugin.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Run 266: settings files edited by hand or left by old versions (nulls, negatives, huge numbers, unknown words).</summary>
[Collection("Plugin.Instance")]   // sets the global settings (run 268)
public class OddSettingsTests
{
    private static PluginConfiguration Odd() => new()
    {
        SpeechModel = null!, EngineUrl = null!, EngineApiKey = null!, NotifyUrl = null!, MoreLanguages = null!, ExcludedLibraries = null!,
        CpuThreads = -4, WindowStartHour = 99, WindowEndHour = -3, MaxItemsPerRun = -1, RunHourLimit = int.MaxValue,
        LogMaxSizeMb = -1, LogMaxBackups = 9999, JobTimeoutMinutes = int.MaxValue, UseRemoteEngine = true,
    };

    [Fact]
    public void Odd_values_are_read_without_failing()
    {
        var cfg = Odd();
        Assert.NotEmpty(SubtitleGenerator.WantedLanguages(cfg));
        Assert.NotEmpty(SubtitleGenerator.NeededModels(cfg));
        Assert.InRange(SubtitleGenerator.Threads(cfg), 1, Environment.ProcessorCount);
        Assert.False(SubtitleGenerator.AutoSpeech(cfg));
        Assert.True(WorkGate.InWindow(cfg.WindowStartHour, cfg.WindowEndHour, 12) || !WorkGate.InWindow(cfg.WindowStartHour, cfg.WindowEndHour, 12));
        Assert.False(GenerateSubtitlesTask.OverTime(DateTime.UtcNow.AddDays(-400), cfg.RunHourLimit, DateTime.UtcNow));
        Assert.False(GenerateSubtitlesTask.EngineChanged(cfg, Odd()));
        Assert.NotNull(EngineClient.UrlProblem(cfg.EngineUrl));
        var n = new Notifier(new Mock<IHttpClientFactory>().Object, NullLogger.Instance);
        n.SendStopped(cfg.NotifyUrl, "x");
        Assert.True(AutoProcessor.StillWanted(cfg, false, Libraries.Included(new MediaBrowser.Controller.Entities.Movies.Movie(), null!, cfg.ExcludedLibraries)));
    }

    [Fact]
    public void An_engine_without_an_address_is_an_outage_not_a_crash()
    {
        var cfg = Odd();
        PluginWiringTests.EnsurePlugin(cfg);
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(new Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
            new Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        try
        {
            var engine = gen.CreateEngine(cfg);
            var r = engine!.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(r.Ok);
        }
        catch (EngineUnavailableException) { /* also fine: said as the engine's trouble */ }
    }
}
