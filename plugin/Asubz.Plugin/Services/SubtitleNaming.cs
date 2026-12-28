namespace Asubz.Plugin.Services;

public static partial class SubtitleNaming
{
    /// <summary>Jellyfin 3-letter (ISO 639-2) codes seen on subtitle streams → our 2-letter codes.</summary>
    private static readonly Dictionary<string, string> Map = BuildMap();

    private static Dictionary<string, string> BuildMap()
    {
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in Local.Languages.All)
        {
            m[l.Code] = l.Code;
            foreach (var a in l.Aliases) m[a] = l.Code;
        }
        return m;
    }

    /// <summary>"eng", "en-US", "es-419" (Latin American Spanish), "sv_SE", "English" → "en"/"es"/"sv"; anything else → null.</summary>
    public static string? Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var t = language.Trim();
        if (Map.TryGetValue(t, out var v)) return v;
        var cut = t.IndexOfAny(new[] { '-', '_', ' ', '(' });   // region or script suffix
        return cut > 0 && Map.TryGetValue(t[..cut].Trim(), out v) ? v : null;
    }

    /// <summary>A subtitle stream's language: its tag; for a file beside the video its name; for an untagged track inside
    /// the video its title ("English SDH", "Swedish"), which was not looked at, so such a track was neither a source to
    /// translate from nor a reason to skip its language (run 228).</summary>
    public static string? Of(MediaBrowser.Model.Entities.MediaStream s, string mediaPath) =>
        Normalize(s.Language) ?? (s.IsExternal ? FromFileName(s.Path, mediaPath) : FromTitle(s.Title));

    /// <summary>A language named in full at the start of a title ("English SDH", "Spanish (Latin America)"); not a short
    /// code, since "HI" or "IT" in a title is a flag or a word, not Hindi or Italian.</summary>
    public static string? FromTitle(string? title)
    {
        var first = (title ?? "").Trim().Split(new[] { ' ', '(', '[', '-', '_' }, 2)[0];
        return first.Length >= 4 ? Normalize(first) : null;
    }

    /// <summary>The language in an external subtitle file's name: "Show S01E02.es-MX.srt" → "es". Jellyfin doesn't
    /// know tags such as es-MX: it leaves the language empty (the tag goes in the title), and for "es-MX.hi.srt"
    /// (hearing impaired) it takes "hi" for Hindi. The subtitle the user already has would otherwise not count and
    /// Asubz would make a second one.</summary>
    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "hi", "sdh", "cc", "forced", "foreign", "default", "full", "asubz" };

    /// <summary>A flag after the tag, or a number some tools add ("Film.de.2.srt"); "foreign" is Jellyfin's other
    /// forced flag (run 235: "Film.DE.foreign.srt" wasn't German).</summary>
    private static bool IsFlag(string p) => Flags.Contains(p) || (p.Length is > 0 and <= 2 && p.All(char.IsAsciiDigit));

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z]{2,3}([-_][A-Za-z0-9]{2,4})?$")]
    private static partial System.Text.RegularExpressions.Regex LanguageCode();

    public static string? FromFileName(string? subtitlePath, string mediaPath)
    {
        if (string.IsNullOrEmpty(subtitlePath)) return null;
        var name = Path.GetFileNameWithoutExtension(subtitlePath);
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        var afterStem = name.StartsWith(stem, StringComparison.OrdinalIgnoreCase);
        if (afterStem) name = name[stem.Length..];
        // the last language word: the tag follows the title, so a title word ("English.Teacher.S01E01.swe.srt" when the
        // names differ) mustn't win (run 63); flags after the tag (".hi", ".forced", ".sdh") aren't languages here
        var parts = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
        // only tags follow: "It.Follows.No.srt" beside "It.mkv" is another title, not Norwegian (run 127)
        afterStem &= parts.All(p => IsFlag(p.Trim()) || Normalize(p) is not null || LanguageCode().IsMatch(p.Trim()));
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var p = parts[i].Trim();
            if (IsFlag(p)) continue;
            // "It", "No", "De" as the last title word ("Stephen.King.It.srt"): not Italian, Norwegian, German; a tag is
            // written in lower case (run 117). After the video's own name nothing but tags follow, so "Film.DE.srt" is
            // German (run 123)
            if (Normalize(p) is { } lang)
                return afterStem || lang is "en" or "sv" or "es" || p.Length > 2 || p == p.ToLowerInvariant() ? lang : null;
            if (LanguageCode().IsMatch(p)) return null;   // another language's tag ("fr", "pt-BR"): not one of ours
        }
        return null;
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
