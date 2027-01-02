using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Asubz.Plugin.Local;

/// <summary>NVIDIA Parakeet-TDT 0.6B v2 (ONNX export by istupakov, int8) with greedy TDT decoding.
/// Port of onnx-asr's NemoConformerTdt (MIT): nemo128 log-mel preprocessor → encoder → decoder/joint per frame.</summary>
public sealed class ParakeetTdt : IDisposable
{
    private const double FrameSeconds = 0.01 * 8;   // 10 ms hop × subsampling 8
    private const int MaxTokensPerStep = 10;
    private readonly InferenceSession _pre, _enc, _dec;
    private readonly string[] _vocab;
    private readonly int _blank;

    /// <summary>Subtracted from the blank token's logit in greedy decoding: a length reward against dropped words (NeMo's
    /// beam_beta does this for beam search). 0: plain greedy.</summary>
    public float BlankPenalty { get; set; }

    /// <summary>The cast's names, steered toward in decoding (<see cref="NameBoost"/>); null: plain greedy.</summary>
    public NameBoost? Boost { get; set; }

    private string[]? _pieces;
    /// <summary>The word pieces by id, with "▁" marking a word start as <see cref="NameBoost"/> reads them.</summary>
    public IReadOnlyList<string> Pieces => _pieces ??= _vocab.Select(v => v is null ? "<unused>" : v.Replace(' ', '▁')).ToArray();
    private readonly int _stateLayers, _stateSize, _out1, _out2;

    public ParakeetTdt(string modelDir, byte[] preprocessor, int threads)
    {
        NativeLoader.Ensure();
        _vocab = LoadVocab(Path.Combine(modelDir, "vocab.txt"));
        _blank = Array.IndexOf(_vocab, "<blk>");
        if (_blank < 0) throw new InvalidDataException("vocab.txt has no <blk> token");

        SessionOptions Opts(int t)
        {
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            o.IntraOpNumThreads = Math.Max(1, t); o.InterOpNumThreads = 1;
            // don't busy-wait between runs: the decoder loop runs single-threaded and transcoding needs the cores
            o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            o.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
            return o;
        }
        using (var o = Opts(threads)) _pre = new InferenceSession(preprocessor, o);
        using (var o = Opts(threads)) _enc = new InferenceSession(ModelFile(modelDir, "encoder-model"), o);
        using (var o = Opts(1)) _dec = new InferenceSession(ModelFile(modelDir, "decoder_joint-model"), o);

        var s = _dec.InputMetadata["input_states_1"].Dimensions;   // [layers, batch, size]
        _stateLayers = s[0]; _stateSize = s[2];
        var outNames = _dec.OutputMetadata.Keys.ToList();   // results come in this order
        if (outNames.IndexOf("outputs") != 0) throw new InvalidDataException("decoder_joint-model: unexpected output order");
        _out1 = outNames.IndexOf("output_states_1"); _out2 = outNames.IndexOf("output_states_2");
        if (_out1 < 0 || _out2 < 0) throw new InvalidDataException("decoder_joint-model has no output states");
    }

