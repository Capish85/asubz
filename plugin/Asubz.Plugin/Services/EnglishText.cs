using System.Diagnostics;
using System.Text.RegularExpressions;
using Asubz.Plugin.Local;
using MediaBrowser.Model.Entities;

namespace Asubz.Plugin.Services;

/// <summary>An English text subtitle the video already has (a track in the file or a file beside it), used as the source
/// for the translations instead of a transcript of the audio: written by people, so the Swedish and Spanish start from
/// the right words (run 53).</summary>
/// <param name="FileIndex">The track's number inside the media file (for ffmpeg), or null for a file beside it.</param>
/// <param name="Image">Blu-ray image subtitles (PGS), read with the on-screen text reader.</param>
public sealed partial record EnglishText(int? FileIndex, string? ExternalPath, string Label, bool HearingImpaired, bool Image = false)
{
    private static readonly HashSet<string> ImageCodecs = new(StringComparer.OrdinalIgnoreCase) { "pgssub", "hdmv_pgs_subtitle", "pgs" };

    private static bool IsImage(MediaStream s) =>
        s.IsExternal ? s.Path is not null && Path.GetExtension(s.Path).Equals(".sup", StringComparison.OrdinalIgnoreCase)
                     : s.Codec is not null && ImageCodecs.Contains(s.Codec);

    private static bool Readable(MediaStream s, GeneratedStore? generated) =>
        IsImage(s) || (s.IsExternal
            ? s.Path is not null && TextExtensions.Contains(Path.GetExtension(s.Path)) && generated?.IsOurs(s.Path) != true
              && !s.Path.Contains(".asubz.", StringComparison.OrdinalIgnoreCase)
            : s.Codec is not null && TextCodecs.Contains(s.Codec));

    private static readonly HashSet<string> TextCodecs = new(StringComparer.OrdinalIgnoreCase)
        { "subrip", "srt", "ass", "ssa", "mov_text", "webvtt", "vtt", "text" };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt" };

    /// <summary>The best English subtitle: not forced, not one of ours; text before images (Blu-ray PGS, read with the
    /// on-screen text reader: 99.4 % of the words of Dune's text track), then one without sound descriptions (SDH),
    /// then the default track, then one inside the file. Null when there is none (DVD VobSub images can't be read).</summary>
    public static EnglishText? Pick(IReadOnlyList<MediaStream>? streams, string mediaPath, GeneratedStore? generated)
    {
        if (streams is null) return null;
        var numbering = streams.Select(s => (s.Index, s.IsExternal)).ToList();
        return streams
            .Where(s => s.Type == MediaStreamType.Subtitle && !s.IsForced && !NotDialogue(s, mediaPath))
            .Where(s => Readable(s, generated))
            .Where(s => SubtitleNaming.Of(s, mediaPath) == "en")
            .Select(s =>
            {
                // "English (CC)", "Hearing Impaired" in the title too: only "SDH" was looked for (run 238)
                var hi = s.IsHearingImpaired || (s.Title ?? "").Contains("SDH", StringComparison.OrdinalIgnoreCase) || HiTitle().IsMatch(s.Title ?? "")
                         || (s.IsExternal && Regex.IsMatch(Path.GetFileName(s.Path!), @"\.(sdh|hi|cc)\.", RegexOptions.IgnoreCase));
                var label = s.IsExternal ? Path.GetFileName(s.Path!) : $"track {StreamPicker.FileIndex(s.Index, numbering)}" + (string.IsNullOrWhiteSpace(s.Title) ? "" : $" \"{s.Title}\"");
                return (Stream: s, Text: new EnglishText(s.IsExternal ? null : StreamPicker.FileIndex(s.Index, numbering), s.IsExternal ? s.Path : null,
                    label + (IsImage(s) ? " (images)" : ""), hi, IsImage(s)));
            })
            .OrderBy(x => x.Text.Image).ThenBy(x => x.Text.HearingImpaired).ThenByDescending(x => x.Stream.IsDefault).ThenBy(x => x.Stream.IsExternal)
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
            .Where(s => Readable(s, generated))
            .Where(s => SubtitleNaming.Of(s, mediaPath) == "en")
            .OrderBy(IsImage).ThenByDescending(s => s.IsDefault).ThenBy(s => s.IsExternal)
            .Select(s => new EnglishText(s.IsExternal ? null : StreamPicker.FileIndex(s.Index, numbering), s.IsExternal ? s.Path : null,
                s.IsExternal ? Path.GetFileName(s.Path!) : $"track {StreamPicker.FileIndex(s.Index, numbering)}" + (string.IsNullOrWhiteSpace(s.Title) ? "" : $" \"{s.Title}\""), false, IsImage(s)))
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
        // "Full (Dialogue, Signs & Songs)": the whole dialogue that also has the signs, not a signs track (run 238)
        var title = s.Title ?? "";
        if (NotDialogueName().IsMatch(title) && !(FullName().IsMatch(title) && !ForcedName().IsMatch(title) && !CommentaryWord().IsMatch(title))) return true;
        if (!s.IsExternal || s.Path is null) return false;
        // only the part after the video's own name: "Signs (2002).en.srt" is the film Signs, "Film.en.forced.srt" is forced
        var name = Path.GetFileNameWithoutExtension(s.Path);
        var video = Path.GetFileNameWithoutExtension(mediaPath);
        if (name.StartsWith(video, StringComparison.OrdinalIgnoreCase)) name = name[video.Length..];
        return NotDialogueName().IsMatch(name);
    }

