using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>Silero VAD v6 (batched export from faster-whisper, MIT). Port of faster_whisper.vad: probabilities per
/// 512-sample window, then get_speech_timestamps.</summary>
public sealed class SileroVad : IDisposable
{
    private const int Window = 512, Context = 64, Batch = 10000;
    private readonly InferenceSession _session;

    public SileroVad(byte[] model)
    {
        NativeLoader.Ensure();
        using var opts = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1, EnableCpuMemArena = false, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
        _session = new InferenceSession(model, opts);
    }

    public float[] Probabilities(short[] pcm, CancellationToken ct)
    {
        // same padding as faster-whisper: always adds 1..512 samples
        var padded = pcm.Length + (Window - pcm.Length % Window);
        var windows = padded / Window;
        var probs = new float[windows];
        var h = new DenseTensor<float>(new[] { 1, 1, 128 });
        var c = new DenseTensor<float>(new[] { 1, 1, 128 });
        for (var start = 0; start < windows; start += Batch)
        {
            ct.ThrowIfCancellationRequested();
            var rows = Math.Min(Batch, windows - start);
            var input = new DenseTensor<float>(new[] { rows, Window + Context });
            var buf = input.Buffer.Span;
            for (var r = 0; r < rows; r++)
            {
                var wi = start + r;
                var row = buf.Slice(r * (Window + Context), Window + Context);
                if (wi > 0) Fill(pcm, wi * Window - Context, row[..Context]);   // previous window's last 64 samples
                Fill(pcm, wi * Window, row[Context..]);
            }
            using var res = _session.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor("input", input),
                NamedOnnxValue.CreateFromTensor("h", h),
                NamedOnnxValue.CreateFromTensor("c", c),
            });
            var list = res.ToList();
            var p = list.First(x => x.Name == "speech_probs").AsTensor<float>();
            for (var r = 0; r < rows; r++) probs[start + r] = p.GetValue(r);
            h = Clone(list.First(x => x.Name == "hn").AsTensor<float>());
            c = Clone(list.First(x => x.Name == "cn").AsTensor<float>());
        }
        return probs;
    }

    private static DenseTensor<float> Clone(Tensor<float> t) => new(t.ToArray(), new[] { 1, 1, 128 });

    private static void Fill(short[] pcm, int from, Span<float> dst)
    {
        for (var i = 0; i < dst.Length; i++)
        {
            var k = from + i;
            dst[i] = k >= 0 && k < pcm.Length ? pcm[k] / 32768f : 0f;
        }
    }

    /// <summary>Speech spans in samples (faster_whisper get_speech_timestamps).</summary>
    public static List<(int Start, int End)> SpeechTimestamps(float[] probs, int audioLength, float threshold = 0.5f,
        int minSpeechMs = 0, int minSilenceMs = 2000, int speechPadMs = 400, int sampleRate = 16000)
    {
        var negThreshold = Math.Max(threshold - 0.15f, 0.01f);
        double minSpeech = sampleRate * minSpeechMs / 1000.0, pad = sampleRate * speechPadMs / 1000.0;
        double minSilence = sampleRate * minSilenceMs / 1000.0, minSilenceAtMax = sampleRate * 98 / 1000.0;
        var speeches = new List<(int Start, int End)>();
        var triggered = false;
        int curStart = 0, tempEnd = 0, prevEnd = 0, nextStart = 0;
        var hasCur = false;

        for (var i = 0; i < probs.Length; i++)
        {
            var p = probs[i];
            var pos = Window * i;
            if (p >= threshold && tempEnd != 0)
            {
                tempEnd = 0;
                if (nextStart < prevEnd) nextStart = pos;
            }
            if (p >= threshold && !triggered)
            {
                triggered = true; curStart = pos; hasCur = true;
                continue;
            }
            // max_speech_duration_s is infinite in our use, so the "split long speech" branch never applies
            if (p < negThreshold && triggered)
            {
                if (tempEnd == 0) tempEnd = pos;
                if (pos - tempEnd > minSilenceAtMax) prevEnd = tempEnd;
                if (pos - tempEnd < minSilence) continue;
                if (tempEnd - curStart > minSpeech) speeches.Add((curStart, tempEnd));
                hasCur = false;
                prevEnd = nextStart = tempEnd = 0;
                triggered = false;
            }
        }
        if (hasCur && audioLength - curStart > minSpeech) speeches.Add((curStart, audioLength));

        for (var i = 0; i < speeches.Count; i++)
        {
            var (s, e) = speeches[i];
            if (i == 0) s = (int)Math.Max(0, s - pad);
            if (i != speeches.Count - 1)
            {
                var silence = speeches[i + 1].Start - e;
                if (silence < 2 * pad)
                {
                    e += silence / 2;
                    speeches[i + 1] = ((int)Math.Max(0, speeches[i + 1].Start - silence / 2), speeches[i + 1].End);
                }
                else
                {
                    e = (int)Math.Min(audioLength, e + pad);
                    speeches[i + 1] = ((int)Math.Max(0, speeches[i + 1].Start - pad), speeches[i + 1].End);
                }
            }
            else e = (int)Math.Min(audioLength, e + pad);
            speeches[i] = (s, e);
        }
        return speeches;
    }

    public void Dispose() => _session.Dispose();
}
