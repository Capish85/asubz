using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>Cohere Transcribe 2 Nano (Apache 2.0), exported to ONNX by engine/export/cohere_export.py: an encoder that
/// gives the decoder's cross-attention keys/values and the logits of two word-timing heads, and a decoder step with a
/// self-attention cache. Greedy decoding in verbatim English; words are timed as the transformers processor does
/// (align_word_timestamps): a CTC forced alignment of each word's labels on the timestamp head, then the word boundary
/// head places each start and end near those. Run 94: 95.1% of official-subtitle words found against Parakeet's 93.7%.
/// Features are the same NeMo log-mel spectrogram as Parakeet's (nemo128.onnx; mean difference 0.001).</summary>
public sealed class CohereAsr : IDisposable
{
    private const int Sub = 8;                 // spectrogram frames per encoder frame
    private const double Hop = 0.01;           // seconds per spectrogram frame
    private const int MaxTokens = 440;
    private readonly InferenceSession _pre, _enc, _dec;
    private readonly string[] _pieces;
    private readonly bool[] _special;
    private readonly long[] _prompt;
    private readonly int _eos, _layers, _kvHeads, _headDim, _window, _minDur;
    private readonly double _penalty;
    private readonly Bpe _align;

    /// <summary>The video's character names to steer the decoding toward (<see cref="NameBoost"/>), or null.</summary>
    public NameBoost? Boost { get; set; }

    /// <summary>The model's word pieces by id, for building a <see cref="NameBoost"/>.</summary>
    public IReadOnlyList<string> Pieces => _pieces;

