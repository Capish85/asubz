using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>Reads text lines from an image: PaddleOCR's PP-OCRv3 mobile text detector and PP-OCRv5 English recogniser
/// (Apache-2.0). Used for subtitles burned into the picture, so it expects light, horizontal lines of text.</summary>
public sealed class ScreenText : IDisposable
{
    public sealed record Line(string Text, double Confidence, int X1, int Y1, int X2, int Y2);

    private const int RecHeight = 48;
    private readonly InferenceSession _det, _rec;
    private readonly string[] _chars;

    public ScreenText(string dir, int threads)
    {
        SessionOptions Opts() => new()
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            IntraOpNumThreads = Math.Max(1, threads), InterOpNumThreads = 1,
        };
        using (var o = Opts()) _det = new InferenceSession(Path.Combine(dir, "det.onnx"), o);
        using (var o = Opts()) _rec = new InferenceSession(Path.Combine(dir, "rec.onnx"), o);
        _chars = Chars(File.ReadAllText(Path.Combine(dir, "dict.txt")));
    }

    /// <summary>Class 0 is the CTC blank, then the dictionary's characters (one per line), then the space.</summary>
    public static string[] Chars(string dict)
    {
        var lines = dict.Replace("\r", "").Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        return new[] { "" }.Concat(lines).Append(" ").ToArray();
    }

    public void Dispose() { _det.Dispose(); _rec.Dispose(); }

    /// <summary>Text lines in a BGR image (3 bytes a pixel, rows top to bottom), top to bottom, left to right.</summary>
    public List<Line> Read(byte[] bgr, int width, int height)
    {
        var boxes = Detect(bgr, width, height);
        var res = new List<Line>();
        foreach (var (x1, y1, x2, y2) in boxes.OrderBy(b => b.Y1 / 20).ThenBy(b => b.X1))
        {
            var (text, conf) = Recognise(bgr, width, x1, y1, x2, y2);
            if (text.Length > 0) res.Add(new Line(text, conf, x1, y1, x2, y2));
        }
        return res;
    }

    private List<(int X1, int Y1, int X2, int Y2)> Detect(byte[] bgr, int w, int h)
    {
        // the detector wants sides that are multiples of 32
        int dw = Math.Max(32, (w + 31) / 32 * 32), dh = Math.Max(32, (h + 31) / 32 * 32);
        var x = new DenseTensor<float>(new[] { 1, 3, dh, dw });
        float[] mean = { 0.406f, 0.456f, 0.485f }, std = { 0.225f, 0.224f, 0.229f };   // ImageNet, in BGR order
        for (var y = 0; y < dh; y++)
            for (var xx = 0; xx < dw; xx++)
            {
                int sy = Math.Min(h - 1, y * h / dh), sx = Math.Min(w - 1, xx * w / dw), i = (sy * w + sx) * 3;
                for (var c = 0; c < 3; c++) x[0, c, y, xx] = (bgr[i + c] / 255f - mean[c]) / std[c];
            }
        using var outs = _det.Run(new[] { NamedOnnxValue.CreateFromTensor(_det.InputMetadata.Keys.First(), x) });
        var p = outs.First().AsTensor<float>();
        var boxes = Boxes(p, dw, dh);
        return boxes.Select(b => (b.X1 * w / dw, b.Y1 * h / dh, Math.Min(w, (b.X2 * w + dw - 1) / dw), Math.Min(h, (b.Y2 * h + dh - 1) / dh)))
            .Where(b => b.Item3 - b.Item1 >= 4 && b.Item4 - b.Item2 >= 4).ToList();
    }

    /// <summary>DB post-processing: connected regions of the probability map above 0.3, kept when their mean is at least
    /// 0.6 and they are big enough, each grown by the "unclip" distance (1.5 × area / perimeter) the detector was trained with.</summary>
    public static List<(int X1, int Y1, int X2, int Y2)> Boxes(Tensor<float> p, int w, int h)
    {
        var seen = new bool[w * h];
        var res = new List<(int, int, int, int)>();
        var stack = new Stack<int>();
        for (var start = 0; start < w * h; start++)
        {
            if (seen[start] || p[0, 0, start / w, start % w] <= 0.3f) continue;
            seen[start] = true; stack.Push(start);
            int n = 0, x1 = w, y1 = h, x2 = 0, y2 = 0; double sum = 0;
            while (stack.Count > 0)
            {
                var i = stack.Pop(); int y = i / w, x = i % w;
                n++; sum += p[0, 0, y, x];
                x1 = Math.Min(x1, x); x2 = Math.Max(x2, x + 1); y1 = Math.Min(y1, y); y2 = Math.Max(y2, y + 1);
                void Try(int yy, int xx)
                {
                    if (yy < 0 || yy >= h || xx < 0 || xx >= w) return;
                    var j = yy * w + xx;
                    if (seen[j] || p[0, 0, yy, xx] <= 0.3f) return;
                    seen[j] = true; stack.Push(j);
                }
                Try(y + 1, x); Try(y - 1, x); Try(y, x + 1); Try(y, x - 1);
            }
            if (n < 20 || sum / n < 0.6) continue;
            int bw = x2 - x1, bh = y2 - y1;
            var d = (int)(1.5 * bw * bh / (2.0 * (bw + bh)));
            res.Add((Math.Max(0, x1 - d), Math.Max(0, y1 - d), Math.Min(w, x2 + d), Math.Min(h, y2 + d)));
        }
        return res;
    }

    private (string Text, double Confidence) Recognise(byte[] bgr, int w, int x1, int y1, int x2, int y2)
    {
        int cw = x2 - x1, ch = y2 - y1;
        var nw = Math.Clamp((int)Math.Round(cw * (double)RecHeight / ch), 8, 2400);
        var x = new DenseTensor<float>(new[] { 1, 3, RecHeight, nw });
        for (var y = 0; y < RecHeight; y++)
            for (var xx = 0; xx < nw; xx++)
            {
                int sy = y1 + y * ch / RecHeight, sx = x1 + xx * cw / nw, i = (sy * w + sx) * 3;
                for (var c = 0; c < 3; c++) x[0, c, y, xx] = bgr[i + c] / 127.5f - 1f;
            }
        using var outs = _rec.Run(new[] { NamedOnnxValue.CreateFromTensor(_rec.InputMetadata.Keys.First(), x) });
        var o = outs.First().AsTensor<float>();
        return Decode(o, _chars);
    }

    /// <summary>Greedy CTC: the best class per step, repeats merged, blanks dropped. Confidence: mean probability of the
    /// characters kept.</summary>
    public static (string Text, double Confidence) Decode(Tensor<float> o, string[] chars)
    {
        int steps = o.Dimensions[1], classes = o.Dimensions[2], prev = 0;
        var sb = new System.Text.StringBuilder(); double sum = 0; var n = 0;
        for (var t = 0; t < steps; t++)
        {
            int best = 0; var bp = float.MinValue;
            for (var k = 0; k < classes; k++) if (o[0, t, k] > bp) { bp = o[0, t, k]; best = k; }
            if (best != prev && best != 0 && best < chars.Length) { sb.Append(chars[best]); sum += bp; n++; }
            prev = best;
        }
        return (sb.ToString().Trim(), n > 0 ? sum / n : 0);
    }
}
