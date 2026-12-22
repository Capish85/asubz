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
        StartLog(applicationPaths.LogDirectoryPath);
        _ = Task.Run(TidyFolders);   // off the start-up path: deleting a few files is no reason to delay Jellyfin
    }

    private void TidyFolders()
    {
        try
        {
            if (Path.GetDirectoryName(typeof(Plugin).Assembly.Location) is not { Length: > 0 } dir) return;
            var r = PluginFolders.Tidy(dir, Version, Local.NativeLoader.Rid());
            if (r.Runtimes + r.Folders > 0)
                Logging.AsubzLog.Instance?.Info($"Tidied the plugins folder: {r.Runtimes} unused platform runtime(s), {r.Folders} old version folder(s), {r.Bytes / 1048576} MB freed");
            if (r.Newer is { } newer)
                Logging.AsubzLog.Instance?.Warn($"Asubz {newer} is installed, but Jellyfin loaded this older {Version}. " +
                    "Restart the Jellyfin service (not just the server from the dashboard) to load the newer one.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Logging.AsubzLog.Instance?.Warn("Could not tidy the plugins folder", e);
        }
    }

    private void StartLog(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            var log = new Logging.AsubzLog(directory);
            log.Configure(Configuration.LogMaxSizeMb, Configuration.LogMaxBackups);
            Logging.AsubzLog.Instance = log;
            log.Info($"Asubz {Version} loaded");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // no asubz.log; everything still goes to Jellyfin's server log
        }
    }

    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        base.UpdateConfiguration(configuration);
        Logging.AsubzLog.Instance?.Configure(Configuration.LogMaxSizeMb, Configuration.LogMaxBackups);   // no restart needed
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
