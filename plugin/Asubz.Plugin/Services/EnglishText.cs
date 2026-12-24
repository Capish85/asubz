using System.Diagnostics;
using System.Text.RegularExpressions;
using Asubz.Plugin.Local;
using MediaBrowser.Model.Entities;

namespace Asubz.Plugin.Services;

/// <summary>An English text subtitle the video already has (a track in the file or a file beside it), used as the source
/// for the translations instead of a transcript of the audio: written by people, so the Swedish and Spanish start from
/// the right words (run 53).</summary>
/// <param name="FileIndex">The track's number inside the media file (for ffmpeg), or null for a file beside it.</param>
public sealed partial record EnglishText(int? FileIndex, string? ExternalPath, string Label, bool HearingImpaired)
{
    private static readonly HashSet<string> TextCodecs = new(StringComparer.OrdinalIgnoreCase)
        { "subrip", "srt", "ass", "ssa", "mov_text", "webvtt", "vtt", "text" };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt" };

    /// <summary>The best English text subtitle: not forced, not one of ours; one without sound descriptions (SDH) first,
    /// then the default track, then one inside the file. Null when there is none (image subtitles such as PGS can't be read).</summary>
    public static EnglishText? Pick(IReadOnlyList<MediaStream>? streams, string mediaPath, GeneratedStore? generated)
    {
        if (streams is null) return null;
        var numbering = streams.Select(s => (s.Index, s.IsExternal)).ToList();
        return streams
            .Where(s => s.Type == MediaStreamType.Subtitle && !s.IsForced && !NotDialogue(s, mediaPath))
            .Where(s => s.IsExternal
                ? s.Path is not null && TextExtensions.Contains(Path.GetExtension(s.Path)) && generated?.IsOurs(s.Path) != true
                  && !s.Path.Contains(".asubz.", StringComparison.OrdinalIgnoreCase)
                : s.Codec is not null && TextCodecs.Contains(s.Codec))
            .Where(s => (SubtitleNaming.Normalize(s.Language) ?? (s.IsExternal ? SubtitleNaming.FromFileName(s.Path, mediaPath) : null)) == "en")
            .Select(s =>
            {
                var hi = s.IsHearingImpaired || (s.Title ?? "").Contains("SDH", StringComparison.OrdinalIgnoreCase)
                         || (s.IsExternal && Regex.IsMatch(Path.GetFileName(s.Path!), @"\.(sdh|hi|cc)\.", RegexOptions.IgnoreCase));
                var label = s.IsExternal ? Path.GetFileName(s.Path!) : $"track {StreamPicker.FileIndex(s.Index, numbering)}" + (string.IsNullOrWhiteSpace(s.Title) ? "" : $" \"{s.Title}\"");
                return (Stream: s, Text: new EnglishText(s.IsExternal ? null : StreamPicker.FileIndex(s.Index, numbering), s.IsExternal ? s.Path : null, label, hi));
            })
            .OrderBy(x => x.Text.HearingImpaired).ThenByDescending(x => x.Stream.IsDefault).ThenBy(x => x.Stream.IsExternal)
            .Select(x => x.Text).FirstOrDefault();
    }

    /// <summary>An English text subtitle with only the foreign-language lines (flagged forced, or "forced" in its title or
    /// file name), or null. Their lines go into the translations where the dialogue subtitles have none.</summary>
    public static EnglishText? PickForced(IReadOnlyList<MediaStream>? streams, string mediaPath, GeneratedStore? generated)
    {
        if (streams is null) return null;
        var numbering = streams.Select(s => (s.Index, s.IsExternal)).ToList();
        return streams
            .Where(s => s.Type == MediaStreamType.Subtitle && (s.IsForced || IsForcedName(s, mediaPath)) && !NotForcedDialogue(s, mediaPath))
            .Where(s => s.IsExternal
                ? s.Path is not null && TextExtensions.Contains(Path.GetExtension(s.Path)) && generated?.IsOurs(s.Path) != true
                  && !s.Path.Contains(".asubz.", StringComparison.OrdinalIgnoreCase)
                : s.Codec is not null && TextCodecs.Contains(s.Codec))
            .Where(s => (SubtitleNaming.Normalize(s.Language) ?? (s.IsExternal ? SubtitleNaming.FromFileName(s.Path, mediaPath) : null)) == "en")
            .OrderByDescending(s => s.IsDefault).ThenBy(s => s.IsExternal)
            .Select(s => new EnglishText(s.IsExternal ? null : StreamPicker.FileIndex(s.Index, numbering), s.IsExternal ? s.Path : null,
                s.IsExternal ? Path.GetFileName(s.Path!) : $"track {StreamPicker.FileIndex(s.Index, numbering)}" + (string.IsNullOrWhiteSpace(s.Title) ? "" : $" \"{s.Title}\""), false))
            .FirstOrDefault();
    }

