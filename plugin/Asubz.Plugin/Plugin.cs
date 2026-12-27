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
        KeepSpeechModelOfOlderInstall();
        _ = Task.Run(TidyFolders);   // off the start-up path: deleting a few files is no reason to delay Jellyfin
    }

    /// <summary>Settings saved before the speech model was a setting (0.6.0.0) have no SpeechModel, and the default
    /// became "auto" in run 138's release: such an install keeps Parakeet, what it ran so far, instead of switching to
    /// Cohere (910 MB download, 1.8 GB more on disk, slower) on update. A fresh install has no settings file yet.</summary>
    private void KeepSpeechModelOfOlderInstall()
    {
        try
        {
            var file = ConfigurationFilePath;
            if (!File.Exists(file) || !LacksSpeechModel(File.ReadAllText(file))) return;
            Configuration.SpeechModel = "parakeet";
            SaveConfiguration();
            Logging.AsubzLog.Instance?.Info("Settings from an older version: the speech model stays Parakeet (Automatic can be chosen on the Engine tab)");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Logging.AsubzLog.Instance?.Warn("Could not check the saved speech model", e);
        }
    }

    public static bool LacksSpeechModel(string settingsXml) =>
        settingsXml.Contains("<PluginConfiguration", StringComparison.Ordinal) && !settingsXml.Contains("<SpeechModel", StringComparison.Ordinal);

    private void TidyFolders()
    {
        try
        {
            if (Path.GetDirectoryName(typeof(Plugin).Assembly.Location) is not { Length: > 0 } dir) return;
            var r = PluginFolders.Tidy(dir, Version, Local.NativeLoader.Rid(), Id);
            if (r.Runtimes + r.Folders > 0)
                Logging.AsubzLog.Instance?.Info($"Tidied the plugins folder: {r.Runtimes} unused platform runtime(s), {r.Folders} old version folder(s), {r.Bytes / 1048576} MB freed");
            if (r.Marked > 0)
                Logging.AsubzLog.Instance?.Info($"{r.Marked} old version folder(s) are still in use and marked for Jellyfin to delete; " +
                    "restart the Jellyfin service (not just the server from the dashboard) to remove them");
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
