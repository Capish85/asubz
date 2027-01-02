using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>Whether a phrase that sounds sung (<see cref="Lyrics.Phrases"/>) is singing, by CED tiny (AudioSet's 527
/// sound classes; Apache-2.0, ONNX by the sherpa-onnx project): the highest of its singing classes over 10 s from 2 s
/// before the phrase. The surrounding music is what it hears: over the phrase alone it didn't separate (run 361). Run 363,
/// against the same phrases: a superhero film's sung phrases on its songs all kept and none of the 77 a villain speaks
/// slowly over the score; a horror film's 16 shouted ones none; the nine clips' phrases on official lyrics 9 of 11.</summary>
public sealed class SongCheck : IDisposable
{
    /// <summary>A phrase is singing at this score or more (0.01 kept one shouted line of the horror film).</summary>
    public const float Threshold = 0.03f;
    public const double Before = 2, Window = 10;

    /// <summary>Singing, Male/Female/Child/Synthetic singing, Vocal music, A capella.</summary>
    public static readonly int[] SingingClasses = { 27, 32, 33, 34, 35, 254, 255 };

    private const int NFft = 512, Hop = 160, Mels = 64, Rate = 16000;
    private static readonly double[] HannWindow = Enumerable.Range(0, NFft).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft)).ToArray();
    private static readonly double[,] MelBank = BuildMelBank();
    private readonly InferenceSession _s;

    public SongCheck(string modelPath, int threads)
    {
        NativeLoader.Ensure();
        using var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        o.IntraOpNumThreads = Math.Max(1, threads); o.InterOpNumThreads = 1;
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _s = new InferenceSession(modelPath, o);
    }

    /// <summary>The phrases that are singing.</summary>
    public List<(double A, double B)> Confirm(IReadOnlyList<(double A, double B)> phrases, short[] pcm, CancellationToken ct)
    {
        var res = new List<(double A, double B)>();
        foreach (var p in phrases)
        {
            ct.ThrowIfCancellationRequested();
            if (Singing(pcm, p.A) >= Threshold) res.Add(p);
        }
        return res;
    }

    /// <summary>The singing score of the 10 s from 2 s before <paramref name="start"/>.</summary>
    public float Singing(short[] pcm, double start)
    {
        // a full 10 s where the audio has them: near its end the window slides back (a short window hears too little of
        // the music: run 365, a song's last line in a 14 s clip scored under the threshold)
        var from = Math.Max(0, Math.Min(start - Before, pcm.Length / (double)Rate - Window));
        int a = Math.Clamp((int)(from * Rate), 0, pcm.Length);
        int b = Math.Clamp((int)((from + Window) * Rate), a, pcm.Length);
        if (b - a < NFft) return 0;
        var x = new float[b - a];
        for (var i = 0; i < x.Length; i++) x[i] = pcm[a + i] / 32768f;
        var (feats, frames) = Features(x);
        using var res = _s.Run(new[] { NamedOnnxValue.CreateFromTensor("feats", new DenseTensor<float>(feats, new[] { 1, Mels, frames })) });
        var prob = res.First().AsTensor<float>();
        return SingingClasses.Max(c => prob[0, c]);
    }

    /// <summary>64 log-mel bands in dB (0–8 kHz, HTK scale, 512-point periodic Hann frames every 10 ms, reflect-padded),
    /// floored 120 dB under the loudest: CED's features, checked against its test sounds. Band-major: [band * frames + t].</summary>
    public static (float[] Feats, int Frames) Features(float[] x)
    {
        var pad = NFft / 2;
        var p = new float[x.Length + 2 * pad];
        for (var i = 0; i < p.Length; i++)
        {
            var j = i - pad;
            if (j < 0) j = -j;
            if (j >= x.Length) j = 2 * (x.Length - 1) - j;
            p[i] = x[Math.Clamp(j, 0, x.Length - 1)];
        }
        var frames = (p.Length - NFft) / Hop + 1;
        var db = new double[Mels * frames];
        var buf = new Complex[NFft];
        var power = new double[NFft / 2 + 1];
        var max = double.MinValue;
        for (var t = 0; t < frames; t++)
        {
            for (var i = 0; i < NFft; i++) buf[i] = new Complex(p[t * Hop + i] * HannWindow[i], 0);
            SpeakerTurns.Fft(buf);
            for (var k = 0; k < power.Length; k++) power[k] = buf[k].Real * buf[k].Real + buf[k].Imaginary * buf[k].Imaginary;
            for (var m = 0; m < Mels; m++)
            {
                double e = 0;
                for (var k = 0; k < power.Length; k++) e += MelBank[m, k] * power[k];
                var v = 10 * Math.Log10(Math.Max(e, 1e-10));
                db[m * frames + t] = v;
                if (v > max) max = v;
            }
        }
        var feats = new float[db.Length];
        for (var i = 0; i < db.Length; i++) feats[i] = (float)Math.Max(db[i], max - 120);
        return (feats, frames);
    }

    private static double[,] BuildMelBank()
    {
        static double HzToMel(double f) => 2595 * Math.Log10(1 + f / 700);
        static double MelToHz(double m) => 700 * (Math.Pow(10, m / 2595) - 1);
        var bins = NFft / 2 + 1;
        var top = HzToMel(Rate / 2.0);
        var pts = Enumerable.Range(0, Mels + 2).Select(i => MelToHz(top * i / (Mels + 1))).ToArray();
        var fb = new double[Mels, bins];
        for (var m = 0; m < Mels; m++)
            for (var k = 0; k < bins; k++)
            {
                var f = k * (Rate / 2.0) / (bins - 1);
                double l = pts[m], c = pts[m + 1], r = pts[m + 2];
                fb[m, k] = Math.Max(0, Math.Min((f - l) / (c - l), (r - f) / (r - c)));
            }
        return fb;
    }

    public void Dispose() => _s.Dispose();
}