    public CohereAsr(string modelDir, byte[] preprocessor, int threads)
    {
        NativeLoader.Ensure();
        var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, "asubz_cohere.json"))).RootElement;
        _prompt = cfg.GetProperty("prompt").EnumerateArray().Select(x => x.GetInt64()).ToArray();
        _eos = cfg.GetProperty("eos").GetInt32();
        _layers = cfg.GetProperty("layers").GetInt32(); _kvHeads = cfg.GetProperty("kv_heads").GetInt32(); _headDim = cfg.GetProperty("head_dim").GetInt32();
        _window = cfg.GetProperty("boundary_window").GetInt32(); _minDur = cfg.GetProperty("boundary_min_frames").GetInt32();
        _penalty = cfg.GetProperty("boundary_penalty").GetDouble();
        (_pieces, _special) = LoadPieces(Path.Combine(modelDir, "tokenizer.json"));
        _align = Bpe.Load(Path.Combine(modelDir, "alignment_tokenizer.json"));

        SessionOptions Opts(int t)
        {
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            o.IntraOpNumThreads = Math.Max(1, t); o.InterOpNumThreads = 1;
            o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            o.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
            return o;
        }
        using (var o = Opts(threads)) _pre = new InferenceSession(preprocessor, o);
        using (var o = Opts(threads)) _enc = new InferenceSession(ParakeetTdt.ModelFile(modelDir, "encoder"), o);
        // the decoder is limited by reading its weights, not by arithmetic: 2 threads decode as fast as 4 or 6 (run 143)
        using (var o = Opts(Math.Min(threads, 2))) _dec = new InferenceSession(ParakeetTdt.ModelFile(modelDir, "decoder"), o);
    }

    private static (string[] Pieces, bool[] Special) LoadPieces(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var vocab = doc.RootElement.GetProperty("model").GetProperty("vocab");
        var pairs = vocab.EnumerateObject().Select(p => (p.Name, Id: p.Value.GetInt32())).ToList();
        var pieces = new string[pairs.Max(p => p.Id) + 1];
        foreach (var (n, id) in pairs) pieces[id] = n;
        var special = new bool[pieces.Length];
        if (doc.RootElement.TryGetProperty("added_tokens", out var added))
            foreach (var a in added.EnumerateArray())
                if (a.GetProperty("special").GetBoolean() && a.GetProperty("id").GetInt32() is var i && i < special.Length) special[i] = true;
        return (pieces, special);
    }

    /// <summary>One chunk of 16 kHz mono audio (at most ~35 s, the model's training length) → its text, the words with
    /// times relative to the chunk and the lowest token probability in each, and every token's probability.</summary>
    public (string Text, List<Word> Words, List<double> TokenProbs) Recognize(float[] samples) => RecognizeBatch(new[] { samples })[0];

    /// <summary>Chunks decoded together (run 143): the decoder is limited by reading its 369 MB of weights each step, not
    /// by arithmetic, so one step for several chunks costs little more than for one. Each chunk is encoded on its own; in
    /// the decoder the shorter ones are padded and masked out by the padding bias, and a chunk leaves the batch when it
    /// ends. Same results as one at a time, apart from rounding in the batched sums.</summary>
    public List<(string Text, List<Word> Words, List<double> TokenProbs)> RecognizeBatch(IReadOnlyList<float[]> chunks)
    {
        var enc = chunks.Select(Encode).ToList();
        try
        {
            var tokens = Decode(enc);
            return enc.Select((e, i) =>
            {
                var (text, words, wordProbs) = Detokenize(tokens[i]);
                return (text, Time(words, wordProbs, e.Ts, e.Wb, e.Len), tokens[i].Select(x => x.Prob).ToList());
            }).ToList();
        }
        finally { foreach (var e in enc) e.Results.Dispose(); }
    }

    /// <summary>A chunk's encoder outputs, in the runtime's buffers until the batch is decoded and timed.</summary>
    private sealed record Encoded(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Results, DenseTensor<float> CrossK, DenseTensor<float> CrossV,
        DenseTensor<float> Bias, DenseTensor<float> Ts, DenseTensor<float> Wb, int Len, int Frames);

    private Encoded Encode(float[] samples)
    {
        var wave = new DenseTensor<float>(samples, new[] { 1, samples.Length });
        var waveLen = new DenseTensor<long>(new long[] { samples.Length }, new[] { 1 });
        using var pre = _pre.Run(new[] { NamedOnnxValue.CreateFromTensor("waveforms", wave), NamedOnnxValue.CreateFromTensor("waveforms_lens", waveLen) });
        var f = pre.First(x => x.Name == "features").AsTensor<float>();       // 1 x 128 x T
        var len = (int)pre.First(x => x.Name == "features_lens").AsTensor<long>().GetValue(0);
        int mel = f.Dimensions[1], t = f.Dimensions[2];
        var feats = new DenseTensor<float>(new[] { 1, t, mel });
        for (var i = 0; i < t; i++) for (var m = 0; m < mel; m++) feats[0, i, m] = f[0, m, i];
        var mask = new DenseTensor<bool>(new[] { 1, t });
        for (var i = 0; i < t; i++) mask[0, i] = i < len;
        var r = _enc.Run(new[] { NamedOnnxValue.CreateFromTensor("features", feats), NamedOnnxValue.CreateFromTensor("mask", mask) });
        DenseTensor<float> Get(string n) => (DenseTensor<float>)r.First(x => x.Name == n).AsTensor<float>();
        var ck = Get("cross_k");
        return new Encoded(r, ck, Get("cross_v"), Get("cross_bias"), Get("timestamp_logits"), Get("boundary_logits"), len, ck.Dimensions[3]);
    }

    /// <summary>Greedy decoding of every chunk with the self-attention cache, the chunks still running in one batch.</summary>
    private List<(int Id, double Prob)>[] Decode(IReadOnlyList<Encoded> enc)
    {
        var tokens = enc.Select(_ => new List<(int Id, double Prob)>()).ToArray();
        var boost = Boost; var inName = new int[enc.Count];   // each chunk's place in a name (NameBoost)
        // a chunk without audio frames stays out: in a batch its attention would see only the padding and it would
        // copy another chunk's words (alone it says nothing)
        var live = Enumerable.Range(0, enc.Count).Where(i => enc[i].Len > 0 && enc[i].Frames > 0).ToList();   // chunk of each batch row
        if (live.Count == 0) return tokens;
        int heads = enc[live[0]].CrossK.Dimensions[2], hd = enc[live[0]].CrossK.Dimensions[4];
        var frames = live.Max(i => enc[i].Frames);
        DenseTensor<float> ck = null!, cv = null!, bias = null!;
        void Cross()   // the live chunks' cross-attention keys/values, padded to the longest
        {
            int b = live.Count, block = frames * hd;
            ck = new DenseTensor<float>(new[] { _layers, b, heads, frames, hd });
            cv = new DenseTensor<float>(new[] { _layers, b, heads, frames, hd });
            bias = new DenseTensor<float>(new[] { b, 1, 1, frames });
            var kb = ck.Buffer.Span; var vb = cv.Buffer.Span; var bb = bias.Buffer.Span;
            for (var r = 0; r < b; r++)
            {
                var e = enc[live[r]]; var src = e.Frames * hd;
                var sk = e.CrossK.Buffer.Span; var sv = e.CrossV.Buffer.Span;
                for (var l = 0; l < _layers; l++)
                    for (var h = 0; h < heads; h++)
                    {
                        var from = (l * heads + h) * src; var to = ((l * b + r) * heads + h) * block;
                        sk.Slice(from, src).CopyTo(kb.Slice(to, src));
                        sv.Slice(from, src).CopyTo(vb.Slice(to, src));
                    }
                var eb = e.Bias.Buffer.Span;
                for (var i = 0; i < frames; i++) bb[r * frames + i] = i < e.Frames ? eb[i] : -1e9f;   // padding: no attention
            }
        }
        Cross();
        // the cache: each step's present_k/present_v go into the next step as they are, in the runtime's buffers (copying
        // them each step made ~20 MB of garbage per step with 8 chunks); the step's results live until the next has run
        Tensor<float> pastK = new DenseTensor<float>(new[] { _layers, live.Count, _kvHeads, 0, _headDim });
        Tensor<float> pastV = new DenseTensor<float>(new[] { _layers, live.Count, _kvHeads, 0, _headDim });
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? held = null;
        try
        {
            var ids = new DenseTensor<long>(new[] { live.Count, _prompt.Length });
            for (var r = 0; r < live.Count; r++) for (var i = 0; i < _prompt.Length; i++) ids[r, i] = _prompt[i];
            for (var step = 0; step < MaxTokens && live.Count > 0; step++)
            {
                var res = _dec.Run(new[]
                {
                    NamedOnnxValue.CreateFromTensor("ids", ids), NamedOnnxValue.CreateFromTensor("past_k", pastK),
                    NamedOnnxValue.CreateFromTensor("past_v", pastV), NamedOnnxValue.CreateFromTensor("cross_k", ck),
                    NamedOnnxValue.CreateFromTensor("cross_v", cv), NamedOnnxValue.CreateFromTensor("cross_bias", bias),
                });
                held?.Dispose(); held = res;   // the previous step's cache was this step's input, not needed any more
                var logits = (DenseTensor<float>)res.First(x => x.Name == "logits").AsTensor<float>();
                var vocab = logits.Dimensions[1];
                var all = logits.Buffer.Span;
                var keep = new List<int>(); var next = new List<long>();
                var row = new float[vocab];
                for (var r = 0; r < live.Count; r++)
                {
                    all.Slice(r * vocab, vocab).CopyTo(row);
                    var best = 0;
                    for (var i = 1; i < vocab; i++) if (row[i] > row[best]) best = i;
                    // only between word pieces: a bonus over the end of the text (or another special token) would
                    // write a name on where the model is done (run 358)
                    if (boost is not null && best != _eos && !_special[best])
                    {
                        var c = live[r]; var last = tokens[c].Count > 0 ? tokens[c][^1].Id : -1;
                        best = boost.Pick(row, inName[c], best, last); inName[c] = boost.Next(inName[c], best);
                    }
                    if (best == _eos) continue;
                    tokens[live[r]].Add((best, ParakeetTdt.Softmax(row, 0, vocab, best)));
                    keep.Add(r); next.Add(best);
                }
                var pk = (DenseTensor<float>)res.First(x => x.Name == "present_k").AsTensor<float>();
                var pv = (DenseTensor<float>)res.First(x => x.Name == "present_v").AsTensor<float>();
                if (keep.Count == live.Count) { pastK = pk; pastV = pv; }
                else
                {
                    // a chunk ended: its rows leave the cache and the cross-attention inputs
                    live = keep.Select(r => live[r]).ToList();
                    if (live.Count == 0) break;
                    pastK = Rows(pk, keep); pastV = Rows(pv, keep);
                    Cross();
                }
                ids = new DenseTensor<long>(next.ToArray(), new[] { next.Count, 1 });
            }
        }
        finally { held?.Dispose(); }
        return tokens;
    }

    /// <summary>The cache [layers, batch, heads, length, dim] with only the batch rows <paramref name="keep"/>.</summary>
    private static DenseTensor<float> Rows(DenseTensor<float> t, List<int> keep)
    {
        int layers = t.Dimensions[0], b = t.Dimensions[1], block = t.Dimensions[2] * t.Dimensions[3] * t.Dimensions[4];
        var res = new DenseTensor<float>(new[] { layers, keep.Count, t.Dimensions[2], t.Dimensions[3], t.Dimensions[4] });
        var src = t.Buffer.Span; var dst = res.Buffer.Span;
        for (var l = 0; l < layers; l++)
            for (var k = 0; k < keep.Count; k++)
                src.Slice((l * b + keep[k]) * block, block).CopyTo(dst.Slice((l * keep.Count + k) * block, block));
        return res;
    }

    /// <summary>Tokens → text (▁ is a space, &lt;0xNN&gt; pieces are UTF-8 bytes, special tokens dropped), its words, and
    /// the lowest token probability in each word.</summary>
    public (string Text, List<string> Words, List<double> Probs) Detokenize(IReadOnlyList<(int Id, double Prob)> tokens)
    {
        var bytes = new List<byte>();
        var probs = new List<double>();
        var startNew = true; double cur = 1; var have = false;
        foreach (var (id, p) in tokens)
        {
            if (id < 0 || id >= _pieces.Length || _special[id]) continue;
            var piece = _pieces[id];
            if (piece.StartsWith('▁')) { startNew = true; piece = piece[1..]; }
            if (piece.Length == 0) continue;
            if (startNew && have) { probs.Add(cur); have = false; }
            if (!have) { cur = p; have = true; } else cur = Math.Min(cur, p);
            if (startNew && bytes.Count > 0) bytes.Add((byte)' ');
            startNew = false;
            if (piece.Length == 6 && piece.StartsWith("<0x", StringComparison.Ordinal) && piece.EndsWith('>')
                && byte.TryParse(piece.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) bytes.Add(b);
            else bytes.AddRange(Encoding.UTF8.GetBytes(piece));
        }
        if (have) probs.Add(cur);
        var text = Encoding.UTF8.GetString(bytes.ToArray()).Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (probs.Count != words.Count) probs = Enumerable.Repeat(probs.Count > 0 ? probs.Min() : 1.0, words.Count).ToList();
        return (text, words, probs);
    }

    /// <summary>Times the words on the two heads' logits (port of the processor's _align_row and _time_words). Words with
    /// no labels (punctuation only) are left out; if the words can't be aligned at all (too many for the frames), they
    /// share the chunk's speech evenly, so no recognised word is lost.</summary>
    private List<Word> Time(List<string> words, List<double> probs, Tensor<float> ts, Tensor<float> wb, int len)
    {
        var res = new List<Word>();
        var labelsPerWord = words.Select(_align.Labels).ToList();
        var labels = labelsPerWord.SelectMany(x => x).ToList();
        if (labels.Count == 0) return res;
        List<Word> Even()
        {
            var n = words.Count; var span = len * Hop / Math.Max(1, n);
            return words.Select((w, i) => new Word(i * span, (i + 1) * span, w, Math.Max(1, labelsPerWord[i].Count), probs[i])).ToList();
        }
        int frames = Math.Min(ts.Dimensions[1], (len + Sub - 1) / Sub), classes = ts.Dimensions[2];
        var repeats = 0;
        for (var i = 1; i < labels.Count; i++) if (labels[i] == labels[i - 1]) repeats++;
        var split = frames >= labels.Count + repeats ? 1 : frames * 2 >= labels.Count + repeats ? 2 : 0;
        if (split == 0) return Even();
        // log-softmax per frame, each frame repeated `split` times
        var lp = new double[frames * split][];
        for (var i = 0; i < frames; i++)
        {
            var row = new double[classes]; double max = double.NegativeInfinity;
            for (var c = 0; c < classes; c++) { row[c] = ts[0, i, c]; if (row[c] > max) max = row[c]; }
            double sum = 0; for (var c = 0; c < classes; c++) sum += Math.Exp(row[c] - max);
            var lse = max + Math.Log(sum);
            for (var c = 0; c < classes; c++) row[c] -= lse;
            for (var s = 0; s < split; s++) lp[i * split + s] = row;
        }
        var path = Ctc.ForcedAlign(lp, labels, _align.Blank);
        if (path is null) return Even();
        var step = Sub / split;
        var spans = Ctc.Spans(path, _align.Blank).Select(s => (s.Start * step, s.End * step)).ToList();
        if (spans.Count != labels.Count) return Even();

        // each word: its first label's start, its last label's end (spectrogram frames)
        var wordSpans = new List<(int Word, int Start, int End)>();
        var k = 0;
        for (var w = 0; w < words.Count; w++)
        {
            var n = labelsPerWord[w].Count;
            if (n == 0) continue;
            wordSpans.Add((w, spans[k].Item1, Math.Min(spans[k + n - 1].Item2, len)));
            k += n;
        }
        // the boundary head: log-sigmoid scores of a word starting / ending at each frame, plus a repeated last frame
        var start = new double[len + 1]; var end = new double[len + 1];
        for (var i = 0; i < len; i++) { start[i] = LogSigmoid(wb[0, i, 0]); end[i] = LogSigmoid(wb[0, i, 1]); }
        start[len] = start[Math.Max(0, len - 1)]; end[len] = end[Math.Max(0, len - 1)];
        var placed = PlaceBoundaries(start, end, wordSpans.Select(x => ((double)x.Start, (double)x.End)).ToList(), _window, _penalty, _minDur);
        for (var i = 0; i < wordSpans.Count; i++)
        {
            var (w, s0, e0) = wordSpans[i];
            var (s, e) = placed is null ? (s0, e0) : placed[i];
            res.Add(CapLength(new Word(s * Hop, e * Hop, words[w], labelsPerWord[w].Count, probs[w])));
        }
        return res;
    }

    /// <summary>The word with its end pulled in to at most 0.5 s + 0.2 s per letter (a digit counts three: "2999" is
    /// several spoken words), within 1-3 s. The timestamp head can keep a chunk's last word through the music after it
    /// to the chunk's end, and the processor keeps that ("Yahoo!" in Futurama: 14.6 s, a 7-second subtitle for a
    /// one-second shout). Run 98: 7 of 12,795 words shortened on the nine clips, timing otherwise unchanged.</summary>
    public static Word CapLength(Word w)
    {
        var letters = w.Text.Sum(ch => char.IsDigit(ch) ? 3 : char.IsLetter(ch) ? 1 : 0);
        var max = Math.Clamp(0.5 + 0.2 * letters, 1.0, 3.0);
        return w.End - w.Start > max ? w with { End = w.Start + max } : w;
    }

    private static double LogSigmoid(double x) => x >= 0 ? -Math.Log(1 + Math.Exp(-x)) : x - Math.Log(1 + Math.Exp(x));

    /// <summary>Port of the processor's _place_word_boundaries: places start and end of every word, start₁ &lt; end₁ ≤
    /// start₂ &lt; …, each word at least <paramref name="minDuration"/> frames, each boundary within
    /// <paramref name="window"/> frames of its anchor, maximising the boundary scores minus <paramref name="penalty"/>
    /// per frame away from the anchors. Null when no placement satisfies the constraints.</summary>
    public static List<(int Start, int End)>? PlaceBoundaries(double[] startScores, double[] endScores, List<(double Start, double End)> anchors,
        int window, double penalty, int minDuration)
    {
        if (anchors.Count == 0) return new();
        const double Unreachable = -1e18;
        var n = startScores.Length;
        var bps = new List<(int Start, int[] Index)?>();
        int prevStart = 0; double[]? prevValues = null, prevBest = null; int[]? prevBestIndex = null;
        for (var b = 0; b < 2 * anchors.Count; b++)
        {
            var anchor = b % 2 == 0 ? anchors[b / 2].Start : anchors[b / 2].End;
            var low = (int)Math.Max(0, Math.Floor(anchor - window));
            var high = (int)Math.Min(n - 1, Math.Ceiling(anchor + window));
            if (low > high) return null;
            var count = high - low + 1;
            var src = b % 2 == 0 ? startScores : endScores;
            var values = new double[count];
            for (var i = 0; i < count; i++) values[i] = src[low + i] - penalty * Math.Abs(low + i - anchor);
            if (prevValues is null) bps.Add(null);
            else
            {
                var gap = b % 2 == 1 ? minDuration : 0;
                var idx = new int[count];
                for (var i = 0; i < count; i++)
                {
                    var latest = Math.Min(low + i - gap, prevStart + prevValues.Length - 1) - prevStart;
                    var reachable = latest >= 0;
                    if (latest < 0) latest = 0;
                    var best = reachable ? prevBest![latest] : Unreachable;
                    values[i] = best > Unreachable / 2 ? values[i] + best : Unreachable;
                    idx[i] = reachable ? prevBestIndex![latest] : 0;
                }
                bps.Add((prevStart, idx));
            }
            if (values.Max() < Unreachable / 2) return null;
            prevStart = low; prevValues = values;
            prevBest = new double[count]; prevBestIndex = new int[count];
            for (var i = 0; i < count; i++)
            {
                prevBest[i] = i == 0 ? values[0] : Math.Max(prevBest[i - 1], values[i]);
                var cand = values[i] >= prevBest[i] ? i : 0;
                prevBestIndex[i] = i == 0 ? cand : Math.Max(prevBestIndex[i - 1], cand);
            }
        }
        var arg = 0;
        for (var i = 1; i < prevValues!.Length; i++) if (prevValues[i] > prevValues[arg]) arg = i;
        var position = prevStart + arg;
        var path = new List<int> { position };
        var windowStart = prevStart;
        for (var b = 2 * anchors.Count - 1; b > 0; b--)
        {
            var (s, index) = bps[b]!.Value;
            position = s + index[position - windowStart];
            windowStart = s;
            path.Add(position);
        }
        path.Reverse();
        return Enumerable.Range(0, anchors.Count).Select(w => (path[2 * w], path[2 * w + 1])).ToList();
    }

    public void Dispose() { _pre.Dispose(); _enc.Dispose(); _dec.Dispose(); }
}