    [GeneratedRegex(@"(^|[^a-z])(forced|signs?|songs?|commentary|karaoke|lyrics)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NotDialogueName();

    [GeneratedRegex(@"(^|[^a-z])(full|dialogue|dialog)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex FullName();

    [GeneratedRegex(@"(^|[^a-z])(commentary|karaoke)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CommentaryWord();

    [GeneratedRegex(@"(^|[^a-z])(cc|hearing[ -]impaired)([^a-z]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HiTitle();

    [GeneratedRegex(@"\{[^}]*\}")] private static partial Regex AssTag();
    [GeneratedRegex(@"^\s*\{\\an[789]\}")] private static partial Regex TopTag();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex HtmlTag();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")] private static partial Regex SoundDescription();
    // not a time ("AT 10:30" in captions written in capitals lost "AT 10:", run 164): the colon is not followed by a digit
    [GeneratedRegex(@"^(-\s*)?[A-Z][A-Z0-9 .'\-]{0,24}:(?!\d)\s*")] private static partial Regex SpeakerLabel();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"^>{2,3}\s*")] private static partial Regex CaptionSpeaker();
    [GeneratedRegex(@"^\s*(<i>[^<]*(<(?!/?i>)[^<]*)*</i>\s*)+$", RegexOptions.IgnoreCase)] private static partial Regex WhollyItalic();
    [GeneratedRegex(@"^-(?=[\p{L}""'¿¡♪♫#])")] private static partial Regex AttachedDash();
    [GeneratedRegex(@"(?<![\p{L}'’\d])m(\s+-?\d+(\.\d+)?){2}(\s+([mnlbspc]|-?\d+(\.\d+)?)(?![\p{L}\d]))*")] private static partial Regex AssDrawing();

    /// <summary>A subtitle line as spoken words: formatting tags, sound descriptions ("[door closes]", "(laughs)") and
    /// speaker labels ("JOHN:") go; a dialogue dash stays. Empty when nothing is said.</summary>
    /// <param name="mixedCase">The file is written in mixed case: a line all in capitals after a label of two or more
    /// words is a title card ("LOVE IS BLIND: SWEDEN", "CHAPTER ONE: THE FALL"), not a speaker and his words (run 217:
    /// it was cut to "SWEDEN"). In a file in capitals every line looks like that, so labels go as before.</param>
    public static string Clean(string text, bool mixedCase = false)
    {
        var lines = new List<string>();
        // tags and sound descriptions over the whole cue first: run 81 found 792 descriptions over two lines in 225 of
        // the library's 1,389 English files ("(car door shuts," / "engine starts)"), which line by line were translated
        // ASS's hard space "\h": ffmpeg passes it through as two characters ("Wait\hhere"), which reached the
        // translations as one made-up word (run 153)
        var whole = AssTag().Replace(text.Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " "), "");
        whole = SoundDescription().Replace(HtmlTag().Replace(whole, ""), "");
        // ASS vector drawings ("{\p1}m 0 0 l 100 0 100 100{\p0}", fansub signs and masks): ffmpeg drops the tags
        // but keeps the commands as text, which were translated as a line of numbers (run 154)
        whole = AssDrawing().Replace(whole, "");
        foreach (var raw in whole.Split('\n'))
        {
            var l = raw;
            // broadcast captions mark a new speaker with ">>" (">>>": a new subject): a dialogue dash, not text to translate (run 164)
            // "-Who is it?" / "-It's me.": the dash written apart, so the line wrap gives each speaker his own line (half
            // the .bench files write it attached; run 167). Not a minus ("-10 degrees")
            // The three line-start steps until none changes: one can uncover another's ("JOHN: -Who?", "JOHN: >>"),
            // which a second cleaning then changed (run 185)
            l = l.Trim();
            for (var pass = 0; pass < 3; pass++)
            {
                var before = l;
                l = CaptionSpeaker().Replace(l, "- ");
                l = SpeakerLabel().Replace(l, m => mixedCase && IsTitleCard(m.Value, l[m.Length..]) ? m.Value : m.Groups[1].Value);
                l = AttachedDash().Replace(l, "- ");
                if (l == before) break;
            }
            l = Spaces().Replace(l, " ").Trim();
            if (l.Trim('-', ' ', '.', '…', '♪', '♫', '#').Length == 0) continue;
            lines.Add(l);
        }
        return string.Join('\n', lines);
    }

    private static bool IsTitleCard(string label, string rest) =>
        rest.Any(char.IsLetter) && !rest.Any(char.IsLower)
        && label.TrimStart('-', ' ').TrimEnd(':', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;

    /// <summary>True when most of the letters are capitals: closed captions written in capitals.</summary>
    public static bool MostlyCapitals(IEnumerable<Cue> cues)
    {
        long upper = 0, lower = 0;
        foreach (var c in cues) foreach (var ch in c.Text) { if (char.IsUpper(ch)) upper++; else if (char.IsLower(ch)) lower++; }
        return upper > 4 * lower && upper >= 200;
    }

    // a line of its own starts a sentence when the line before ended one or it starts with a dash, not when it goes on
    // with the sentence ("I WENT TO THE / STORE" was "I went to the / Store", run 218)
    [GeneratedRegex(@"(^|[.?!…]['""”’)]*\s+|^-\s*|\n-\s*)(\p{Ll})")] private static partial Regex SentenceStart();
    [GeneratedRegex(@"\bi\b(?=$|[^\p{L}']|'(m|ll|ve|d|s)\b)")] private static partial Regex LowerI();

    /// <summary>A line of capitals in sentence case ("WHERE ARE YOU, JOHN?" → "Where are you, john?"): the translation
    /// models were trained on ordinary text, and capitals cost about 10 chrF++ points (run 165). Names lose their
    /// capital; the measured gain is with that.</summary>
    /// <param name="names">Character names (the cast's roles): these get their capital back (run 218).</param>
    public static string SentenceCase(string text, IReadOnlyCollection<string>? names = null)
    {
        var t = LowerI().Replace(text.ToLowerInvariant(), "I");
        // abbreviations (run 221: "I saw mr. Smith at the u.s. Embassy", "9 a.m. On tv"): their dots hidden from the
        // sentence starts, initialisms in capitals (a.m., p.m., e.g., i.e. as written), titles with theirs and the
        // name after them too, a few common acronyms written without dots
        t = Initialism().Replace(t, m => (LowerInitialisms.Contains(m.Value) ? m.Value : m.Value.ToUpperInvariant()).Replace('.', HiddenDot));
        t = Title().Replace(t, m => char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..] + HiddenDot + m.Groups[2].Value
                                    + char.ToUpperInvariant(m.Groups[4].Value[0]));
        t = TitleBeforeAnd().Replace(t, m => char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..] + HiddenDot);   // "Mr. and Mrs. Smith"
        t = SentenceStart().Replace(t, m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant()).Replace(HiddenDot, '.');
        t = Acronym().Replace(t, m => m.Value.ToUpperInvariant());
        if (names is { Count: > 0 })
        {
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names) known.TryAdd(n, n);   // the cast list's spelling: "Feyd-Rautha", "McNulty"
            t = Word().Replace(t, m => known.TryGetValue(m.Value, out var n) ? n : m.Value);
        }
        return t;
    }

    [GeneratedRegex(@"(?<![\p{L}'’\-])[\p{L}][\p{L}\-]*(?![\p{L}\-])")] private static partial Regex Word();
    [GeneratedRegex(@"(?<![\p{L}'’])(mr|mrs|ms|dr|st|prof|sgt|lt|capt|col|gen|det|jr|sr)\.(?=\s+(and|or)\b)")] private static partial Regex TitleBeforeAnd();
    private const char HiddenDot = '\u2024';
    private static readonly HashSet<string> LowerInitialisms = new(StringComparer.Ordinal) { "a.m.", "p.m.", "e.g.", "i.e." };
    // any letter: "I" is already a capital by then ("i.d." was "I.d.", run 222)
    [GeneratedRegex(@"(?<![\p{L}.])(\p{L}\.){2,}(?!\p{L})")] private static partial Regex Initialism();
    [GeneratedRegex(@"(?<![\p{L}'’])(mr|mrs|ms|dr|st|prof|sgt|lt|capt|col|gen|det|jr|sr)\.(\s+)(?!(and|or)\b)(\p{Ll})")] private static partial Regex Title();
    [GeneratedRegex(@"(?<![\p{L}'’\-])(fbi|cia|nsa|nypd|lapd|dea|atf|dna|usa|uk|tv|ok|ceo|nasa|atm|icu|cpr|gps|ufo)(?![\p{L}\-]|['’]\p{L}{2})", RegexOptions.IgnoreCase)] private static partial Regex Acronym();

    /// <summary>Why these subtitles can't stand in for the dialogue, or null when they can.</summary>
    public static string? Unusable(IReadOnlyList<Cue> cues, long? runTimeTicks)
    {
        if (cues.Count < 30) return $"only {cues.Count} lines";
        if (runTimeTicks is > 0)
        {
            var minutes = TimeSpan.FromTicks(runTimeTicks.Value).TotalMinutes;
            if (cues.Count < 2 * minutes) return $"only {cues.Count} lines for {minutes:F0} minutes (forced or partial)";
            if (cues[^1].End < 0.5 * minutes * 60) return $"they end at {TimeSpan.FromSeconds(cues[^1].End):h\\:mm\\:ss}";
            // made for something longer (a film's subtitles named after an episode, another cut): a fifth of the lines
            // after the video has ended. A speed difference the timing check corrects (25 against 23.976 frames)
            // puts about 4 % there (run 243)
            var past = cues.Count(c => c.Start > minutes * 60 + 60);
            if (past > cues.Count / 5) return $"{past} of {cues.Count} lines come after the video ends (made for a longer video)";
        }
        if (LanguageCheck.SubtitlesLookForeign(Srt.Write(cues))) return "they don't read as English";
        return null;
    }

    /// <summary>One line for a sign drawn in layers: fansub ASS draws a sign two or three times at once (a glow or border
    /// under the text), each its own line, which were translated and shown stacked (run 242). Lines with the same start
    /// (to the hundredth) and text are one, to the latest end; the first keeps its place.</summary>
    public static List<T> Layers<T>(List<T> items, Func<T, Cue> cue)
    {
        var res = new List<T>(items.Count);
        var seen = new Dictionary<(long, string), Cue>();
        foreach (var x in items)
        {
            var c = cue(x);
            var key = ((long)Math.Round(c.Start * 100), c.Text);
            if (seen.TryGetValue(key, out var first)) { first.End = Math.Max(first.End, c.End); continue; }
            seen[key] = c;
            res.Add(x);
        }
        return res;
    }

    /// <summary>Reads the subtitle (ffmpeg for a track inside the file or a non-SRT file), cleaned for translation.</summary>
    public sealed class Reader(string ffmpeg, string tempFolder)
    {
        public static TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>The time allowed to take a track out: ffmpeg reads the whole file, over the share, so a 60 GB remux
        /// (about 20 min at the server's 50 MB/s) went over a flat 10 minutes and was transcribed from its speech instead,
        /// reading the file again (run 278). <see cref="Timeout"/> plus a minute per 1.2 GB (20 MB/s).</summary>
        public static TimeSpan LimitFor(long fileBytes) => Timeout + TimeSpan.FromSeconds(Math.Max(0, fileBytes) / 20e6);

        /// <summary>The on-screen text reader, for image subtitles (loaded, downloaded the first time); null: images are not read.</summary>
        public Func<CancellationToken, Task<ScreenText>>? Ocr { get; init; }

        /// <param name="names">Character names, for subtitles in capitals; asked for only then.</param>
        public async Task<(List<Cue>? Cues, string Why)> ReadAsync(string mediaPath, EnglishText e, long? runTimeTicks, CancellationToken ct,
            Func<bool>? yieldWhen = null, Func<IReadOnlyCollection<string>>? names = null)
        {
            List<Cue> raw;
            try { raw = await CuesAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
                                          or System.ComponentModel.Win32Exception or HttpRequestException
                                          or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or EngineUnavailableException)
            {
                return (null, $"could not read them: {x.Message.Split('\n')[0]}");
            }
            var mixed = !MostlyCapitals(raw.Select(c => new Cue(c.Start, c.End, Clean(c.Text))));   // the words, not the tags (run 219)
            var kept = raw.Select(c => (Cue: new Cue(c.Start, c.End, Clean(c.Text, mixed)), Italic: WhollyItalic().IsMatch(TopTag().Replace(c.Text, "")),
                    Top: TopTag().IsMatch(c.Text)))
                .Where(x => x.Cue.Text.Length > 0 && x.Cue.End > x.Cue.Start).ToList();
            kept = Layers(kept, x => x.Cue);
            var cues = kept.Select(x => x.Cue).ToList();
            var italic = kept.Select(x => x.Italic).ToList();   // same order as cues, through the steps below
            var top = kept.Select(x => x.Top).ToList();
            // closed captions in capitals: sentence case first, the translations score ~9 chrF++ points better (run 165)
            if (MostlyCapitals(cues))
            {
                var cast = names?.Invoke();
                cues = cues.Select(c => new Cue(c.Start, c.End, SentenceCase(c.Text, cast))).ToList();
            }
            var why = Unusable(cues, runTimeTicks);
            if (why is not null) return (null, why);
            // lines wholly in italics stay italic in the translations (run 169: 163 of Dune's 1,285 lines)
            if (italic.Contains(true)) cues = cues.Select((c, i) => italic[i] ? new Cue(c.Start, c.End, Italics.Wrap(c.Text)) : c).ToList();
            // lines at the top of the picture ({\an7}-{\an9}: over a caption or on-screen text) stay there (run 174)
            if (top.Contains(true)) cues = cues.Select((c, i) => top[i] ? new Cue(c.Start, c.End, Placement.Top + c.Text) : c).ToList();
            return (cues, "");
        }

        /// <summary>A forced track's lines (a few, by design: not checked for covering the video). Null when unreadable.</summary>
        public async Task<List<Cue>?> ReadForcedAsync(string mediaPath, EnglishText e, CancellationToken ct, Func<bool>? yieldWhen = null)
        {
            try
            {
                var raw = await CuesAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false);
                var mixed = !MostlyCapitals(raw.Select(c => new Cue(c.Start, c.End, Clean(c.Text))));   // the words, not the tags (run 219)
                return Layers(raw.Select(c => new Cue(c.Start, c.End, Clean(c.Text, mixed))).Where(c => c.Text.Length > 0 && c.End > c.Start).ToList(), c => c);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
                                          or System.ComponentModel.Win32Exception or HttpRequestException
                                          or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or EngineUnavailableException)
            {
                return null;
            }
        }

        private async Task<List<Cue>> CuesAsync(string mediaPath, EnglishText e, CancellationToken ct, Func<bool>? yieldWhen)
        {
            if (!e.Image) return Srt.Read(System.Text.Encoding.UTF8.GetString(await ExtractAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false)));
            if (Ocr is null) throw new InvalidOperationException("image subtitles need the on-screen text reader");
            if (NativeLoader.NativePath() is null) throw new InvalidOperationException($"no ONNX Runtime for this platform ({NativeLoader.Rid()}) to read image subtitles");
            var reader = await Ocr(ct).ConfigureAwait(false);
            var sup = await ExtractAsync(mediaPath, e, ct, yieldWhen).ConfigureAwait(false);
            return await LowPriority.Run(() => ImageSubtitles.Read(Pgs.Read(sup), reader, ct)).ConfigureAwait(false);
        }

        /// <summary>Limits for a subtitle file read whole: a film's SRT is well under 1 MB, a 4K Blu-ray's PGS track a few
        /// hundred MB at most.</summary>
        public const long MaxSrtBytes = 50L << 20, MaxSupBytes = 1L << 30;

        /// <summary>How often a running subtitle read checks whether it should step aside.</summary>
        public static TimeSpan YieldCheck { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The track as SRT text (UTF-8) or, for image subtitles, as a PGS stream.</summary>
        private async Task<byte[]> ExtractAsync(string mediaPath, EnglishText e, CancellationToken ct, Func<bool>? yieldWhen)
        {
            if (e.ExternalPath is { } file && Path.GetExtension(file).Equals(e.Image ? ".sup" : ".srt", StringComparison.OrdinalIgnoreCase))
            {
                // read whole: a huge file with a subtitle's name (a misnamed video) would take the server's memory; it is
                // skipped like an unreadable one instead (run 316)
                if (!file.StartsWith(@"\\.\", StringComparison.Ordinal) && new FileInfo(file).Length > (e.Image ? MaxSupBytes : MaxSrtBytes))
                    throw new InvalidOperationException($"{Path.GetFileName(file)} is too large to be a subtitle file");
                return e.Image ? await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false)
                               : System.Text.Encoding.UTF8.GetBytes(Srt.Decode(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false)));
            }
            var tmp = Path.Combine(tempFolder, $"asubz-{Guid.NewGuid():N}" + (e.Image ? ".sup" : ".srt"));
            string? utf8Copy = null;
            try
            {
                var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                var input = e.ExternalPath ?? mediaPath;
                if (!e.Image && e.ExternalPath is { } ext
                    && !ext.StartsWith(@"\\.\", StringComparison.Ordinal)   // a pipe or device: even a size query takes its one connection
                    && new FileInfo(ext).Length is > 0 and < 20_000_000)
                {
                    var bytes = await File.ReadAllBytesAsync(ext, ct).ConfigureAwait(false);
                    if (Srt.Wide(bytes) is not null)   // UTF-16 or UTF-32, with a mark or without (run 289)
                    {
                        // UTF-16: ffmpeg reads it in .ass but refuses a .vtt ("Invalid data found"), so the user's English
                        // subtitles couldn't be translated (run 267); it gets a UTF-8 copy
                        utf8Copy = Path.Combine(tempFolder, $"asubz-{Guid.NewGuid():N}{Path.GetExtension(ext)}");
                        await File.WriteAllBytesAsync(utf8Copy, System.Text.Encoding.UTF8.GetBytes(Srt.Decode(bytes)), ct).ConfigureAwait(false);
                        input = utf8Copy;
                    }
                    // an external .ass or .vtt that isn't UTF-8: ffmpeg would refuse it or garble it, so name the likely encoding
                    else if (!Srt.IsUnicode(bytes))
                        foreach (var a in new[] { "-sub_charenc", "CP1252" }) psi.ArgumentList.Add(a);
                }
                foreach (var a in new[] { "-v", "error", "-y", "-i", input, "-map", e.ExternalPath is null ? $"0:{e.FileIndex}" : "0:s:0",
                             "-vn", "-an", "-dn", "-c:s", e.Image ? "copy" : "srt", "-f", e.Image ? "sup" : "srt", tmp })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
                AudioExtractor.LowerPriority(p);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                long size = 0;
                // only the video's size (a track inside it): an external subtitle file is small, and may be a pipe
                if (e.ExternalPath is null)
                    try { size = new FileInfo(mediaPath).Length; } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                var allowed = LimitFor(size);
                limit.CancelAfter(allowed);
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
                    throw new TimeoutException($"ffmpeg took over {allowed.TotalMinutes:F0} min");
                }
                if (p.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed ({p.ExitCode}): {await err.ConfigureAwait(false)}");
                // the read failed partway with ffmpeg still ending "successfully": only the subtitles up to there, which
                // were translated and the video counted as done (run 273, as run 272 for the audio)
                if (AudioExtractor.ReadBrokeOff(await err.ConfigureAwait(false)) is { } broke)
                    throw new IOException($"reading the subtitles broke off ({broke})");
                return File.Exists(tmp) ? await File.ReadAllBytesAsync(tmp, ct).ConfigureAwait(false) : Array.Empty<byte>();
            }
            finally
            {
                SubtitleGenerator.TryDelete(tmp);
                if (utf8Copy is not null) SubtitleGenerator.TryDelete(utf8Copy);
            }
        }
    }
}
