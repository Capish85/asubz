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
