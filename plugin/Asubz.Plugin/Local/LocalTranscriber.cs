using System.Text.RegularExpressions;

namespace Asubz.Plugin.Local;

/// <summary>Tuning of <see cref="LocalTranscriber"/>; the defaults are what the plugin ships with.
/// Measured with AccuracyBench on nine 12-minute clips with official English subtitles (docs/deep-dive-log.md run 33).</summary>
public sealed record TranscribeOptions
{
    /// <summary>0.15: 89.3 → 90.4 % of the subtitles' words found, lines missed entirely 79 → 56, precision unchanged
    /// (shouted lines over action, quiet asides). Lower (0.10, 0.05) adds nothing and starts adding wrong words.</summary>
    public float VadThreshold { get; init; } = 0.15f;
    public int MinSpeechMs { get; init; } = 250;
    public int MinSilenceMs { get; init; } = 250;
    public int SpeechPadMs { get; init; } = 150;
    /// <summary>VAD spans closer than this (s) join one chunk.</summary>
    public double Gap { get; init; } = 1.0;
    /// <summary>Chunk length (s) aimed for; unbroken speech is cut between MaxLen and 2×MaxLen.</summary>
    public double MaxLen { get; init; } = 25.0;
    /// <summary>Audio (s) added around each chunk for the model's context.</summary>
    public double Pad { get; init; } = 0.4;
    /// <summary>A hole of at least this many seconds in a chunk's words where the VAD is sure of speech (mean probability
    /// ≥ <see cref="HoleVad"/>) is transcribed again on its own, between the words around it: in a long chunk Parakeet
    /// sometimes skips a phrase it hears when given those seconds alone. Run 52 on the 9 accuracy clips: fair recall
    /// 93.54 → 93.71%, precision unchanged (1.0 s: 93.69%; 0.6 s with VAD 0.4 added noise). 0 turns this off.</summary>
    public double HoleMin { get; init; } = 0.8;
    public double HoleVad { get; init; } = 0.5;

    /// <summary>A word is dropped when the VAD's mean speech probability over it is under this and the model's own
    /// confidence in it under <see cref="SilentProb"/>: a word heard where there is no voice (subgen's SPEECH_CHECK).
    /// 0 turns this off, the default: run 86 on the 9 accuracy clips, every setting lost more real words than wrong ones
    /// (VAD 0.05 + confidence 0.5: 8 of ~12,400 words dropped, recall 93.70 → 93.69%, precision 94.78 → 94.81%; VAD 0.2
    /// alone: recall 90.07%), since the recogniser only hears what the VAD already took for speech.</summary>
    public double SilentVad { get; init; } = 0;

    /// <summary>With Cohere Transcribe 2, the <see cref="MaxLen"/> used instead when lower: audio is cut between this and
    /// twice this (the model was trained on up to 35 s). Run 95: 15 s → 17.5 s, recall 94.87 → 94.95%.</summary>
    public double CohereMaxLen { get; init; } = 17.5;

    /// <summary>Give the model all of the audio, cut into chunks at the quietest points, instead of only what the VAD takes
    /// for speech: shouting over loud music or action often scores low on the VAD and is never transcribed. Null: on for
    /// Cohere Transcribe 2, which stays quiet where there is no speech (run 95 on the nine clips: recall 94.38 → 94.95%,
    /// Slow Horses' chase 74.4 → 80.5%; the extra words are mostly real: song lyrics, announcements, background shouting),
    /// off for Parakeet, which then writes words into music.</summary>
    public bool? CoverAll { get; init; }

    /// <summary>With Cohere Transcribe 2, the <see cref="HoleMin"/> used instead: 0, since it hears all of the audio and
    /// re-transcribing holes adds nothing (run 95: recall 94.95% either way, precision 93.66 → 93.77% without).</summary>
    public double CohereHoleMin { get; init; } = 0;

