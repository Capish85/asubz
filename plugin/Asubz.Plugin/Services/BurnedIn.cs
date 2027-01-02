using System.Diagnostics;
using System.Globalization;
using Asubz.Plugin.Local;

namespace Asubz.Plugin.Services;

/// <summary>Subtitles burned into the picture where the speech isn't English: the translations of a film's invented or
/// foreign languages (Dune's Chakobsa, Avatar's Na'vi) are often only there, in neither the audio nor the subtitle files.
/// The speech model can't understand those lines (it writes English-sounding nonsense with low confidence), so the frames
/// of those stretches are read and the lines found go into the translations.</summary>
public static class BurnedIn
{
    /// <summary>Two frames a second: a subtitle stays up for a second or more.</summary>
    public const double Fps = 2;
    /// <summary>The part of the picture read: the bottom 32 %, where subtitles sit (also in the black bar of a wide film).</summary>
    public const double Band = 0.32;
    public const int FrameWidth = 960;
    /// <summary>Lines read with less confidence are noise (texture, signs, partial letters).</summary>
    public const double MinConfidence = 0.9;
    /// <summary>At most this much video is read per film, so a film the model is unsure of throughout can't take hours.</summary>
    public const double MaxSeconds = 1200;

    /// <summary>Stretches the speech model was unsure of: runs of words (split at 0.6 s pauses, 7 s at most) of at least two
    /// words whose mean confidence is below 0.6. Measured on Dune: Part Two: real English dialogue is ~0.95, the Chakobsa
    /// nonsense ~0.5.</summary>
    public static List<(double A, double B)> Unsure(IReadOnlyList<Word> words, double maxProb = 0.6)
    {
        var res = new List<(double, double)>();
        foreach (var g in Groups(words))
            if (g.Count >= 2 && g.Average(w => w.Prob) < maxProb) res.Add((g[0].Start, g[^1].End));
        return res;
    }

    public static List<List<Word>> Groups(IReadOnlyList<Word> words, double gap = 0.6, double maxLen = 7)
    {
        var res = new List<List<Word>>(); var cur = new List<Word>();
        foreach (var w in words)
        {
            if (cur.Count > 0 && (w.Start - cur[^1].End > gap || w.End - cur[0].Start > maxLen)) { res.Add(cur); cur = new List<Word>(); }
            cur.Add(w);
        }
        if (cur.Count > 0) res.Add(cur);
        return res;
    }

    /// <summary>Clear speech the speech model wrote no word for, in pieces of a second or more (words padded by 0.2 s).
    /// Cohere Transcribe often writes nothing at all for a language it doesn't know, where Parakeet guesses: measured on
    /// Dune: Part Two, its unsure stretches alone reached 28 of the 64 burned-in lines.</summary>
    public static List<(double A, double B)> Wordless(IEnumerable<(double A, double B)> speech, IReadOnlyList<Word> words, double minLen = 1.0)
    {
        var res = new List<(double, double)>();
        var sorted = words.OrderBy(w => w.Start).ToList();
        var k = 0;
        foreach (var (a, b) in speech.OrderBy(s => s.A))
        {
            while (k < sorted.Count && sorted[k].End + 0.2 < a) k++;
            var at = a;
            for (var i = k; i < sorted.Count && sorted[i].Start - 0.2 < b; i++)
            {
                var ws = sorted[i].Start - 0.2;
                if (ws - at >= minLen) res.Add((at, ws));
                at = Math.Max(at, sorted[i].End + 0.2);
            }
            if (b - at >= minLen) res.Add((at, b));
        }
        return res;
    }

    /// <summary>Longest window read in one go: a window's frames are held in memory (~0.5 MB each, 2 a second).</summary>
    public const double MaxWindow = 20;

