using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>Speaker dashes ("- Where is he?\n- Gone."): a cue holding two sentences gets a dash per turn when the two
/// voices clearly differ (run 118). The voices are compared with a WeSpeaker ResNet34 speaker embedding (VoxCeleb). On
/// 253 two-sentence official cues of nine TV clips, 65 of them speaker changes, a cosine below <see cref="Threshold"/>
/// caught 46% of the changes and 5% of the same-speaker pairs: about three dashes in four right, the rest left as now.</summary>
public sealed class SpeakerTurns : IDisposable
{
    public const double Threshold = 0.075;
    public const double MinSeconds = 0.5;     // each sentence: shorter says too little about the voice
    public const double MaxSeconds = 6.0;     // the sentence end nearest the boundary is enough

    private readonly InferenceSession _s;
    private readonly string _input;

    public SpeakerTurns(string modelPath, int threads)
    {
        NativeLoader.Ensure();
        using var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        o.IntraOpNumThreads = Math.Max(1, threads); o.InterOpNumThreads = 1;
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _s = new InferenceSession(modelPath, o);
        _input = _s.InputMetadata.Keys.First();
    }

    public void Dispose() => _s.Dispose();

    /// <summary>The voice of pcm[from..to) (16 kHz), or null when too short.</summary>
    public float[]? Embed(short[] pcm, int from, int to)
    {
        var f = Fbank(pcm, Math.Max(0, from), Math.Min(pcm.Length, to));
        if (f is null) return null;
        var n = f.Length / Bins;
        var t = new DenseTensor<float>(f, new[] { 1, n, Bins });
        using var r = _s.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, t) });
        return r.First().AsEnumerable<float>().ToArray();
    }

    public static double Cosine(float[] a, float[] b)
    {
        double d = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { d += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na > 0 && nb > 0 ? d / Math.Sqrt(na * nb) : 1;
    }

    // "Mr. Smith", "Dr. Kay", "the U.S. Army": a full stop that doesn't end a sentence (run 122)
    private static readonly Regex Abbreviation = new(@"^(?:(?:Mr|Mrs|Ms|Dr|St|Jr|Sr|Prof|Lt|Sgt|Capt|Col|Gen|Rev|vs|etc|Hr|Fr|Nr|bzw|ca|Mme|Mlle|Sra|Sr)\.|(?:\p{L}\.){2,})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SentenceEnd = new(@"[.?!…][""”')\]]*$", RegexOptions.Compiled);

    /// <summary>The inner sentence boundary of a cue's words: the index of the second sentence's first word, when there
    /// is exactly one (a dash pair has two turns), else -1.</summary>
    public static int Boundary(IReadOnlyList<Word> w)
    {
        var at = -1;
        for (var k = 0; k + 1 < w.Count; k++)
            if (SentenceEnd.IsMatch(w[k].Text.Trim()) && !Abbreviation.IsMatch(w[k].Text.Trim()))
            {
                if (at >= 0) return -1;
                at = k + 1;
            }
        return at;
    }

    /// <summary>Start times of second sentences spoken by another voice, one per cue at most.</summary>
    public List<double> Changes(IReadOnlyList<Cue> cues, IReadOnlyList<Word> words, short[] pcm, CancellationToken ct)
    {
        var res = new List<double>();
        var i = 0;
        foreach (var c in cues)
        {
            ct.ThrowIfCancellationRequested();
            if (c.Text.TrimStart().StartsWith('-') || c.Text.Contains('♪')) continue;
            while (i < words.Count && words[i].Start < c.Start - 0.01) i++;
            var w = new List<Word>();
            for (var j = i; j < words.Count && words[j].Start < c.End; j++) w.Add(words[j]);
            var k = Boundary(w);
            if (k < 0) continue;
            double a0 = Math.Max(w[0].Start, w[k - 1].End - MaxSeconds), a1 = w[k - 1].End;
            double b0 = w[k].Start, b1 = Math.Min(w[^1].End, w[k].Start + MaxSeconds);
            if (a1 - a0 < MinSeconds || b1 - b0 < MinSeconds) continue;
            var ea = Embed(pcm, (int)(a0 * 16000), (int)(a1 * 16000));
            var eb = Embed(pcm, (int)(b0 * 16000), (int)(b1 * 16000));
            if (ea is not null && eb is not null && Cosine(ea, eb) < Threshold) res.Add(w[k].Start);
        }
        return res;
    }

    /// <summary>Gives the cues holding a change two dashed turns. Returns how many.</summary>
    public static int Mark(List<Cue> cues, List<Word> words, IReadOnlyCollection<double> changes)
    {
        if (changes.Count == 0) return 0;
        var n = 0;
        var i = 0;
        foreach (var c in cues)
        {
            while (i < words.Count && words[i].Start < c.Start - 0.01) i++;
            var w = new List<Word>();
            for (var j = i; j < words.Count && words[j].Start < c.End; j++) w.Add(words[j]);
            var k = Boundary(w);
            if (k < 0 || !changes.Any(t => Math.Abs(t - w[k].Start) < 0.005) || c.Text.TrimStart().StartsWith('-')) continue;
            var flat = string.Join(' ', c.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var first = string.Join(' ', w.Take(k).Select(x => x.Text.Trim()));
            if (!flat.StartsWith(first, StringComparison.Ordinal) || flat.Length <= first.Length) continue;   // text changed since
            c.Text = CueBuilder.Wrap($"- {first} - {flat[first.Length..].Trim()}");
            n++;
        }
        return n;
    }

    // Kaldi fbank as WeSpeaker uses it: 25 ms Povey window, 10 ms shift, pre-emphasis 0.97, DC removed, 80 log mel bins
    // 20-7600 Hz (not librosa), samples at 16-bit scale; then the mean over time taken off each bin
    private const int Bins = 80, Frame = 400, Shift = 160, NFft = 512;
    private static readonly double[] Window = Enumerable.Range(0, Frame).Select(i => Math.Pow(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Frame - 1)), 0.85)).ToArray();
    private static readonly (int Lo, float[] W)[] Mel = MelBank();

    private static (int, float[])[] MelBank()
    {
        static double M(double f) => 1127 * Math.Log(1 + f / 700);
        double ml = M(20), mh = M(7600), d = (mh - ml) / (Bins + 1);
        var bank = new (int, float[])[Bins];
        for (var b = 0; b < Bins; b++)
        {
            double l = ml + b * d, c = ml + (b + 1) * d, r = ml + (b + 2) * d;
            var w = new float[NFft / 2 + 1];
            int lo = -1, hi = -1;
            for (var k = 0; k < NFft / 2; k++)
            {
                var m = M(k * 16000.0 / NFft);
                var v = Math.Max(0, Math.Min((m - l) / (c - l), (r - m) / (r - c)));
                if (v > 0) { w[k] = (float)v; if (lo < 0) lo = k; hi = k; }
            }
            bank[b] = lo < 0 ? (0, Array.Empty<float>()) : (lo, w[lo..(hi + 1)]);
        }
        return bank;
    }

    public static float[]? Fbank(short[] pcm, int from, int to)
    {
        var len = to - from;
        if (len < Frame) return null;
        var n = 1 + (len - Frame) / Shift;
        var feats = new float[n * Bins];
        var x = new double[Frame];
        var buf = new Complex[NFft];
        var power = new double[NFft / 2 + 1];
        for (var t = 0; t < n; t++)
        {
            var o = from + t * Shift;
            double mean = 0;
            for (var i = 0; i < Frame; i++) { x[i] = pcm[o + i]; mean += x[i]; }
            mean /= Frame;
            for (var i = 0; i < Frame; i++) x[i] -= mean;
            for (var i = Frame - 1; i > 0; i--) x[i] -= 0.97 * x[i - 1];
            x[0] -= 0.97 * x[0];
            for (var i = 0; i < NFft; i++) buf[i] = i < Frame ? new Complex(x[i] * Window[i], 0) : Complex.Zero;
            Fft(buf);
            for (var k = 0; k <= NFft / 2; k++) power[k] = buf[k].Real * buf[k].Real + buf[k].Imaginary * buf[k].Imaginary;
            for (var b = 0; b < Bins; b++)
            {
                var (lo, w) = Mel[b];
                double e = 0;
                for (var k = 0; k < w.Length; k++) e += w[k] * power[lo + k];
                feats[t * Bins + b] = (float)Math.Log(Math.Max(e, 1.1920929e-07));
            }
        }
        for (var b = 0; b < Bins; b++)
        {
            double m = 0;
            for (var t = 0; t < n; t++) m += feats[t * Bins + b];
            m /= n;
            for (var t = 0; t < n; t++) feats[t * Bins + b] -= (float)m;
        }
        return feats;
    }

    internal static void Fft(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * Math.PI / len;
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var j = 0; j < len / 2; j++)
                {
                    var u = a[i + j]; var v = a[i + j + len / 2] * w;
                    a[i + j] = u + v; a[i + j + len / 2] = u - v; w *= wl;
                }
            }
        }
    }
}