    /// <summary>With Cohere Transcribe 2, chunks decoded together (<see cref="CohereAsr.RecognizeBatch"/>); 1: one by one.
    /// Run 143 on the nine clips: the same 12,800 words with the same times, 7:12 → 5:19 (8: 4:56, but ~800 MB more peak
    /// memory against ~300 MB for 4).</summary>
    public int CohereBatch { get; init; } = 4;

    /// <summary>Logit bonus for the pieces of a character name while decoding (<see cref="NameBoost"/>); 0 turns it off.</summary>
    public float NameBonus { get; init; } = 2.0f;
    /// <summary>The bonus for a name that is also a common word ("Reed", "Will"): smaller, so the word stays a word.</summary>
    public float CommonNameBonus { get; init; } = 1.0f;

    /// <summary>See <see cref="ParakeetTdt.BlankPenalty"/>.</summary>
    public float BlankPenalty { get; init; } = 0;
    public double SilentProb { get; init; } = 1.0;
}

/// <summary>English speech → cues, entirely inside the plugin on the CPU (port of engine/asubz_engine/parakeet.py):
/// sensitive Silero VAD → speech regions → each region transcribed as an isolated chunk by Parakeet-TDT.</summary>
public sealed class LocalTranscriber : IDisposable
{
    public const int SampleRate = 16000;
    private readonly TranscribeOptions _o;
    private static readonly Regex Junk = new(@"(?i)(thanks for watching|subtitles by|amara\.org|undertexter|subtítulos (por|realizados))", RegexOptions.Compiled);

    private readonly SileroVad _vad;
    private readonly ParakeetTdt? _parakeet;
    private readonly CohereAsr? _cohere;

    /// <summary>Which speech model the folder holds: Cohere Transcribe 2 when it has asubz_cohere.json, else Parakeet.</summary>
    public static bool IsCohere(string modelDir) => File.Exists(Path.Combine(modelDir, "asubz_cohere.json"));

    /// <summary>The longest chunk (s) the model is given: Cohere Transcribe 2 was trained on up to 35 s.</summary>
    private double MaxLen => _cohere is null ? _o.MaxLen : Math.Min(_o.MaxLen, _o.CohereMaxLen);

    private double HoleMin => _cohere is null ? _o.HoleMin : _o.CohereHoleMin;

    public LocalTranscriber(string modelDir, int threads, TranscribeOptions? options = null)
    {
        _o = options ?? new TranscribeOptions();
        _vad = new SileroVad(Assets.Read("silero_vad_v6.onnx"));
        if (IsCohere(modelDir)) _cohere = new CohereAsr(modelDir, Assets.Read("nemo128.onnx"), threads);
        else _parakeet = new ParakeetTdt(modelDir, Assets.Read("nemo128.onnx"), threads) { BlankPenalty = _o.BlankPenalty };
    }

    /// <summary>The video's character names (<see cref="Names.ForBoost"/>) to steer the decoding toward; none clears them.
    /// Both speech models.</summary>
    public int SetNames(IEnumerable<(string Name, bool Common)> names)
    {
        var list = names.Select(n => (n.Name, n.Common ? _o.CommonNameBonus : _o.NameBonus)).Where(n => n.Item2 > 0).ToList();
        if (_cohere is not null)
        {
            _cohere.Boost = list.Count == 0 ? null : new NameBoost(_cohere.Pieces, list);
            return _cohere.Boost?.Count ?? 0;
        }
        _parakeet!.Boost = list.Count == 0 ? null : new NameBoost(_parakeet.Pieces, list);
        return _parakeet.Boost?.Count ?? 0;
    }

    /// <summary>One chunk → its text, its words (times from <paramref name="offset"/>) and every token's probability.</summary>
    private (string Text, List<Word> Words, IEnumerable<double> Probs) Recognize(float[] chunk, double offset)
    {
        if (_cohere is not null)
        {
            var (text, words, probs) = _cohere.Recognize(chunk);
            return (text, words.Select(w => w with { Start = w.Start + offset, End = w.End + offset }).ToList(), probs);
        }
        var (t, tokens) = _parakeet!.Recognize(chunk);
        return (t, ParakeetTdt.Words(tokens, offset), tokens.Select(x => x.Prob));
    }