    private static string AfterVideoName(MediaStream s, string mediaPath)
    {
        var name = Path.GetFileNameWithoutExtension(s.Path!);
        var video = Path.GetFileNameWithoutExtension(mediaPath);
        return name.StartsWith(video, StringComparison.OrdinalIgnoreCase) ? name[video.Length..] : name;
    }

    private static bool IsForcedName(MediaStream s, string mediaPath) =>
        ForcedName().IsMatch(s.Title ?? "") || (s.IsExternal && s.Path is not null && ForcedName().IsMatch(AfterVideoName(s, mediaPath)));

    /// <summary>A track flagged forced that is not foreign-dialogue lines: commentary, karaoke, lyrics.</summary>
    private static bool NotForcedDialogue(MediaStream s, string mediaPath) =>
        CommentaryName().IsMatch(s.Title ?? "") || (s.IsExternal && s.Path is not null && CommentaryName().IsMatch(AfterVideoName(s, mediaPath)));

    [GeneratedRegex(@"(^|[^a-z])forced([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ForcedName();

    [GeneratedRegex(@"(^|[^a-z])(commentary|karaoke|lyrics|songs?)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CommentaryName();

    /// <summary>Tracks that aren't the dialogue though not flagged forced: many releases only say so in the title or the
    /// file name ("English (Forced)", "Signs & Songs", "Commentary"). A commentary track runs the whole film and passes
    /// every check, so the translations would have been of the commentary (run 60).</summary>
    public static bool NotDialogue(MediaStream s, string mediaPath)
    {
        if (NotDialogueName().IsMatch(s.Title ?? "")) return true;
        if (!s.IsExternal || s.Path is null) return false;
        // only the part after the video's own name: "Signs (2002).en.srt" is the film Signs, "Film.en.forced.srt" is forced
        var name = Path.GetFileNameWithoutExtension(s.Path);
        var video = Path.GetFileNameWithoutExtension(mediaPath);
        if (name.StartsWith(video, StringComparison.OrdinalIgnoreCase)) name = name[video.Length..];
        return NotDialogueName().IsMatch(name);
    }

    [GeneratedRegex(@"(^|[^a-z])(forced|signs?|songs?|commentary|karaoke|lyrics)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NotDialogueName();

    [GeneratedRegex(@"\{[^}]*\}")] private static partial Regex AssTag();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex HtmlTag();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")] private static partial Regex SoundDescription();
    [GeneratedRegex(@"^(-\s*)?[A-Z][A-Z0-9 .'\-]{0,24}:\s*")] private static partial Regex SpeakerLabel();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();

    /// <summary>A subtitle line as spoken words: formatting tags, sound descriptions ("[door closes]", "(laughs)") and
    /// speaker labels ("JOHN:") go; a dialogue dash stays. Empty when nothing is said.</summary>
    public static string Clean(string text)
    {
        var lines = new List<string>();
        // tags and sound descriptions over the whole cue first: run 81 found 792 descriptions over two lines in 225 of
        // the library's 1,389 English files ("(car door shuts," / "engine starts)"), which line by line were translated
        var whole = AssTag().Replace(text.Replace("\\N", "\n").Replace("\\n", "\n"), "");
        whole = SoundDescription().Replace(HtmlTag().Replace(whole, ""), "");
        foreach (var raw in whole.Split('\n'))
        {
            var l = raw;
            l = SpeakerLabel().Replace(l.Trim(), m => m.Groups[1].Value);
            l = Spaces().Replace(l, " ").Trim();
            if (l.Trim('-', ' ', '.', '…', '♪', '#').Length == 0) continue;
            lines.Add(l);
        }
        return string.Join('\n', lines);
    }

    /// <summary>Why these subtitles can't stand in for the dialogue, or null when they can.</summary>
    public static string? Unusable(IReadOnlyList<Cue> cues, long? runTimeTicks)
    {
        if (cues.Count < 30) return $"only {cues.Count} lines";
        if (runTimeTicks is > 0)
        {
            var minutes = TimeSpan.FromTicks(runTimeTicks.Value).TotalMinutes;
            if (cues.Count < 2 * minutes) return $"only {cues.Count} lines for {minutes:F0} minutes (forced or partial)";
            if (cues[^1].End < 0.5 * minutes * 60) return $"they end at {TimeSpan.FromSeconds(cues[^1].End):h\\:mm\\:ss}";
        }
        if (LanguageCheck.TextLooksForeign(Srt.Write(cues))) return "they don't read as English";
        return null;
    }

    /// <summary>Reads the subtitle (ffmpeg for a track inside the file or a non-SRT file), cleaned for translation.</summary>
    public sealed class Reader(string ffmpeg, string tempFolder)
    {
        public static TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

        public async Task<(List<Cue>? Cues, string Why)> ReadAsync(string mediaPath, EnglishText e, long? runTimeTicks, CancellationToken ct, Func<bool>? yieldWhen = null)
        {
            string text;
            try { text = await TextAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
                                          or System.ComponentModel.Win32Exception)
            {
                return (null, $"could not read them: {x.Message.Split('\n')[0]}");
            }
            var cues = Srt.Read(text).Select(c => new Cue(c.Start, c.End, Clean(c.Text))).Where(c => c.Text.Length > 0 && c.End > c.Start).ToList();
            var why = Unusable(cues, runTimeTicks);
            return why is null ? (cues, "") : (null, why);
        }

        /// <summary>A forced track's lines (a few, by design: not checked for covering the video). Null when unreadable.</summary>
        public async Task<List<Cue>?> ReadForcedAsync(string mediaPath, EnglishText e, CancellationToken ct, Func<bool>? yieldWhen = null)
        {
            try
            {
                var text = await TextAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false);
                return Srt.Read(text).Select(c => new Cue(c.Start, c.End, Clean(c.Text))).Where(c => c.Text.Length > 0 && c.End > c.Start).ToList();
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
                                          or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        /// <summary>How often a running subtitle read checks whether it should step aside.</summary>
        public static TimeSpan YieldCheck { get; set; } = TimeSpan.FromSeconds(5);

        private async Task<string> TextAsync(string mediaPath, EnglishText e, CancellationToken ct, Func<bool>? yieldWhen)
        {
            if (e.ExternalPath is { } file && Path.GetExtension(file).Equals(".srt", StringComparison.OrdinalIgnoreCase))
                return await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
            var tmp = Path.Combine(tempFolder, $"asubz-{Guid.NewGuid():N}.srt");
            try
            {
                var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "-v", "error", "-y", "-i", e.ExternalPath ?? mediaPath, "-map", e.ExternalPath is null ? $"0:{e.FileIndex}" : "0:s:0",
                             "-vn", "-an", "-dn", "-c:s", "srt", "-f", "srt", tmp })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
                AudioExtractor.LowerPriority(p);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(Timeout);
                var err = p.StandardError.ReadToEndAsync(limit.Token);
                try
                {
                    // an embedded track means reading the whole file over the network: step aside for a stream like the
                    // audio read does (pause while playing)
                    var exit = p.WaitForExitAsync(limit.Token);
                    while (!exit.IsCompleted)
                    {
                        await Task.WhenAny(exit, Task.Delay(YieldCheck, limit.Token)).ConfigureAwait(false);
                        limit.Token.ThrowIfCancellationRequested();
                        if (!exit.IsCompleted && yieldWhen?.Invoke() == true)
                        {
                            try { p.Kill(true); } catch { /* already gone */ }
                            try { p.WaitForExit(10000); } catch (InvalidOperationException) { }
                            throw new YieldException("someone started watching");
                        }
                    }
                    await exit.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { /* already gone */ }
                    try { p.WaitForExit(10000); } catch (InvalidOperationException) { }   // let go of tmp before it is deleted
                    if (ct.IsCancellationRequested) throw;
                    throw new TimeoutException($"ffmpeg took over {Timeout.TotalMinutes:F0} min");
                }
                if (p.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed ({p.ExitCode}): {await err.ConfigureAwait(false)}");
                return File.Exists(tmp) ? await File.ReadAllTextAsync(tmp, ct).ConfigureAwait(false) : "";
            }
            finally
            {
                SubtitleGenerator.TryDelete(tmp);
            }
        }
    }
}
