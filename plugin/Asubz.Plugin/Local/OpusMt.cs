using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Asubz.Plugin.Local;

/// <summary>Helsinki-NLP Opus-MT (Marian) translation, ONNX export by Xenova (int8 encoder + merged decoder with
/// KV cache), greedy decoding. Same algorithm as engine/bench/opus_onnx.py (beam search gained only +0.2 chrF).</summary>
public sealed class OpusMt : IDisposable
{
    private readonly InferenceSession _enc, _dec;
    private readonly SentencePieceTokenizer _src;
    private readonly Dictionary<string, int> _vocab;
    private readonly string?[] _inv;
    private readonly int _eos, _pad, _start, _unk, _layers, _heads, _headDim;

    /// <param name="target">A multi-language model's target token without the brackets ("swe" for >>swe<<), or null.</param>
    private readonly int? _prefix;

    public OpusMt(string modelDir, int threads, string? target = null)
    {
        NativeLoader.Ensure();
        using (var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, "config.json"))))
        {
            var r = cfg.RootElement;
            _eos = r.GetProperty("eos_token_id").GetInt32();
            _pad = r.GetProperty("pad_token_id").GetInt32();
            _start = r.GetProperty("decoder_start_token_id").GetInt32();
            _layers = r.GetProperty("decoder_layers").GetInt32();
            _heads = r.GetProperty("decoder_attention_heads").GetInt32();
            _headDim = r.GetProperty("d_model").GetInt32() / _heads;
        }
        _vocab = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path.Combine(modelDir, "vocab.json")))
                 ?? throw new InvalidDataException("vocab.json is empty");
        _inv = new string?[_vocab.Values.Max() + 1];
        foreach (var (p, i) in _vocab) _inv[i] = p;
        _unk = _vocab.TryGetValue("<unk>", out var u) ? u : 1;
        if (target is not null)
            _prefix = _vocab.TryGetValue($">>{target}<<", out var t) ? t : throw new InvalidDataException($"the model has no >>{target}<< token");
        using (var s = File.OpenRead(Path.Combine(modelDir, "source.spm")))
            _src = SentencePieceTokenizer.Create(s, addBeginningOfSentence: false, addEndOfSentence: false);

        SessionOptions Opts()
        {
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            o.IntraOpNumThreads = Math.Max(1, threads); o.InterOpNumThreads = 1;
            o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            o.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
            return o;
        }
        using (var o = Opts()) _enc = new InferenceSession(Find(modelDir, "encoder_model_int8.onnx"), o);
        using (var o = Opts()) _dec = new InferenceSession(Find(modelDir, "decoder_model_merged_int8.onnx"), o);
    }

    /// <summary>The plugin stores the files flat; a Hugging Face snapshot keeps the models under onnx/.</summary>
    private static string Find(string dir, string name) =>
        File.Exists(Path.Combine(dir, name)) ? Path.Combine(dir, name) : Path.Combine(dir, "onnx", name);

    /// <summary>SentencePiece pieces of the source text (exposed for the tokenizer parity test).</summary>
    public IReadOnlyList<string> Pieces(string text) => _src.EncodeToTokens(text, out _, addBeginningOfSentence: false, addEndOfSentence: false).Select(t => t.Value).ToList();

    public string Translate(string text, CancellationToken ct = default) => Translate(new[] { text }, ct)[0];

    /// <summary>Translates several texts in one pass (padded batch, greedy). Rows finish independently.</summary>
    public string[] Translate(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        var result = new string[texts.Count];
        var rows = new List<(int Index, long[] Ids)>();
        for (var k = 0; k < texts.Count; k++)
        {
            if (string.IsNullOrWhiteSpace(texts[k])) { result[k] = ""; continue; }
            rows.Add((k, (_prefix is { } pre ? new[] { pre } : Array.Empty<int>()).Concat(Pieces(texts[k]).Select(p => _vocab.TryGetValue(p, out var id) ? id : _unk).Take(510)).Append(_eos).Select(i => (long)i).ToArray()));
        }
        if (rows.Count == 0) return result;

        int b = rows.Count, n = rows.Max(r => r.Ids.Length);
        var ids = new DenseTensor<long>(new[] { b, n });
        var mask = new DenseTensor<long>(new[] { b, n });
        for (var r = 0; r < b; r++)
            for (var t = 0; t < n; t++)
            {
                var real = t < rows[r].Ids.Length;
                ids[r, t] = real ? rows[r].Ids[t] : _pad;
                mask[r, t] = real ? 1 : 0;
            }
        using var enc = _enc.Run(new[] { NamedOnnxValue.CreateFromTensor("input_ids", ids), NamedOnnxValue.CreateFromTensor("attention_mask", mask) });
        var hidden = enc.First(x => x.Name == "last_hidden_state").AsTensor<float>().ToDenseTensor();

        var empty = new DenseTensor<float>(new[] { b, _heads, 0, _headDim });
        var names = new List<(string In, string Out, bool Encoder)>();
        for (var l = 0; l < _layers; l++)
            foreach (var kind in new[] { "decoder", "encoder" })
                foreach (var kv in new[] { "key", "value" })
                    names.Add(($"past_key_values.{l}.{kind}.{kv}", $"present.{l}.{kind}.{kv}", kind == "encoder"));

        var outIds = rows.Select(_ => new List<int>()).ToArray();
        var limit = rows.Select(r => Math.Min(512, (int)(r.Ids.Length * 2.5) + 10)).ToArray();
        var done = new bool[b];
        var tok = Enumerable.Repeat((long)_start, b).ToArray();
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? first = null, prev = null;
        try
        {
            for (var step = 0; step < limit.Max() && done.Contains(false); step++)
            {
                ct.ThrowIfCancellationRequested();
                var feed = new List<NamedOnnxValue>(names.Count + 4)
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(tok.ToArray(), new[] { b, 1 })),
                    NamedOnnxValue.CreateFromTensor("encoder_hidden_states", hidden),
                    NamedOnnxValue.CreateFromTensor("encoder_attention_mask", mask),
                    NamedOnnxValue.CreateFromTensor("use_cache_branch", new DenseTensor<bool>(new[] { prev is not null }, new[] { 1 })),
                };
                Dictionary<string, DisposableNamedOnnxValue>? f = first?.ToDictionary(x => x.Name), pv = prev?.ToDictionary(x => x.Name);
                foreach (var (inName, outName, isEnc) in names)   // encoder cross-attention cache only comes out of the first step
                    feed.Add(NamedOnnxValue.CreateFromTensor(inName, pv is null ? empty : (isEnc ? f! : pv)[outName].AsTensor<float>()));

                var res = _dec.Run(feed);
                if (first is null) first = res; else if (!ReferenceEquals(prev, first)) prev?.Dispose();
                prev = res;

                var logits = (DenseTensor<float>)res.First(x => x.Name == "logits").AsTensor<float>();
                var v = logits.Dimensions[2];
                var all = logits.Buffer.Span;
                for (var r = 0; r < b; r++)
                {
                    if (done[r]) { tok[r] = _pad; continue; }
                    var span = all.Slice(r * v, v);
                    int best = -1;
                    for (var i = 0; i < v; i++)
                        if (i != _pad && (best < 0 || span[i] > span[best])) best = i;
                    if (best == _eos || step + 1 >= limit[r]) done[r] = true;
                    if (best != _eos) outIds[r].Add(best);
                    tok[r] = best;
                }
            }
        }
        finally
        {
            if (prev is not null && !ReferenceEquals(prev, first)) prev.Dispose();
            first?.Dispose();
        }
        for (var r = 0; r < b; r++) result[rows[r].Index] = Detokenize(outIds[r]);
        return result;
    }

    private string Detokenize(IEnumerable<int> ids) =>
        string.Concat(ids.Where(i => i != _eos && i != _pad && i < _inv.Length && _inv[i] is not null && !_inv[i]!.StartsWith('<'))
            .Select(i => _inv[i])).Replace('▁', ' ').Trim();

    public void Dispose() { _enc.Dispose(); _dec.Dispose(); }
}