    /// <summary>Speech regions in seconds: VAD spans merged across gaps under <paramref name="gap"/> while a region stays
    /// within <paramref name="maxLen"/>. Unbroken speech longer than 2×maxLen is cut where speech is least likely
    /// (lowest VAD probability between maxLen and 2×maxLen in), or into equal parts when no probabilities are given.</summary>
    public static List<(double A, double B)> Regions(IEnumerable<(int Start, int End)> spans, double gap = 1.0, double maxLen = 25.0, float[]? probs = null)
    {
        var outp = new List<(double A, double B)>();
        foreach (var (s, e) in spans.OrderBy(x => x.Start))
        {
            double a = s / (double)SampleRate, b = e / (double)SampleRate;
            if (outp.Count > 0 && a - outp[^1].B < gap && b - outp[^1].A <= maxLen)
                outp[^1] = (outp[^1].A, Math.Max(outp[^1].B, b));
            else outp.Add((a, b));
        }
        var res = new List<(double A, double B)>();
        const double window = 512.0 / SampleRate;
        foreach (var (a0, b) in outp)
        {
            if (probs is null)
            {
                var n = Math.Max(1, (int)Math.Ceiling((b - a0) / (maxLen * 2)));
                for (var k = 0; k < n; k++) res.Add((a0 + (b - a0) * k / n, a0 + (b - a0) * (k + 1) / n));
                continue;
            }
            var a = a0;
            while (b - a > 2 * maxLen)
            {
                int lo = (int)((a + maxLen) / window), hi = Math.Min(probs.Length - 1, (int)((a + 2 * maxLen) / window));
                var best = lo;
                for (var w = lo; w <= hi; w++) if (probs[w] < probs[best]) best = w;
                var cut = Math.Clamp((best + 0.5) * window, a + maxLen, a + 2 * maxLen);
                res.Add((a, cut));
                a = cut;
            }
            res.Add((a, b));
        }
        return res;
    }

    /// <summary>Holes filled by the last <see cref="TranscribeWords"/> (for the bench).</summary>
    public int LastHolesFilled { get; private set; }

    private List<Word> FillHoles(List<Word> cw, short[] pcm, float[] probs, double a0, double b0)
    {
        const double window = 512.0 / SampleRate;
        double Vad(double x, double y)
        {
            int i = Math.Max(0, (int)(x / window)), j = Math.Min(probs.Length, (int)Math.Ceiling(y / window));
            if (j <= i) return 0;
            double sum = 0; for (var k = i; k < j; k++) sum += probs[k];
            return sum / (j - i);
        }
        var res = new List<Word>(cw);
        // holes between neighbouring words, and before the first / after the last word of the chunk
        var edges = new List<(double From, double To, double WinA, double WinB)>();
        if (cw.Count == 0) return res;
        edges.Add((a0 + _o.Pad, cw[0].Start, a0, cw[0].End));
        for (var i = 0; i + 1 < cw.Count; i++) edges.Add((cw[i].End, cw[i + 1].Start, cw[i].Start, cw[i + 1].End));
        edges.Add((cw[^1].End, b0 - _o.Pad, cw[^1].Start, b0));
        foreach (var (from, to, wa, wb) in edges)
        {
            if (to - from < HoleMin || Vad(from, to) < _o.HoleVad) continue;
            int s0 = Math.Max(0, (int)(wa * SampleRate)), s1 = Math.Min(pcm.Length, (int)(wb * SampleRate));
            if (s1 - s0 < 1600) continue;
            var chunk = new float[s1 - s0];
            for (var k = 0; k < chunk.Length; k++) chunk[k] = pcm[s0 + k] / 32768f;
            var (text, words, _) = Recognize(chunk, s0 / (double)SampleRate);
            if (IsJunkChunk(text)) continue;
            var got = words
                .Where(w => (w.Start + w.End) / 2 > from + 0.05 && (w.Start + w.End) / 2 < to - 0.05).ToList();
            if (got.Count == 0) continue;
            res.AddRange(got); LastHolesFilled++;
        }
        return res.OrderBy(w => w.Start).ToList();   // stable: words heard at the same frame keep their order (run 213)
    }

