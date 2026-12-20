using Asubz.Plugin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Asubz.Plugin;

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        _paths = applicationPaths;
    }

    private readonly IApplicationPaths _paths;

    /// <summary>Jellyfin's temp folder (often on a bigger disk than /tmp in Docker), else the system one.</summary>
    public string TempFolder
    {
        get
        {
            var t = _paths.TempDirectory;
            if (string.IsNullOrEmpty(t)) return Path.GetTempPath();
            try { Directory.CreateDirectory(t); return t; } catch (Exception) { return Path.GetTempPath(); }
        }
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Asubz";

    public override Guid Id => Guid.Parse("6f1c2a4e-3b7d-4c55-9a0e-5d8b1e2f7a10");

    public override string Description => "Generates English, Swedish and Spanish subtitles from audio.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            DisplayName = "Asubz",
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.config.html",
            // listed in the dashboard's plugin menu (as Jellyfink is), not only under Plugins → Asubz
            EnableInMainMenu = true,
            MenuIcon = "subtitles"
        };
    }
}
