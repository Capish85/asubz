namespace Asubz.Plugin.Services;

public static class SubtitleNaming
{
    /// <summary>Jellyfin 3-letter (ISO 639-2) codes seen on subtitle streams → our 2-letter codes.</summary>
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "en", ["en"] = "en", ["swe"] = "sv", ["sv"] = "sv", ["sve"] = "sv", ["spa"] = "es", ["es"] = "es", ["esp"] = "es",
    };

    public static string? Normalize(string? language) =>
        language is not null && Map.TryGetValue(language.Trim(), out var v) ? v : null;

    /// <summary>"/movies/Foo (2020)/Foo (2020).mkv" + "sv" → "/movies/Foo (2020)/Foo (2020).sv.asubz.srt".</summary>
    /// <param name="folder">Write into this folder instead of the video's (Jellyfin's metadata folder for read-only media).</param>
    public static string PathFor(string mediaPath, string lang, bool tag, string? folder = null)
    {
        var dir = folder ?? Path.GetDirectoryName(mediaPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        return Path.Combine(dir, tag ? $"{stem}.{lang}.asubz.srt" : $"{stem}.{lang}.srt");
    }

    public static bool IsAsubzFile(string path) => path.EndsWith(".asubz.srt", StringComparison.OrdinalIgnoreCase);
}