    private static string[] LoadVocab(string path)
    {
        var pairs = File.ReadAllLines(path).Where(l => l.Length > 0).Select(l =>
        {
            var k = l.LastIndexOf(' ');
            return (Token: l[..k].Replace('▁', ' '), Id: int.Parse(l[(k + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        }).ToList();
        var v = new string[pairs.Max(p => p.Id) + 1];
        foreach (var (t, id) in pairs) v[id] = t;
        return v;
    }

    /// <summary>The full-precision file (name.onnx, its weights in name.onnx.data) when the folder has it, else the int8
    /// one the plugin downloads. Full precision is ~4x larger and slower; measured in deep-dive run 38.</summary>
    public static string ModelFile(string dir, string name)
    {
        var full = Path.Combine(dir, name + ".onnx");
        return File.Exists(full) ? full : Path.Combine(dir, name + ".int8.onnx");
    }

    /// <param name="Prob">The model's probability for this token (softmax over the vocabulary at that step).</param>
    public readonly record struct Token(string Text, double Start, double End, double Prob = 1);

    /// <summary>Recognise one chunk of 16 kHz mono audio. Returns tokens with times relative to the chunk.</summary>
    public (string Text, List<Token> Tokens) Recognize(float[] samples)
    {
        // features
        var wave = new DenseTensor<float>(samples, new[] { 1, samples.Length });
        var waveLen = new DenseTensor<long>(new long[] { samples.Length }, new[] { 1 });
        using var pre = _pre.Run(new[] { NamedOnnxValue.CreateFromTensor("waveforms", wave), NamedOnnxValue.CreateFromTensor("waveforms_lens", waveLen) });
        var feats = pre.First(x => x.Name == "features").AsTensor<float>();
        var featsLen = pre.First(x => x.Name == "features_lens").AsTensor<long>();

        // encoder: [1, 1024, T]
        using var enc = _enc.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor("audio_signal", feats.ToDenseTensor()),
            NamedOnnxValue.CreateFromTensor("length", featsLen.ToDenseTensor()),
        });
        var encOut = enc.First(x => x.Name == "outputs").AsTensor<float>().ToDenseTensor();
        var encLen = (int)enc.First(x => x.Name == "encoded_lengths").AsTensor<long>().GetValue(0);
        int dim = encOut.Dimensions[1], frames = encOut.Dimensions[2];
        encLen = Math.Min(encLen, frames);
        var encBuf = encOut.Buffer.Span.ToArray();

        // greedy TDT decoding
        var tokens = new List<Token>();
        Tensor<float> s1 = new DenseTensor<float>(new[] { _stateLayers, 1, _stateSize });
        Tensor<float> s2 = new DenseTensor<float>(new[] { _stateLayers, 1, _stateSize });
        var prev = _blank;
        var frame = new DenseTensor<float>(new[] { 1, dim, 1 });
        var target = new DenseTensor<int>(new[] { _blank }, new[] { 1, 1 });
        var targetLen = new DenseTensor<int>(new[] { 1 }, new[] { 1 });
        var feed = new List<NamedOnnxValue>(5);
        var outs = Array.Empty<float>();
        // the state goes from one step into the next as it is (run 143: no copy per emitted token); the results that
        // hold it live until a later step replaces it
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? held = null;
        int t = 0, emitted = 0;
        var boost = Boost; var inName = 0;   // the state in the names' letter tree; kept across blank frames
        try
        {
            while (t < encLen)
            {
                var fb = frame.Buffer.Span;
                for (var d = 0; d < dim; d++) fb[d] = encBuf[d * frames + t];
                target.Buffer.Span[0] = prev;
                feed.Clear();
                feed.Add(NamedOnnxValue.CreateFromTensor("encoder_outputs", frame));
                feed.Add(NamedOnnxValue.CreateFromTensor("targets", target));
                feed.Add(NamedOnnxValue.CreateFromTensor("target_length", targetLen));
                feed.Add(NamedOnnxValue.CreateFromTensor("input_states_1", s1));
                feed.Add(NamedOnnxValue.CreateFromTensor("input_states_2", s2));
                var res = _dec.Run(feed);
                var keep = false;
                try
                {
                    var o = (DenseTensor<float>)res[0].AsTensor<float>();   // outputs (checked by name at load)
                    if (outs.Length != o.Length) outs = new float[o.Length];
                    o.Buffer.Span.CopyTo(outs);
                    if (BlankPenalty != 0) outs[_blank] -= BlankPenalty;   // a word over "nothing here" when it is close
                    var token = ArgMax(outs, 0, _vocab.Length);
                    token = Steer(boost, outs.AsSpan(0, _vocab.Length), ref inName, token, prev, _blank);
                    if (BlankPenalty != 0) outs[_blank] += BlankPenalty;   // confidences from the model's own scores
                    var step = ArgMax(outs, _vocab.Length, outs.Length) - _vocab.Length;

                    if (token != _blank)
                    {
                        s1 = res[_out1].AsTensor<float>();
                        s2 = res[_out2].AsTensor<float>();
                        held?.Dispose(); held = res; keep = true;
                        prev = token;
                        tokens.Add(new Token(_vocab[token], t * FrameSeconds, (t + step) * FrameSeconds, Softmax(outs, 0, _vocab.Length, token)));
                        emitted++;
                    }
                    if (step > 0) { t += step; emitted = 0; }
                    else if (token == _blank || emitted == MaxTokensPerStep) { t++; emitted = 0; }
                }
                finally { if (!keep) res.Dispose(); }
            }
        }
        finally { held?.Dispose(); }
        return (string.Concat(tokens.Select(x => x.Text)).TrimStart(' '), tokens);
    }

    /// <summary>Probability of <paramref name="idx"/> among the logits a[from..to).</summary>
    public static double Softmax(float[] a, int from, int to, int idx)
    {
        double max = a[from];
        for (var i = from + 1; i < to; i++) if (a[i] > max) max = a[i];
        double sum = 0;
        for (var i = from; i < to; i++) sum += Math.Exp(a[i] - max);
        return Math.Exp(a[idx] - max) / sum;
    }

    /// <summary>The piece written once the names are steered toward (<see cref="NameBoost"/>), and the state in their
    /// letter tree after it. Only between words: a bonus over the blank ("nothing here") wrote names into music and
    /// foreign speech (Dune: Part Two, 600 words more, precision 86 → 78%; run 358). A blank keeps the state: the
    /// name may go on at a later frame.</summary>
    public static int Steer(NameBoost? boost, ReadOnlySpan<float> logits, ref int node, int token, int prev, int blank)
    {
        if (boost is null || token == blank) return token;
        token = boost.Pick(logits, node, token, prev == blank ? -1 : prev);
        node = boost.Next(node, token);
        return token;
    }

    private static int ArgMax(float[] a, int from, int to)
    {
        var best = from;
        for (var i = from + 1; i < to; i++) if (a[i] > a[best]) best = i;
        return best;
    }

    /// <summary>Tokens → words: a token starting with a space begins a new word (port of parakeet.py _words).</summary>
    public static List<Word> Words(IEnumerable<Token> tokens, double offset)
    {
        var words = new List<Word>();
        string? text = null; double st = 0, en = 0, prob = 1; var pieces = 0;
        foreach (var tk in tokens)
        {
            if (text is null || tk.Text.StartsWith(' '))
            {
                if (text is not null) words.Add(new Word(st, en, text, pieces, prob));
                st = tk.Start + offset; en = tk.End + offset; text = tk.Text.Trim(); pieces = 1; prob = tk.Prob;
            }
            else { en = tk.End + offset; text += tk.Text; pieces++; prob = Math.Min(prob, tk.Prob); }
        }
        if (text is not null) words.Add(new Word(st, en, text, pieces, prob));
        return words.Where(w => w.Text.Length > 0).ToList();
    }

    public void Dispose() { _pre.Dispose(); _enc.Dispose(); _dec.Dispose(); }
}