    /// <summary>Windows grown by <paramref name="pad"/> on both sides, overlapping ones joined, the total capped at
    /// <paramref name="max"/> seconds, and cut into pieces of at most <see cref="MaxWindow"/> seconds.</summary>
    public static List<(double A, double B)> Merge(IEnumerable<(double A, double B)> spans, double pad = 0.5, double max = MaxSeconds) =>
        Join(spans, pad, max).SelectMany(w => Enumerable.Range(0, (int)Math.Ceiling((w.B - w.A) / MaxWindow - 1e-9))
            .Select(i => (w.A + i * MaxWindow, Math.Min(w.B, w.A + (i + 1) * MaxWindow)))).ToList();

    private static List<(double A, double B)> Join(IEnumerable<(double A, double B)> spans, double pad, double max)
    {
        var res = new List<(double A, double B)>();
        foreach (var (a, b) in spans.OrderBy(s => s.A))
        {
            double s = Math.Max(0, a - pad), e = b + pad;
            if (res.Count > 0 && s <= res[^1].B) res[^1] = (res[^1].A, Math.Max(res[^1].B, e));
            else res.Add((s, e));
        }
        var total = 0.0; var kept = new List<(double, double)>();
        foreach (var r in res)
        {
            if (total + (r.B - r.A) > max) break;
            kept.Add(r); total += r.B - r.A;
        }
        return kept;
    }

    /// <summary>What one frame showed.</summary>
    public sealed record Seen(double Time, string Text, double Confidence);

