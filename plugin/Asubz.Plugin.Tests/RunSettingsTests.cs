using Asubz.Plugin.Configuration;
using Asubz.Plugin.Tasks;
using Xunit;

/// <summary>Run 260: a scheduled run used the engine it started with, whatever was chosen meanwhile.</summary>
public class RunSettingsTests
{
    [Fact]
    public void A_different_engine_is_noticed_and_nothing_else_counts()
    {
        var builtIn = new PluginConfiguration { UseRemoteEngine = false, EngineUrl = "http://a:8765" };
        var gpu = new PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://a:8765", EngineApiKey = "k" };
        Assert.True(GenerateSubtitlesTask.EngineChanged(builtIn, gpu));
        Assert.True(GenerateSubtitlesTask.EngineChanged(gpu, builtIn));
        Assert.True(GenerateSubtitlesTask.EngineChanged(gpu, new PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://b:8765", EngineApiKey = "k" }));
        Assert.True(GenerateSubtitlesTask.EngineChanged(gpu, new PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://a:8765", EngineApiKey = "new" }));
        Assert.False(GenerateSubtitlesTask.EngineChanged(gpu, new PluginConfiguration { UseRemoteEngine = true, EngineUrl = " HTTP://a:8765 ", EngineApiKey = "k", GenerateSpanish = true }));
        // the URL left in the box while the built-in engine is used changes nothing
        Assert.False(GenerateSubtitlesTask.EngineChanged(builtIn, new PluginConfiguration { UseRemoteEngine = false, EngineUrl = "http://c:1" }));
    }
}
