namespace Asubz.Plugin.Services;

public static class SubtitleNaming
{
    /// <summary>Jellyfin 3-letter (ISO 639-2) codes seen on subtitle streams → our 2-letter codes.</summary>
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "en", ["en"] = "en", ["swe"] = "sv", ["sv"] = "sv", ["sve"] = "sv", ["spa"] = "es", ["es"] = "es", ["esp"] = "es",
        ["english"] = "en", ["swedish"] = "sv", ["svenska"] = "sv", ["spanish"] = "es", ["español"] = "es", ["espanol"] = "es", ["castellano"] = "es",
    };

    /// <summary>"eng", "en-US", "es-419" (Latin American Spanish), "sv_SE", "English" → "en"/"es"/"sv"; anything else → null.</summary>
    public static string? Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var t = language.Trim();
        if (Map.TryGetValue(t, out var v)) return v;
        var cut = t.IndexOfAny(new[] { '-', '_', ' ', '(' });   // region or script suffix
        return cut > 0 && Map.TryGetValue(t[..cut].Trim(), out v) ? v : null;
    }

    /// <summary>The language in an external subtitle file's name: "Show S01E02.es-MX.srt" → "es". Jellyfin doesn't
    /// know tags such as es-MX: it leaves the language empty (the tag goes in the title), and for "es-MX.hi.srt"
    /// (hearing impaired) it takes "hi" for Hindi. The subtitle the user already has would otherwise not count and
    /// Asubz would make a second one.</summary>
    public static string? FromFileName(string? subtitlePath, string mediaPath)
    {
        if (string.IsNullOrEmpty(subtitlePath)) return null;
        var name = Path.GetFileNameWithoutExtension(subtitlePath);
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        if (name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) name = name[stem.Length..];
        return name.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(Normalize).FirstOrDefault(l => l is not null);
    }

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
