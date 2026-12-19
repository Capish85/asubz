using MediaBrowser.Model.Plugins;

namespace Asubz.Plugin.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Base URL of the Asubz engine (Python service).</summary>
    public string EngineUrl { get; set; } = "http://127.0.0.1:8765";

    /// <summary>Optional shared secret (engine env ASUBZ_API_KEY).</summary>
    public string EngineApiKey { get; set; } = string.Empty;

    public bool GenerateEnglish { get; set; } = true;
    public bool GenerateSwedish { get; set; } = true;
    public bool GenerateSpanish { get; set; } = true;

    /// <summary>Add ".asubz" to generated file names so they are recognisable (and never confused with human subs).</summary>
    public bool TagGeneratedFiles { get; set; } = true;

    /// <summary>Generate subtitles for newly added movies/episodes automatically (in the background, one at a time).</summary>
    public bool AutoProcessNewItems { get; set; } = true;

    /// <summary>Safety cap per scheduled run (0 = unlimited). Each item can take minutes of GPU time.</summary>
    public int MaxItemsPerRun { get; set; } = 0;

    /// <summary>Give up on one engine job after this many minutes.</summary>
    public int JobTimeoutMinutes { get; set; } = 120;
}
