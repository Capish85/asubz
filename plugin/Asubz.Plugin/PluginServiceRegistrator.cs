using Asubz.Plugin.Logging;
using Asubz.Plugin.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin;

public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Asubz's classes log to Jellyfin's server log and to asubz.log; only these closed types are replaced, so
        // every other plugin and Jellyfin itself keep their normal loggers
        Tee<SubtitleGenerator>(serviceCollection);
        Tee<AutoProcessor>(serviceCollection);
        Tee<WorkGate>(serviceCollection);
        Tee<Tasks.GenerateSubtitlesTask>(serviceCollection);
        Tee<Tasks.CheckSubtitlesTask>(serviceCollection);
        Tee<Providers.AsubzSubtitleProvider>(serviceCollection);

        serviceCollection.AddSingleton<SubtitleGenerator>();
        serviceCollection.AddSingleton<ItemRefresher>();
        serviceCollection.AddSingleton<WorkGate>();
        serviceCollection.AddSingleton<AutoProcessor>();   // also used by the API ("Generate now")
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<AutoProcessor>());
    }

    private static void Tee<T>(IServiceCollection services) =>
        services.AddSingleton<ILogger<T>>(sp => new TeeLogger<T>(sp.GetRequiredService<ILoggerFactory>()));
}
