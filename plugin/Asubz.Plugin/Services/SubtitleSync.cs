using System.Diagnostics;
using Asubz.Plugin.Local;

namespace Asubz.Plugin.Services;

/// <summary>Checks an English subtitle's timing against the speech in the audio before it is translated: a subtitle made
/// for another release is often a few seconds early or late, or drifts (25 fps against 23.976 fps), and its translations
/// would inherit that. Short audio samples are taken (as Subtitles on Demand does), speech is found with the VAD, and the
/// shift and speed that best line the subtitle up with the speech are searched. The English file itself is never
/// changed; only the copy that is translated.</summary>
public static class SubtitleSync
{
    public const double Frame = 512.0 / LocalTranscriber.SampleRate;

    /// <summary>Speed ratios tried: the same speed, and the frame-rate pairs releases are converted between.</summary>
    public static readonly double[] Ratios = { 1.0, 25 / 23.976, 23.976 / 25, 24 / 23.976, 23.976 / 24, 25 / 24.0, 24 / 25.0 };

    /// <summary>One audio sample: where it starts in the video (s) and the VAD's speech probability per frame.</summary>
    public sealed record Sample(double Start, float[] Probs);

    /// <param name="Shift">Seconds added (after scaling by <paramref name="Ratio"/>): corrected = Ratio × t + Shift.</param>
    /// <param name="Fit">Correlation of speech and subtitle coverage with the correction.</param>
    /// <param name="Before">The same without correction.</param>
    /// <param name="Agree">Share of the samples whose own best shift lies within 0.5 s of <paramref name="Shift"/> (one
    /// sample of music or silence must not veto the rest).</param>
    public sealed record Result(double Shift, double Ratio, double Fit, double Before, double Agree, int Samples);

    /// <summary>Correlation between speech probability and "a subtitle is showing" over all samples' frames.</summary>
    public static double Score(IReadOnlyList<Cue> cues, IReadOnlyList<Sample> samples, double shift, double ratio)
    {
        double n = 0, sp = 0, sm = 0, spp = 0, smm = 0, spm = 0;
        foreach (var s in samples)
        {
            // cues sorted by start: walk them along the frames
            var k = 0;
            for (var f = 0; f < s.Probs.Length; f++)
            {
                var t = s.Start + (f + 0.5) * Frame;
                while (k < cues.Count && ratio * cues[k].End + shift <= t) k++;
                var m = k < cues.Count && ratio * cues[k].Start + shift <= t ? 1.0 : 0.0;
                double p = s.Probs[f];
                n++; sp += p; sm += m; spp += p * p; smm += m * m; spm += p * m;
            }
        }
        if (n == 0) return 0;
        var cov = spm / n - sp / n * (sm / n);
        var vp = spp / n - Math.Pow(sp / n, 2); var vm = smm / n - Math.Pow(sm / n, 2);
        return vp <= 1e-9 || vm <= 1e-9 ? 0 : cov / Math.Sqrt(vp * vm);
    }

    private static double Best(IReadOnlyList<Cue> cues, IReadOnlyList<Sample> samples, double ratio, double centre, double range, double step, out double score)
    {
        double best = centre; score = double.NegativeInfinity;
        for (var o = centre - range; o <= centre + range + 1e-9; o += step)
        {
            var sc = Score(cues, samples, o, ratio);
            if (sc > score) { score = sc; best = o; }
        }
        return best;
    }

    /// <summary>The best correction: a shift of up to ±<paramref name="maxShift"/> s at each speed ratio; another speed only
    /// when it fits clearly better than the same speed (a frame-rate conversion, which also starts at 0).</summary>
    public static Result Estimate(IReadOnlyList<Cue> cues, IReadOnlyList<Sample> samples, double maxShift = 20)
    {
        var sorted = cues.OrderBy(c => c.Start).ToList();
        var before = Score(sorted, samples, 0, 1);
        double bestShift = 0, bestRatio = 1, bestFit = double.NegativeInfinity;
        foreach (var r in Ratios)
        {
            var coarse = Best(sorted, samples, r, 0, maxShift, 0.2, out _);
            var fine = Best(sorted, samples, r, coarse, 0.2, 0.02, out var fit);
            if (r == 1 || fit > bestFit + SpeedGain) { bestFit = fit; bestShift = fine; bestRatio = r; }   // Ratios[0] is 1
        }
        var own = samples.Select(x => Best(sorted, new[] { x }, bestRatio, bestShift, 3, 0.04, out _)).ToList();
        var agree = own.Count == 0 ? 0 : own.Count(o => Math.Abs(o - bestShift) <= 0.5) / (double)own.Count;
        return new Result(Math.Round(bestShift, 2), bestRatio, bestFit, before, agree, own.Count);
    }