/// <summary>CTC forced alignment (Viterbi over blank-separated labels, as torchaudio's forced_align) and the spans of
/// each label on the frames (as merge_tokens).</summary>
public static class Ctc
{
    /// <summary>The label (or blank) of every frame on the best path, or null when the labels don't fit the frames.</summary>
    public static int[]? ForcedAlign(double[][] logProbs, IReadOnlyList<int> labels, int blank)
    {
        int t = logProbs.Length, l = labels.Count, s = 2 * l + 1;
        if (t == 0) return null;
        int Sym(int i) => i % 2 == 0 ? blank : labels[i / 2];
        var score = new double[t, s]; var back = new int[t, s];
        for (var i = 0; i < s; i++) score[0, i] = double.NegativeInfinity;
        score[0, 0] = logProbs[0][blank];
        if (s > 1) score[0, 1] = logProbs[0][Sym(1)];
        for (var f = 1; f < t; f++)
            for (var i = 0; i < s; i++)
            {
                double best = score[f - 1, i]; var from = i;
                if (i >= 1 && score[f - 1, i - 1] > best) { best = score[f - 1, i - 1]; from = i - 1; }
                if (i >= 2 && Sym(i) != blank && Sym(i) != Sym(i - 2) && score[f - 1, i - 2] > best) { best = score[f - 1, i - 2]; from = i - 2; }
                score[f, i] = double.IsNegativeInfinity(best) ? best : best + logProbs[f][Sym(i)];
                back[f, i] = from;
            }
        var last = s - 1;
        if (s > 1 && score[t - 1, s - 2] > score[t - 1, s - 1]) last = s - 2;
        if (double.IsNegativeInfinity(score[t - 1, last])) return null;
        var path = new int[t];
        for (var f = t - 1; f >= 0; f--) { path[f] = Sym(last); if (f > 0) last = back[f, last]; }
        return path;
    }