    /// <summary>Mean probability of the tokens the last <see cref="TranscribeWords"/> kept (null: none). Logged per
    /// video: speech in another language comes out as English-sounding words the model is unsure of, so this is the
    /// measurement a future "not English" check would be calibrated on.</summary>
    public double? LastConfidence { get; private set; }

    /// <summary>How many tokens <see cref="LastConfidence"/> averages.</summary>
    public int LastTokenCount { get; private set; }

    /// <summary><see cref="LanguageCheck.Score"/> of the words the last <see cref="TranscribeWords"/> returned.</summary>
    public double? LastForeignScore { get; private set; }

    /// <summary><see cref="LanguageCheck.NonLatinShare"/> of the words the last <see cref="TranscribeWords"/> returned.</summary>
    public double? LastNonLatin { get; private set; }

    /// <summary>Clear speech in the last <see cref="TranscribeWords"/>'s audio (seconds; <see cref="Speech"/>).</summary>
    public List<(double A, double B)> LastSpeech { get; private set; } = new();

    /// <summary>Sung phrases of the last <see cref="TranscribeWords"/> (<see cref="Lyrics.Sung"/>).</summary>
    public List<(double A, double B)> LastSung { get; private set; } = new();

    /// <summary>Every phrase of the last transcription that sounds sung, song or not (<see cref="Lyrics.Phrases"/>).</summary>
    public List<(double A, double B)> LastSungPhrases { get; private set; } = new();

    /// <summary>Clear speech, as VAD spans in seconds: stricter than the transcriber's own threshold (which also lets
    /// speech under music through), for finding stretches the speech model wrote nothing for.</summary>
    public static List<(double A, double B)> Speech(float[] probs, int samples) =>
        SileroVad.SpeechTimestamps(probs, samples, threshold: 0.5f, minSpeechMs: 500, minSilenceMs: 300, speechPadMs: 100)
            .Select(s => (s.Start / (double)SampleRate, s.End / (double)SampleRate)).ToList();

