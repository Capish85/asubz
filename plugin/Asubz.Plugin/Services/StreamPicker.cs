namespace Asubz.Plugin.Services;

/// <summary>Minimal view of an audio stream so the choice can be unit-tested without Jellyfin types.</summary>
public sealed record AudioCandidate(int Index, string? Language, int Channels, bool IsDefault, string? Title, bool IsCommentaryFlag);

public static class StreamPicker
{
    private static readonly string[] CommentaryWords = { "commentary", "kommentar", "comentario", "audio description", "descriptive", "described", "visually impaired", "audiodescripción", "audiodescripcion", "syntolkning", "syntolkat" };

    public static bool LooksLikeCommentary(AudioCandidate c) =>
        c.IsCommentaryFlag || (c.Title is { Length: > 0 } t && CommentaryWords.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)));

    private static readonly HashSet<string> UnknownTags = new(StringComparer.OrdinalIgnoreCase) { "", "und", "unk", "mis", "mul", "zxx", "qaa" };

    /// <summary>true when the track's language tag is missing or says "undetermined".</summary>
    public static bool LanguageUnknown(AudioCandidate c) => c.Language is null || UnknownTags.Contains(c.Language.Trim());

    public static bool IsLanguage(AudioCandidate c, string lang) => SubtitleNaming.Normalize(c.Language) == lang;

    private static readonly HashSet<string> ReleaseLanguages = new(StringComparer.Ordinal)
    {
        "SWEDISH", "DANISH", "NORWEGIAN", "FINNISH", "ICELANDIC", "GERMAN", "FRENCH", "SPANISH", "ITALIAN", "DUTCH", "FLEMISH",
        "POLISH", "CZECH", "HUNGARIAN", "RUSSIAN", "UKRAINIAN", "PORTUGUESE", "TURKISH", "GREEK", "HEBREW", "ARABIC", "HINDI",
        "JAPANESE", "KOREAN", "CHINESE", "MANDARIN", "CANTONESE", "THAI",
    };

    /// <summary>Release-name words for a language that aren't its English name: French releases say TRUEFRENCH (French
    /// audio), Spanish ones CASTELLANO or LATINO (the Spanish dubs). Read as English, they were transcribed by an
    /// English-only model (run 237).</summary>
    private static readonly Dictionary<string, string> ReleaseAliases = new(StringComparer.Ordinal)
    {
        ["TRUEFRENCH"] = "French", ["CASTELLANO"] = "Spanish", ["LATINO"] = "Spanish",
    };

    private static readonly HashSet<string> MultiAudio = new(StringComparer.Ordinal) { "DL", "MULTI", "DUAL" };

    private static readonly HashSet<string> SubtitleWords = new(StringComparer.OrdinalIgnoreCase) { "SUB", "SUBS", "SUBBED", "SUBTITLES", "SUBTITLED", "HARDSUB" };

    /// <summary>The spoken language a release name gives, for audio tracks without a language tag: scene and P2P names
    /// carry the language, in capitals, only when it isn't English ("Springfloden.S01.SWEDISH.WEB-DL.720p"). Looks at
    /// the file name and the two folders above it. Title-case words don't count ("Swedish Dicks" is an English show),
    /// nor a language followed by SUBS (subtitles), nor NORDiC (English with Nordic subtitles).</summary>
    public static string? ReleaseLanguage(string mediaPath)
    {
        var names = new List<string> { Path.GetFileNameWithoutExtension(mediaPath) };
        var dir = Path.GetDirectoryName(mediaPath);
        for (var i = 0; i < 2 && !string.IsNullOrEmpty(dir); i++) { names.Add(Path.GetFileName(dir)); dir = Path.GetDirectoryName(dir); }
        foreach (var name in names)
        {
            var words = System.Text.RegularExpressions.Regex.Split(name, "[^A-Za-z]+").Where(w => w.Length > 0).ToArray();
            // "GERMAN.DL", "MULTi", "DUAL": more than one audio language, usually with English; the language named is
            // not the only one, so it says nothing about an untagged track (the speech check after transcribing still
            // catches a track that isn't English) (run 152)
            if (Enumerable.Range(0, words.Length).Any(j => MultiAudio.Contains(words[j].Replace('i', 'I'))
                    && !(words[j] == "DL" && j > 0 && words[j - 1].Equals("WEB", StringComparison.OrdinalIgnoreCase)))) continue;   // WEB-DL: a source
            for (var i = 0; i < words.Length; i++)
                // scene names write the tag in capitals, often with a small i ("SWEDiSH", "FiNNiSH"); a title word in
                // ordinary case ("Swedish") isn't a tag
            {
                var w = words[i].Replace('i', 'I');
                if ((ReleaseLanguages.Contains(w) || ReleaseAliases.ContainsKey(w)) && !(i + 1 < words.Length && SubtitleWords.Contains(words[i + 1].Replace('i', 'I'))))
                    return ReleaseAliases.TryGetValue(w, out var full) ? full : words[i][0] + words[i][1..].ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>The stream's number in the file itself, which ffmpeg's -map needs. Jellyfin numbers a video's external
    /// subtitle (and audio) files first and shifts the file's own streams up by that many: South Park S01E02 with
    /// .en.hi.srt and .sv.srt beside it has its audio at index 3 in Jellyfin, but at 1 in the file. Older Jellyfin
    /// versions numbered external files after the file's streams; then nothing is shifted.</summary>
    public static int FileIndex(int jellyfinIndex, IEnumerable<(int Index, bool External)> streams)
    {
        var all = streams.ToList();
        var internals = all.Where(s => !s.External).Select(s => s.Index).ToList();
        if (internals.Count == 0) return jellyfinIndex;
        var first = internals.Min();
        return jellyfinIndex - all.Count(s => s.External && s.Index < first);
    }

    /// <summary>Prefer real dialogue tracks: not commentary, then the wanted language (if any), then the default flag, then
    /// most channels (centre channel carries dialogue), then lowest index (usually the original mix).</summary>
    public static AudioCandidate? Pick(IEnumerable<AudioCandidate> streams, string? preferLanguage = null) =>
        streams
            .OrderBy(LooksLikeCommentary)
            .ThenByDescending(s => preferLanguage is not null && IsLanguage(s, preferLanguage))
            .ThenByDescending(s => s.IsDefault)
            .ThenByDescending(s => s.Channels)
            .ThenBy(s => s.Index)
            .FirstOrDefault();
}
