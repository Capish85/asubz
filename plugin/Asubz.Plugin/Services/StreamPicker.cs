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
