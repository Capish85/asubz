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
        serviceCollection.AddHostedService<AutoProcessor>();
    }
}