    public List<Word> TranscribeWords(short[] pcm, IProgress<double>? progress, CancellationToken ct)
    {
        double probSum = 0; var probCount = 0;
        LastConfidence = null; LastHolesFilled = 0;
        var probs = _vad.Probabilities(pcm, ct);
        LastSpeech = Speech(probs, pcm.Length);
        var spans = SileroVad.SpeechTimestamps(probs, pcm.Length, threshold: _o.VadThreshold, minSpeechMs: _o.MinSpeechMs,
            minSilenceMs: _o.MinSilenceMs, speechPadMs: _o.SpeechPadMs);
        if ((_o.CoverAll ?? _cohere is not null) && pcm.Length > 0) spans = new List<(int Start, int End)> { (0, pcm.Length) };
        var reg = Regions(spans, _o.Gap, MaxLen, probs);
        var duration = pcm.Length / (double)SampleRate;
        var words = new List<Word>();
        // Cohere: chunks decoded a few at a time (CohereAsr.RecognizeBatch); Parakeet one by one
        var group = _cohere is null ? 1 : Math.Max(1, _o.CohereBatch);
        for (var g = 0; g < reg.Count; g += group)
        {
            ct.ThrowIfCancellationRequested();
            var batch = new List<(int I, double A0, double B0, float[] Chunk)>();
            for (var i = g; i < Math.Min(reg.Count, g + group); i++)
            {
                var (a, b) = reg[i];
                double a0 = Math.Max(0, a - _o.Pad), b0 = Math.Min(duration, b + _o.Pad);
                int from = (int)(a0 * SampleRate), to = Math.Min(pcm.Length, (int)(b0 * SampleRate));
                if (to - from < 1600) continue;
                var chunk = new float[to - from];
                for (var k = 0; k < chunk.Length; k++) chunk[k] = pcm[from + k] / 32768f;
                batch.Add((i, a0, b0, chunk));
            }
            var results = batch.Count == 0 ? new List<(string, List<Word>, IEnumerable<double>)>()
                : _cohere is not null && batch.Count > 1
                    ? _cohere.RecognizeBatch(batch.Select(x => x.Chunk).ToList()).Select((r, k) =>
                        (r.Text, r.Words.Select(w => w with { Start = w.Start + batch[k].A0, End = w.End + batch[k].A0 }).ToList(), (IEnumerable<double>)r.TokenProbs)).ToList()
                    : batch.Select(x => Recognize(x.Chunk, x.A0)).ToList();
            for (var k = 0; k < batch.Count; k++)
            {
                var (i, a0, b0, _) = batch[k];
                var (text, cw, tokenProbs) = results[k];
                var lo = i == 0 ? -1.0 : (reg[i - 1].B + reg[i].A) / 2;
                var hi = i == reg.Count - 1 ? 1e9 : (reg[i].B + reg[i + 1].A) / 2;   // partition: padding must not duplicate neighbours' words
                if (IsJunkChunk(text)) continue;
                foreach (var p in tokenProbs) { probSum += p; probCount++; }
                if (HoleMin > 0) cw = FillHoles(cw, pcm, probs, a0, b0);
                words.AddRange(cw.Where(w => (w.Start + w.End) / 2 >= lo && (w.Start + w.End) / 2 < hi));
            }
            progress?.Report(Math.Min(reg.Count, g + group) / (double)reg.Count);
        }
        // stable: Parakeet's times are whole 80 ms frames, and two short words can start in the same one; List.Sort may
        // swap such words in a list this long ("I'm a" → "a I'm") (run 213)
        words = Derepeat(words.OrderBy(w => w.Start).ToList());
        if (_o.SilentVad > 0) words = DropSilent(words, probs, _o.SilentVad, _o.SilentProb);
        LastConfidence = probCount > 0 ? probSum / probCount : null;
        LastTokenCount = probCount;
        LastForeignScore = LanguageCheck.Score(words);
        LastNonLatin = LanguageCheck.NonLatinShare(words);
        LastSungPhrases = Lyrics.Phrases(words, probs);
        LastSung = Lyrics.InSongs(LastSungPhrases);
        return words;
    }

    /// <summary>Words the VAD hears no voice under (mean probability below <paramref name="vad"/>) that the model was
    /// also unsure of (confidence below <paramref name="prob"/>).</summary>
    public static List<Word> DropSilent(List<Word> words, float[] probs, double vad, double prob)
    {
        const double window = 512.0 / SampleRate;
        double Mean(double a, double b)
        {
            int i = Math.Clamp((int)(a / window), 0, Math.Max(0, probs.Length - 1));
            int j = Math.Clamp((int)Math.Ceiling(b / window), i + 1, probs.Length);
            double sum = 0; for (var k = i; k < j; k++) sum += probs[k];
            return j > i ? sum / (j - i) : 1;
        }
        return words.Where(w => w.Prob >= prob || Mean(w.Start, w.End) >= vad).ToList();
    }

    /// <summary>Drops decoder loops: the same 1-4 word phrase repeated more than <paramref name="maxRep"/> times in a row
    /// (port of _derepeat in engine/asubz_engine/transcribe.py, keep in step). Run 83: Scrubs S02E07 had "No," about 30
    /// times in 2.4 s where the show's own subtitles have no line, and the translations copied it.</summary>
    public static List<Word> Derepeat(List<Word> words, int maxRep = 4)
    {
        static string K(Word w) => w.Text.Trim().ToLowerInvariant();
        var outp = words;
        for (var n = 1; n <= 4; n++)
        {
            var res = new List<Word>(outp.Count);
            foreach (var w in outp)
            {
                res.Add(w);
                var k = res.Count;
                if (k < n * (maxRep + 1)) continue;
                var loop = true;
                for (var j = 1; j <= maxRep && loop; j++)
                    for (var q = 0; q < n && loop; q++)
                        if (K(res[k - n + q]) != K(res[k - n * (j + 1) + q])) loop = false;
                if (loop) res.RemoveRange(k - n, n);
            }
            outp = res;
        }
        return outp;
    }