    /// <summary>How much better (correlation) another speed must fit than the same speed.</summary>
    public const double SpeedGain = 0.05;

    /// <summary>Whether to apply <paramref name="r"/>: clearly better than as it is, most samples (and at least 3) agreeing,
    /// a change big enough to see somewhere in the video, and a fit worth trusting. Thresholds from run 89 (deep-dive log);
    /// <see cref="MinFit"/> from run 291.</summary>
    public static bool Worth(Result r, double videoSeconds, double minGain = 0.05, double minAgree = 0.6, double minMove = 0.3)
    {
        var move = Math.Max(Math.Abs(r.Shift), Math.Abs((r.Ratio - 1) * videoSeconds + r.Shift));
        return r.Fit >= MinFit && r.Fit - r.Before >= minGain && r.Samples >= 3 && r.Agree >= minAgree && move >= minMove;
    }

    /// <summary>The least fit a correction must reach. Run 291, the server's 42 corrections: 39 reached 0.29 or more (most
    /// 0.5-0.8; Futurama's steady +0.5-0.8 s); three Bob's Burgers episodes only 0.17-0.21, with shifts all over the place
    /// (+0.74, +0.92, +1.80 s) where music under the dialogue blurs the speech. So weak a match keeps the timing as published.</summary>
    public const double MinFit = 0.25;

    /// <summary>Checks <paramref name="cues"/> against the video's audio and returns them corrected when that is clearly
    /// right, with a sentence for the log.</summary>
    public static async Task<(List<Cue> Cues, string Note, Result? Applied)> CheckAsync(string ffmpeg, string tempFolder, string video, AudioCandidate audio,
        double videoSeconds, IReadOnlyList<Cue> cues, CancellationToken ct)
    {
        using var vad = new SileroVad(Assets.Read("silero_vad_v6.onnx"));
        var samples = await SamplesAsync(ffmpeg, tempFolder, video, audio.Index, audio.Channels, videoSeconds, vad, ct).ConfigureAwait(false);
        var r = Estimate(cues, samples);
        return Worth(r, videoSeconds) ? (Apply(cues, r), Note(r, corrected: true), r) : (cues.ToList(), Note(r, corrected: false), null);
    }

    /// <summary>The log's words for a check: the same on every server. Run 214: the shift was formatted in the server's
    /// language ("best +0,08 s, fit 0.73" on a Swedish one) while the rest of the line was not.</summary>
    public static string Note(Result r, bool corrected)
    {
        var what = r.Ratio == 1 ? FormattableString.Invariant($"{r.Shift:+0.00;-0.00} s")
                                : FormattableString.Invariant($"speed ×{r.Ratio:F4}, {r.Shift:+0.00;-0.00} s");
        var fit = FormattableString.Invariant($"fit {r.Before:F2} → {r.Fit:F2}, {r.Agree * r.Samples:F0} of {r.Samples} samples agree");
        return corrected ? $"timing corrected by {what} ({fit})" : $"timing kept (best {what}, {fit})";
    }