    /// <summary>Frames in a row showing the same line become one cue (one frame between them may be missing): the reading
    /// seen most often (most confident on a tie), from the first frame to half a second after the last. Lines read with low confidence, or with fewer than
    /// three letters, are dropped.</summary>
    public static List<Cue> Lines(IReadOnlyList<Seen> frames, double step = 1 / Fps)
    {
        var res = new List<Cue>();
        var run = new List<Seen>();
        void Flush()
        {
            if (run.Count == 0) return;
            var best = run.GroupBy(f => f.Text).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(f => f.Confidence)).First();
            res.Add(new Cue(Math.Max(0, run[0].Time - step / 2), run[^1].Time + step, best.Key));
            run.Clear();
        }
        foreach (var f in frames.OrderBy(f => f.Time))
        {
            var ok = f.Confidence >= MinConfidence && f.Text.Count(char.IsLetter) >= 3 && f.Text.Count(char.IsLetter) >= f.Text.Length / 2;
            if (!ok) continue;   // one misread frame doesn't split the line
            if (run.Count > 0 && (f.Time - run[^1].Time > step * 2.5 || !Same(run[^1].Text, f.Text))) Flush();
            run.Add(f);
        }
        Flush();
        // the same line split by a stretch of misread frames: one cue, the longer reading
        for (var i = res.Count - 1; i > 0; i--)
            if (res[i].Start - res[i - 1].End < 1.5 && Same(res[i - 1].Text, res[i].Text))
            {
                if (res[i].Text.Length > res[i - 1].Text.Length) res[i - 1].Text = res[i].Text;
                res[i - 1].End = res[i].End; res.RemoveAt(i);
            }
        // the next line replaces this one on screen
        for (var i = 0; i + 1 < res.Count; i++)
            if (res[i].End > res[i + 1].Start - CueBuilder.Gap) res[i].End = Math.Max(res[i].Start + 0.3, res[i + 1].Start - CueBuilder.Gap);
        return Punctuate(res);
    }

    /// <summary>Burned-in subtitles often leave out the final full stop ("We bless our brother, Jamis"); the translator
    /// joins cues into sentences until one ends, so such a line was translated together with whatever was said next.
    /// A line gets a full stop unless it ends in other punctuation or the next line, right after it, goes on in lower case
    /// ("His presence today, watching over" / "a spectacle of blood and honor").</summary>
    public static List<Cue> Punctuate(List<Cue> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Text.TrimEnd();
            if (t.Length == 0 || char.IsPunctuation(t[^1]) && t[^1] != '\'' && t[^1] != '-') continue;
            var next = i + 1 < lines.Count && lines[i + 1].Start - lines[i].End < 1.0 ? lines[i + 1].Text.TrimStart() : "";
            if (next.Length > 0 && char.IsLower(next[0])) continue;
            // speech cut off ("I was gonna-"): the ellipsis subtitles write for it, not "-." (run 233)
            lines[i].Text = t[^1] == '-' && t.Length > 1 && t[^2] != ' ' ? t[..^1] + "…" : t + ".";
        }
        return lines;
    }

    /// <summary>Two readings of the same subtitle: their letters, lower case, mostly alike (a misread letter or two, a
    /// character cut at the edge).</summary>
    public static bool Same(string a, string b)
    {
        static string L(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        string x = L(a), y = L(b);
        if (x.Length == 0 || y.Length == 0) return false;
        var d = Distance(x, y);
        return d <= Math.Max(2, Math.Max(x.Length, y.Length) / 5);
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1]; var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>The height of the band read, for a video of <paramref name="width"/>×<paramref name="height"/>: even, so
    /// ffmpeg keeps it.</summary>
    public static int BandHeight(int width, int height)
    {
        if (width <= 0 || height <= 0) (width, height) = (1920, 1080);
        var h = (int)Math.Round(FrameWidth * height * Band / width);
        return Math.Clamp(h + (h & 1), 32, 960);
    }

    public static IReadOnlyList<string> FrameArgs(string video, double start, double length, int bandHeight) => new[]
    {
        "-v", "error", "-nostdin", "-ss", start.ToString("F2", CultureInfo.InvariantCulture), "-i", video,
        "-t", length.ToString("F2", CultureInfo.InvariantCulture), "-map", "0:V:0", "-an", "-sn", "-dn",
        "-vf", $"fps={Fps.ToString(CultureInfo.InvariantCulture)},crop=iw:ih*{Band.ToString("0.###", CultureInfo.InvariantCulture)}:0:ih*{(1 - Band).ToString("0.###", CultureInfo.InvariantCulture)},scale={FrameWidth}:{bandHeight}",
        "-f", "rawvideo", "-pix_fmt", "bgr24", "-",
    };

    /// <summary>Reads the frames of each window and the text in them. Windows that ffmpeg can't read are skipped.</summary>
    /// <param name="yieldWhen">Checked between windows: when true, <see cref="YieldException"/> (someone started watching).</param>
    public static async Task<List<Seen>> ReadAsync(string ffmpeg, string video, int width, int height, IReadOnlyList<(double A, double B)> windows,
        ScreenText reader, CancellationToken ct, Func<bool>? yieldWhen = null)
    {
        var bh = BandHeight(width, height);
        var frameBytes = FrameWidth * bh * 3;
        var res = new List<Seen>();
        foreach (var (a, b) in windows)
        {
            ct.ThrowIfCancellationRequested();
            if (yieldWhen?.Invoke() == true) throw new YieldException("someone started watching");
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in FrameArgs(video, a, b - a, bh)) psi.ArgumentList.Add(arg);
            byte[] raw;
            using (var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg"))
            {
                AudioExtractor.LowerPriority(p);
                _ = p.StandardError.ReadToEndAsync(ct);
                using var ms = new MemoryStream();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    await p.StandardOutput.BaseStream.CopyToAsync(ms, limit.Token).ConfigureAwait(false);
                    await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { /* gone */ }
                    if (ct.IsCancellationRequested) throw;
                    continue;   // a slow stretch: do without it
                }
                if (p.ExitCode != 0) continue;
                raw = ms.ToArray();
            }
            var frames = raw.Length / frameBytes;
            var seen = await LowPriority.Run(() =>
            {
                var got = new List<Seen>();
                for (var k = 0; k < frames; k++)
                {
                    ct.ThrowIfCancellationRequested();
                    var img = new byte[frameBytes];
                    Buffer.BlockCopy(raw, k * frameBytes, img, 0, frameBytes);
                    var lines = Centred(reader.Read(img, FrameWidth, bh), FrameWidth);
                    if (lines.Count == 0) continue;
                    // a subtitle of two rows is one line of dialogue; the weakest row decides
                    got.Add(new Seen(a + k / Fps, string.Join(' ', lines.Select(l => l.Text)), lines.Min(l => l.Confidence)));
                }
                return got;
            }).ConfigureAwait(false);
            res.AddRange(seen);
        }
        return res;
    }

    /// <summary>Subtitles are centred; a sign or caption off to one side is not one of them.</summary>
    public static List<ScreenText.Line> Centred(List<ScreenText.Line> lines, int width) =>
        lines.Where(l => Math.Abs((l.X1 + l.X2) / 2.0 - width / 2.0) <= width * 0.12).ToList();

    /// <summary>Speech the subtitle file has no line for: VAD spans of a second or more that no cue overlaps (with 0.3 s
    /// to spare). Where a film's own English subtitles leave out the lines shown in the picture, these are where to look.</summary>
    public static List<(double A, double B)> Uncovered(IEnumerable<(double A, double B)> speech, IReadOnlyList<Cue> cues, double minLen = 1.0)
    {
        var sorted = cues.OrderBy(c => c.Start).ToList();
        var res = new List<(double, double)>();
        foreach (var (a, b) in speech)
        {
            if (b - a < minLen) continue;
            if (sorted.Any(c => c.Start - 0.3 < b && a < c.End + 0.3)) continue;
            res.Add((a, b));
        }
        return res;
    }

    /// <summary>The words of unsure stretches that a burned-in line covers are dropped: the speech model's guesses at a
    /// language it doesn't know.</summary>
    public static List<Word> DropCovered(IReadOnlyList<Word> words, IReadOnlyList<Cue> burned, double maxProb = 0.6)
    {
        if (burned.Count == 0) return words.ToList();
        var res = new List<Word>();
        foreach (var g in Groups(words))
        {
            var unsure = g.Count >= 2 && g.Average(w => w.Prob) < maxProb;
            if (unsure && burned.Any(c => c.Start < g[^1].End && g[0].Start < c.End)) continue;
            res.AddRange(g);
        }
        return res;
    }

    /// <summary>Burned-in lines that repeat English the speech model heard (a film with all its dialogue burned in, or a
    /// window's padding reaching a spoken English line): half or more of the line's words among the words kept within a
    /// second of it. Those are already in the English cues, so they are not added again.</summary>
    public static List<Cue> NotHeard(IReadOnlyList<Cue> burned, IReadOnlyList<Word> kept)
    {
        static string N(string w) => new(w.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var res = new List<Cue>();
        foreach (var c in burned)
        {
            var heard = kept.Where(w => w.End > c.Start - 1 && w.Start < c.End + 1).Select(w => N(w.Text)).ToHashSet();
            var mine = c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(N).Where(w => w.Length > 0).ToList();
            if (mine.Count > 0 && mine.Count(heard.Contains) * 2 >= mine.Count) continue;
            res.Add(c);
        }
        return res;
    }

    /// <summary>Lines of <paramref name="extra"/> at times <paramref name="cues"/> have nothing (0.3 s to spare): a forced
    /// track's lines that the dialogue subtitles already have are not added twice.</summary>
    public static List<Cue> Between(IReadOnlyList<Cue> extra, IReadOnlyList<Cue> cues) =>
        extra.Where(x => !cues.Any(c => c.Start - 0.3 < x.End && x.Start < c.End + 0.3)).ToList();

    /// <summary>Spans none of <paramref name="cues"/> overlaps.</summary>
    public static List<(double A, double B)> Outside(IEnumerable<(double A, double B)> spans, IReadOnlyList<Cue> cues) =>
        spans.Where(s => !cues.Any(c => c.Start < s.B && s.A < c.End)).ToList();

    /// <summary>Words outside the given stretches (intro, credits). Markers that would take away more than half of the
    /// words are taken as wrong and ignored.</summary>
    public static List<Word> OutsideOf(IReadOnlyList<Word> words, IReadOnlyList<(double A, double B)> spans)
    {
        if (spans.Count == 0) return words.ToList();
        var kept = words.Where(w => !spans.Any(s => s.A <= (w.Start + w.End) / 2 && (w.Start + w.End) / 2 < s.B)).ToList();
        return kept.Count * 2 < words.Count ? words.ToList() : kept;
    }

    public static bool Inside(Word w, IReadOnlyList<(double A, double B)> spans) =>
        spans.Any(s => s.A <= (w.Start + w.End) / 2 && (w.Start + w.End) / 2 < s.B);

    /// <summary>Words needed in a row for speech inside the credits to count as a scene's dialogue.</summary>
    public const int CreditsDialogueWords = 6;

    /// <summary>As <see cref="OutsideOf(IReadOnlyList{Word}, IReadOnlyList{ValueTuple{double, double}})"/>, but inside the
    /// <paramref name="credits"/> a run of at least <see cref="CreditsDialogueWords"/> words heard surely (no gap over
    /// 2 s) and not sung is kept: a film's scenes during and after the credits are dialogue, not a credits song (seen: a
    /// 2026 film lost 409 words of its mid- and post-credits scenes, 2 Jan 2027).</summary>
    public static List<Word> OutsideOf(IReadOnlyList<Word> words, IReadOnlyList<(double A, double B)> spans,
        IReadOnlyList<(double A, double B)> credits, IReadOnlyList<(double A, double B)> sung)
    {
        if (spans.Count == 0) return words.ToList();
        var keep = new bool[words.Count];
        for (var i = 0; i < words.Count;)
        {
            bool Spoken(int k) => Inside(words[k], credits) && words[k].Prob >= 0.6 && !Inside(words[k], sung);
            if (!Spoken(i)) { i++; continue; }
            var j = i + 1;
            while (j < words.Count && Spoken(j) && words[j].Start - words[j - 1].End <= 2.0) j++;
            if (j - i >= CreditsDialogueWords) for (var k = i; k < j; k++) keep[k] = true;
            i = j;
        }
        var kept = words.Where((w, i) => keep[i] || !Inside(w, spans)).ToList();
        return kept.Count * 2 < words.Count ? words.ToList() : kept;
    }

    /// <summary>Where a video is probed for English subtitles burned in throughout: <paramref name="count"/> moments from
    /// 8 to 88 % of the way through (past the opening titles, before the credits).</summary>
    /// <summary>Share of probe frames that must show English. A test clip with English on screen 31 % of the time gave 9 of
    /// 40; two Korean and Russian films without burned-in text gave 0.</summary>
    public const double HardsubMinShare = 0.15;

    public static List<double> ProbeTimes(double seconds, int count = 40) =>
        Enumerable.Range(0, count).Select(i => seconds * (0.08 + 0.8 * i / (count - 1))).ToList();

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "you", "i", "to", "a", "and", "is", "it", "of", "that", "what", "in", "me", "my", "we", "this", "not", "no",
        "don't", "be", "are", "your", "have", "do", "for", "on", "he", "she", "was", "with", "i'm", "it's", "can", "will", "just",
    };

    /// <summary>Share of a text's words that are among the commonest English words: about a third in English dialogue,
    /// a few percent in Swedish, Spanish or French (where "a", "i", "no" still occur).</summary>
    public static double EnglishShare(IEnumerable<string> texts)
    {
        var words = texts.SelectMany(t => t.Split(' ', '\n')).Select(w => w.Trim('.', ',', '!', '?', '"', '-', ':', ';')).Where(w => w.Length > 0).ToList();
        return words.Count == 0 ? 0 : words.Count(Common.Contains) / (double)words.Count;
    }

    /// <summary>Probe frames showing a centred English line of two words or more (<see cref="HardsubAsync"/>): counted only
    /// when the lines together read as English.</summary>
    public static int HardsubHits(IReadOnlyList<Seen> frames)
    {
        var good = frames.Where(f => f.Confidence >= MinConfidence && f.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2).ToList();
        return EnglishShare(good.Select(f => f.Text)) >= 0.15 ? good.Select(f => Math.Round(f.Time)).Distinct().Count() : 0;
    }

    /// <summary>The cues to translate: the English ones and the burned-in lines, in time order.</summary>
    public static List<Cue> WithBurned(IReadOnlyList<Cue> english, IReadOnlyList<Cue> burned) =>
        english.Concat(burned).OrderBy(c => c.Start).ThenBy(c => c.End).ToList();
}