    /// <summary>A chunk is a credit-line hallucination only when the junk phrase is (nearly) all it says: a chunk can
    /// hold up to 50 s of dialogue, and "thanks for watching the kids" is real speech (keep in step with junk_chunk in
    /// engine/asubz_engine/transcribe.py).</summary>
    public static bool IsJunkChunk(string text)
    {
        if (!Junk.IsMatch(text)) return false;
        var rest = Junk.Replace(text, " ");
        return rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit)) < 4;
    }

    public List<Cue> Transcribe(short[] pcm, IProgress<double>? progress, CancellationToken ct) =>
        CueBuilder.Build(TranscribeWords(pcm, progress, ct));

    public void Dispose() { _vad.Dispose(); _parakeet?.Dispose(); _cohere?.Dispose(); }
}

internal static class Assets
{
    public static byte[] Read(string name)
    {
        var asm = typeof(Assets).Assembly;
        var res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + name, StringComparison.Ordinal))
            ?? throw new FileNotFoundException($"embedded asset {name} missing");
        using var s = asm.GetManifestResourceStream(res)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>Reads the 16 kHz mono s16le WAV that ffmpeg writes.</summary>
/// <summary>Length of a FLAC file from its STREAMINFO header (ffmpeg fills in the sample count when it finishes a file).</summary>
public static class Flac
{
    /// <summary>Seconds of audio, or null when the header is missing or gives no sample count.</summary>
    public static double? Seconds(string path)
    {
        var h = new byte[26];
        using (var f = File.OpenRead(path))
            if (f.Read(h, 0, h.Length) < h.Length) return null;
        if (h[0] != (byte)'f' || h[1] != (byte)'L' || h[2] != (byte)'a' || h[3] != (byte)'C' || (h[4] & 0x7F) != 0) return null;
        const int si = 8;   // after "fLaC" and the 4-byte block header
        var rate = (h[si + 10] << 12) | (h[si + 11] << 4) | (h[si + 12] >> 4);
        var samples = ((long)(h[si + 13] & 0x0F) << 32) | ((long)h[si + 14] << 24) | ((long)h[si + 15] << 16) | ((long)h[si + 16] << 8) | h[si + 17];
        return rate > 0 && samples > 0 ? samples / (double)rate : null;
    }
}

public static class Wav
{
    /// <summary>The centre is used alone unless it is this much quieter (RMS) than the front pair: -20 dB. Over 45 shows'
    /// 5.1 tracks the centre was at most 10 dB under the front pair; a quad or fake-upmix track has none at all.</summary>
    public const double CentreFloor = 0.1;