    /// <summary>Runs of the same non-blank label: (label, first frame, frame after the last).</summary>
    public static List<(int Label, int Start, int End)> Spans(int[] path, int blank)
    {
        var res = new List<(int, int, int)>();
        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == blank) { i++; continue; }
            var j = i;
            while (j + 1 < path.Length && path[j + 1] == path[i]) j++;
            res.Add((path[i], i, j + 1));
            i = j + 1;
        }
        return res;
    }
}

/// <summary>The alignment tokenizer (SentencePiece-style BPE with byte fallback, from its tokenizer.json): a word's CTC
/// labels for the timestamp head, after the same normalisation as the processor's _map_to_ctc_labels.</summary>
public sealed class Bpe
{
    private readonly Dictionary<string, int> _vocab;
    private readonly Dictionary<(string, string), int> _ranks;
    public int Blank { get; }

    private Bpe(Dictionary<string, int> vocab, Dictionary<(string, string), int> ranks)
    {
        _vocab = vocab; _ranks = ranks; Blank = vocab["▁"];
    }

    public static Bpe Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var model = doc.RootElement.GetProperty("model");
        var vocab = model.GetProperty("vocab").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
        var ranks = new Dictionary<(string, string), int>();
        var r = 0;
        foreach (var m in model.GetProperty("merges").EnumerateArray())
        {
            var (a, b) = m.ValueKind == JsonValueKind.Array
                ? (m[0].GetString()!, m[1].GetString()!)
                : (m.GetString()!.Split(' ', 2)[0], m.GetString()!.Split(' ', 2)[1]);
            ranks.TryAdd((a, b), r++);
        }
        return new Bpe(vocab, ranks);
    }

    private static readonly Regex Space = new(@"[\s\x1C-\x1F]+", RegexOptions.Compiled);
    private static readonly Regex ArabicDecimal = new(@"(?<=[\p{Nd}\p{No}])٫(?=[\p{Nd}\p{No}])", RegexOptions.Compiled);
    private static readonly Regex Drop = new(@"[\p{C}\p{P}\p{S}-[.]]|\.(?![\p{Nd}\p{No}])|(?<![\p{Nd}\p{No}])\.", RegexOptions.Compiled);

    /// <summary>The normalised form the BPE runs on: NFKC, case-folded, punctuation and symbols removed (a '.' only
    /// between digits is kept), ▁ for the word start and each space.</summary>
    public static string Normalize(string word)
    {
        var s = word.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        s = Space.Replace(s, " ");
        s = ArabicDecimal.Replace(s, ".");
        s = Drop.Replace(s, "");
        s = s.Trim().Normalize(NormalizationForm.FormKC);
        return "▁" + s.Replace(' ', '▁');
    }

    /// <summary>The word's labels, without the bare word-start token (the head's blank).</summary>
    public List<int> Labels(string word)
    {
        var norm = Normalize(word);
        var syms = new List<string>();
        for (var i = 0; i < norm.Length; i += char.IsSurrogatePair(norm, i) ? 2 : 1)
            syms.Add(char.IsSurrogatePair(norm, i) ? norm.Substring(i, 2) : norm[i].ToString());
        while (syms.Count > 1)
        {
            int best = -1, bestRank = int.MaxValue;
            for (var i = 0; i + 1 < syms.Count; i++)
                if (_ranks.TryGetValue((syms[i], syms[i + 1]), out var rk) && rk < bestRank) { bestRank = rk; best = i; }
            if (best < 0) break;
            var merged = syms[best] + syms[best + 1];
            syms[best] = merged; syms.RemoveAt(best + 1);
        }
        var res = new List<int>();
        foreach (var s in syms)
        {
            if (_vocab.TryGetValue(s, out var id)) res.Add(id);
            else foreach (var b in Encoding.UTF8.GetBytes(s))
                    res.Add(_vocab.TryGetValue($"<0x{b:X2}>", out var bid) ? bid : _vocab.GetValueOrDefault("<unk>"));
        }
        return res.Where(x => x != Blank).ToList();
    }
}