    /// <summary>An .srt file's bytes with only the times of its "-->" lines corrected: text, tags, line ends and the
    /// encoding (UTF-8 or not) stay byte for byte (Latin-1 maps every byte to one character and back).</summary>
    public static byte[] Retime(byte[] srt, Result r)
    {
        // UTF-16 (by its byte-order mark): two bytes a character, so read as such, or no time line matched and the
        // file kept its wrong timing without a word (run 176); the mark is kept as the first character
        // UTF-32, and UTF-16 without a mark, too (run 289): read as Latin-1 no time line matched
        var enc = Local.Srt.Wide(srt)?.Encoding ?? System.Text.Encoding.Latin1;
        var text = enc.GetString(srt);
        string T(System.Text.RegularExpressions.Match m)
        {
            static int I(string v) => int.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
            var t = I(m.Groups[1].Value) * 3600 + I(m.Groups[2].Value) * 60 + I(m.Groups[3].Value)
                    + I(m.Groups[5].Value.PadRight(3, '0')) / 1000.0;   // "1,5" is 1.5 s, as Srt.Read reads it
            var ms = (long)Math.Round(Math.Max(0, r.Ratio * t + r.Shift) * 1000);
            return $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}{m.Groups[4].Value}{ms % 1000:000}";
        }
        // the time lines Srt.Read accepts (1-2 digit minutes and seconds, 1-3 digit milliseconds, anything before the
        // times such as the cue number on the same line, run 159): a stricter pattern
        // left such times where they were while the rest moved, and the user's file came out half shifted (run 158)
        // [0-9], not \d: \d also matches other scripts' digits ("٠:٠٢:٠٣,٠٠٤" in a UTF-16 file), which int.Parse refused, so
        // correcting the file threw; Srt.Read doesn't take such a line for a time line either (runs 213, 249)
        var res = System.Text.RegularExpressions.Regex.Replace(text, @"^[^\n]*?[0-9]{1,3}:[0-9]{1,2}:[0-9]{1,2}[,.][0-9]{1,3}[^\S\n]*-->[^\S\n]*[0-9]{1,3}:[0-9]{1,2}:[0-9]{1,2}[,.][0-9]{1,3}[^\n]*$", line =>
            System.Text.RegularExpressions.Regex.Replace(line.Value, @"(?<![0-9])([0-9]{1,3}):([0-9]{1,2}):([0-9]{1,2})([,.])([0-9]{1,3})(?![0-9])", T), System.Text.RegularExpressions.RegexOptions.Multiline);
        return enc.GetBytes(res);
    }

    /// <summary>Where <see cref="Retime"/> keeps a subtitle file as it was before its timing was corrected: not a
    /// subtitle extension, so Jellyfin doesn't list it.</summary>
    public static string OriginalPath(string path) => path + ".asubz-original";

    public static List<Cue> Apply(IEnumerable<Cue> cues, Result r) =>
        cues.Select(c => new Cue(Math.Max(0, r.Ratio * c.Start + r.Shift), Math.Max(0, r.Ratio * c.End + r.Shift), c.Text))
            .Where(c => c.End > c.Start).ToList();

    /// <summary>Where the samples go: <paramref name="count"/> stretches of <paramref name="length"/> s spread over the
    /// video, away from the first and last minutes (titles and credits).</summary>
    public static List<double> Starts(double videoSeconds, int count = 6, double length = 120)
    {
        if (videoSeconds < length * 2) return new List<double> { 0 };
        var from = Math.Min(120, videoSeconds * 0.05); var to = Math.Max(from, videoSeconds - Math.Min(240, videoSeconds * 0.1) - length);
        return Enumerable.Range(0, count).Select(i => from + (to - from) * i / Math.Max(1, count - 1)).ToList();
    }

    /// <summary>Reads the samples from the video with ffmpeg (seeking, so only those stretches are read) and runs the VAD.</summary>
    public static async Task<List<Sample>> SamplesAsync(string ffmpeg, string tempFolder, string video, int streamIndex, int channels, double videoSeconds,
        SileroVad vad, CancellationToken ct, int count = 6, double length = 120)
    {
        var res = new List<Sample>();
        foreach (var start in Starts(videoSeconds, count, length))
        {
            ct.ThrowIfCancellationRequested();
            var wav = Path.Combine(tempFolder, $"asubz-sync-{Guid.NewGuid():N}.wav");
            try
            {
                var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "-v", "error", "-y", "-ss", start.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                             "-t", length.ToString("F0", System.Globalization.CultureInfo.InvariantCulture), "-i", video, "-map", $"0:{streamIndex}",
                             "-vn", "-sn", "-dn", "-af", AudioExtractor.BuildFilter(channels), "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
                AudioExtractor.LowerPriority(p);
                _ = p.StandardError.ReadToEndAsync(ct);   // drained so ffmpeg never blocks on a full pipe
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromMinutes(3));
                try { await p.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { /* gone */ }
                    try { p.WaitForExit(10000); } catch (InvalidOperationException) { }
                    if (ct.IsCancellationRequested) throw;
                    continue;   // a slow stretch: do without it
                }
                if (p.ExitCode != 0 || !File.Exists(wav)) continue;
                var pcm = Wav.ReadMono16k(wav);
                if (pcm.Length < LocalTranscriber.SampleRate * 10) continue;
                // below normal like the other model work (run 132: it ran on a thread-pool thread at normal priority)
                res.Add(new Sample(start, await Local.LowPriority.Run(() => vad.Probabilities(pcm, ct)).ConfigureAwait(false)));
            }
            finally { SubtitleGenerator.TryDelete(wav); }
        }
        return res;
    }
}