    /// <summary>16 kHz audio for the recogniser: a mono WAV as it is; a two-track WAV from
    /// <see cref="Services.AudioExtractor.BuildSplitFilter"/> as its centre track when that carries sound, else centre +
    /// front pair (the old mix, peaks held under full scale). <paramref name="source"/> says which was used.</summary>
    public static short[] ReadDialogue16k(string path, out string source)
    {
        var (channels, offset, bytes) = Header(path, allowStereo: true);
        if (channels == 1) { source = "mono"; return ReadMono16k(path); }
        var frames = (int)(bytes / 4);
        double sc = 0, ss = 0;
        var buf = new byte[1 << 16];
        using (var fs = File.OpenRead(path))
        {
            fs.Seek(offset, SeekOrigin.Begin);
            long left = (long)frames * 4;
            while (left > 0)
            {
                var n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left)) & ~3;
                if (n <= 0) break;
                for (var i = 0; i < n; i += 4)
                {
                    double c = BitConverter.ToInt16(buf, i), s = BitConverter.ToInt16(buf, i + 2);
                    sc += c * c; ss += s * s;
                }
                left -= n;
            }
        }
        var centre = ss == 0 ? sc > 0 : Math.Sqrt(sc / ss) >= CentreFloor;
        source = centre ? "centre channel" : "centre + front mix (centre near silent)";
        var res = new short[frames];
        using (var fs = File.OpenRead(path))
        {
            fs.Seek(offset, SeekOrigin.Begin);
            var k = 0;
            while (k < frames)
            {
                var n = fs.Read(buf, 0, (int)Math.Min(buf.Length, (long)(frames - k) * 4)) & ~3;
                if (n <= 0) break;
                for (var i = 0; i < n; i += 4, k++)
                {
                    int c = BitConverter.ToInt16(buf, i), s = BitConverter.ToInt16(buf, i + 2);
                    res[k] = centre ? (short)c : (short)Math.Clamp(c + s, -31130, 31130);   // 0.95 of full scale, as the old limiter
                }
            }
        }
        return res;
    }

    /// <summary>Channels, data offset and data length of a 16 kHz 16-bit WAV.</summary>
    private static (int Channels, long Offset, long Bytes) Header(string path, bool allowStereo)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        string Id() => System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
        if (Id() != "RIFF") throw new InvalidDataException("not a WAV file");
        br.ReadInt32();
        if (Id() != "WAVE") throw new InvalidDataException("not a WAV file");
        var ch = 0;
        while (fs.Position + 8 <= fs.Length)
        {
            var id = Id();
            var size = br.ReadUInt32();
            if (id == "fmt ")
            {
                var fmt = br.ReadBytes((int)size);
                ch = BitConverter.ToInt16(fmt, 2); int rate = BitConverter.ToInt32(fmt, 4), bits = BitConverter.ToInt16(fmt, 14);
                if (!(ch == 1 || (allowStereo && ch == 2)) || rate != LocalTranscriber.SampleRate || bits != 16)
                    throw new InvalidDataException($"expected 16 kHz {(allowStereo ? "mono or stereo" : "mono")} 16-bit, got {rate} Hz {ch} ch {bits} bit");
                if ((size & 1) == 1) br.ReadByte();
            }
            else if (id == "data")
            {
                if (ch == 0) throw new InvalidDataException("WAV data chunk comes before its format chunk");
                var bytes = size == 0 || size == uint.MaxValue || fs.Position + size > fs.Length ? fs.Length - fs.Position : size;
                return (ch, fs.Position, bytes);
            }
            else fs.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException("WAV has no data chunk");
    }

    public static short[] ReadMono16k(string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        // chunk ids are 4 raw bytes: ReadChars would decode UTF-8 and could swallow more than 4 bytes of a binary id
        string Id() => System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
        if (Id() != "RIFF") throw new InvalidDataException("not a WAV file");
        br.ReadInt32();
        if (Id() != "WAVE") throw new InvalidDataException("not a WAV file");
        var fmtSeen = false;
        while (fs.Position + 8 <= fs.Length)
        {
            var id = Id();
            var size = br.ReadUInt32();
            if (id == "fmt ")
            {
                var fmt = br.ReadBytes((int)size);
                int ch = BitConverter.ToInt16(fmt, 2), rate = BitConverter.ToInt32(fmt, 4), bits = BitConverter.ToInt16(fmt, 14);
                if (ch != 1 || rate != LocalTranscriber.SampleRate || bits != 16) throw new InvalidDataException($"expected 16 kHz mono 16-bit, got {rate} Hz {ch} ch {bits} bit");
                if ((size & 1) == 1) br.ReadByte();
                fmtSeen = true;
            }
            else if (id == "data")
            {
                if (!fmtSeen) throw new InvalidDataException("WAV data chunk comes before its format chunk");
                // ffmpeg may leave 0/0xFFFFFFFF when it could not seek back; then read to the end of the file
                var bytes = size == 0 || size == uint.MaxValue || fs.Position + size > fs.Length ? fs.Length - fs.Position : size;
                var samples = new short[bytes / 2];
                var span = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan());
                fs.ReadExactly(span);
                return samples;
            }
            else fs.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException("WAV has no data chunk");
    }
}
