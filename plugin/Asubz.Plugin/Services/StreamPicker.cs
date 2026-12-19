namespace Asubz.Plugin.Services;

/// <summary>Minimal view of an audio stream so the choice can be unit-tested without Jellyfin types.</summary>
public sealed record AudioCandidate(int Index, string? Language, int Channels, bool IsDefault, string? Title, bool IsCommentaryFlag);

public static class StreamPicker
{
    private static readonly string[] CommentaryWords = { "commentary", "kommentar", "comentario", "audio description", "descriptive", "syntolkning" };

    public static bool LooksLikeCommentary(AudioCandidate c) =>
        c.IsCommentaryFlag || (c.Title is { Length: > 0 } t && CommentaryWords.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Prefer real dialogue tracks: not commentary, then default flag, then most channels (centre channel carries
    /// dialogue), then lowest index (usually the original mix).</summary>
    public static AudioCandidate? Pick(IEnumerable<AudioCandidate> streams) =>
        streams
            .OrderBy(LooksLikeCommentary)
            .ThenByDescending(s => s.IsDefault)
            .ThenByDescending(s => s.Channels)
            .ThenBy(s => s.Index)
            .FirstOrDefault();
}
