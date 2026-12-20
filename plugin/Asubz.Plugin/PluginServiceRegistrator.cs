using Asubz.Plugin.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Asubz.Plugin;

public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SubtitleGenerator>();
        serviceCollection.AddSingleton<ItemRefresher>();
        serviceCollection.AddSingleton<WorkGate>();
        serviceCollection.AddSingleton<AutoProcessor>();   // also used by the API ("Generate now")
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<AutoProcessor>());
    }
}
