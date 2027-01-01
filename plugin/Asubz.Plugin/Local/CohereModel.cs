using System.Security.Cryptography;
using System.Text.Json;

namespace Asubz.Plugin.Local;

/// <summary>Cohere Transcribe 2 Nano as the plugin runs it. The official files (model.safetensors in bf16 and the two
/// tokenizers, pinned revision, Apache 2.0) are downloaded by <see cref="ModelStore"/>; the ONNX graphs, exported by
/// engine/export/cohere_export.py and stripped of weights by cohere_graphs.py, are embedded in the plugin with a recipe
/// that says where each weight comes from in the official file. <see cref="Prepare"/> rebuilds the full-precision weight
/// files from it (the exact values the model was trained to run with) and checks their SHA-256, so no converted
/// model has to be hosted anywhere.</summary>
public static class CohereModel
{
    public const string Repo = "CohereLabs/cohere-transcribe-2.0-nano";
    public const string Revision = "d99838e261282b5198596c33d7a106ca66230ff0";

    public static readonly ModelStore.ModelSet Files = new("cohere-transcribe-2.0-nano", "speech model (Cohere Transcribe 2 Nano)",
        $"https://huggingface.co/{Repo}/resolve/{Revision}/", new ModelStore.ModelFile[]
        {
            new("tokenizer.json", 1816684, "e1d0e811976d86979b8d4320d26b52c626b45588b1d9bb39846613bdb054fee5"),
            new("alignment_tokenizer.json", 1639617, "f8cc0473d6eddf38289a2084c3a12bbf211911ff95819fe5f3ee43c113bb1587", "alignment_tokenizer/tokenizer.json"),
            new("model.safetensors", 912147414, "4b59b6cec716eb988ac7e2e519293d42c5ddd6c615f58914849508f6d2bedc14"),
        });

    /// <summary>Bytes the rebuilt weight files take on disk besides the download.</summary>
    public static long BuiltBytes => Recipe().Parts.Sum(p => p.Size);

    private sealed record Part(string Name, string File, long Size, string Sha256, List<(string Tensor, string Transform, long Offset, int[] Shape)> Weights);

    private static (JsonElement Config, List<Part> Parts) Recipe()
    {
        var root = JsonDocument.Parse(Assets.Read("cohere_nano.json")).RootElement;
        var parts = new List<Part>();
        foreach (var name in new[] { "encoder", "decoder" })
        {
            var r = root.GetProperty(name);
            parts.Add(new Part(name, r.GetProperty("file").GetString()!, r.GetProperty("size").GetInt64(), r.GetProperty("sha256").GetString()!,
                r.GetProperty("weights").EnumerateArray().Select(w => (w.GetProperty("tensor").GetString()!, w.GetProperty("transform").GetString()!,
                    w.GetProperty("offset").GetInt64(), w.GetProperty("shape").EnumerateArray().Select(x => x.GetInt32()).ToArray())).ToList()));
        }
        return (root, parts);
    }

    /// <summary>Bytes of weight files still to be rebuilt in <paramref name="dir"/>.</summary>
    public static long MissingBuiltBytes(string dir) =>
        Recipe().Parts.Where(p => !(new FileInfo(Path.Combine(dir, p.File)) is { Exists: true } fi && fi.Length == p.Size)).Sum(p => p.Size);

    /// <summary>True when every weight file has been rebuilt (by size; the hash is checked when building).</summary>
    public static bool IsBuilt(string dir) => Recipe().Parts.All(p => new FileInfo(Path.Combine(dir, p.File)) is { Exists: true } fi && fi.Length == p.Size);

    /// <summary>Checks the rebuilt weight files against their recipe's SHA-256 and deletes the ones that don't match (they
    /// are rebuilt from the download on the next run; a damaged one of the right size would otherwise fail every load
    /// while the downloaded files check out as intact). Returns their names.</summary>
    public static List<string> RemoveDamagedBuilt(string dir)
    {
        var bad = new List<string>();
        foreach (var p in Recipe().Parts)
        {
            var path = Path.Combine(dir, p.File);
            try
            {
                if (!File.Exists(path)) continue;
                string hash;
                using (var s = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
                if (hash == p.Sha256) continue;
                File.Delete(path); bad.Add(p.File);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return bad;
    }

    /// <summary>Makes <paramref name="dir"/> (holding the downloaded <see cref="Files"/>) ready for <see cref="CohereAsr"/>:
    /// writes the graphs and asubz_cohere.json, and rebuilds each weight file that is missing or of the wrong size.</summary>
    public static void Prepare(string dir, Action<string>? log = null, CancellationToken ct = default)
    {
        var (cfg, parts) = Recipe();
        foreach (var p in parts)
        {
            var dest = Path.Combine(dir, p.File);
            if (new FileInfo(dest) is { Exists: true } fi && fi.Length == p.Size) continue;
            log?.Invoke($"building {p.File} ({p.Size / 1048576} MB) from model.safetensors");
            Build(Path.Combine(dir, "model.safetensors"), p, dest, ct);
        }
        WriteIfChanged(Path.Combine(dir, "encoder.onnx"), Assets.Read("cohere_encoder.onnx"));
        WriteIfChanged(Path.Combine(dir, "decoder.onnx"), Assets.Read("cohere_decoder.onnx"));
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var prop in cfg.EnumerateObject())
                if (prop.Name is not ("encoder" or "decoder")) prop.WriteTo(w);
            w.WriteEndObject();
        }
        WriteIfChanged(Path.Combine(dir, "asubz_cohere.json"), ms.ToArray());
    }

    private static void WriteIfChanged(string path, byte[] data)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
        using (var fs = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);   // on the disk before the rename (run 207)
        }
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static void Build(string safetensors, Part p, string dest, CancellationToken ct)
    {
        using var src = File.OpenRead(safetensors);
        var lenBuf = new byte[8];
        src.ReadExactly(lenBuf);
        var headerLen = BitConverter.ToInt64(lenBuf);
        if (headerLen <= 0 || headerLen > 100_000_000) throw new InvalidDataException("model.safetensors has a damaged header");
        var header = new byte[headerLen];
        src.ReadExactly(header);
        var tensors = new Dictionary<string, (string Dtype, long From, long To)>();
        // a header that doesn't parse is a damaged download like any other: it is removed and fetched again, where a
        // JSON error failed each video in turn (run 333)
        try
        {
            foreach (var t in JsonDocument.Parse(header).RootElement.EnumerateObject())
            {
                if (t.Name == "__metadata__") continue;
                var off = t.Value.GetProperty("data_offsets");
                tensors[t.Name] = (t.Value.GetProperty("dtype").GetString()!, off[0].GetInt64(), off[1].GetInt64());
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            throw new InvalidDataException($"model.safetensors has a damaged header ({e.Message})", e);
        }
        var dataStart = 8 + headerLen;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var tmp = dest + ".tmp";
        try { Write(); }
        catch
        {
            // disk full, cancelled, damaged download: a 1.5 GB leftover would starve the next run's disk check
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        File.Move(tmp, dest, overwrite: true);

        void Write()
        {
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                foreach (var (tensor, transform, offset, shape) in p.Weights)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!tensors.TryGetValue(tensor, out var t) || t.Dtype != "BF16")
                        throw new InvalidDataException($"model.safetensors has no bf16 tensor {tensor}");
                    if (dst.Position != offset) throw new InvalidDataException($"recipe offsets out of order at {tensor}");
                    var raw = new byte[t.To - t.From];
                    src.Position = dataStart + t.From;
                    src.ReadExactly(raw);
                    var count = raw.Length / 2;
                    if (count != shape.Aggregate(1L, (a, b) => a * b)) throw new InvalidDataException($"{tensor} has {count} values, the graph wants {string.Join('x', shape)}");
                    var f = new float[count];
                    for (var i = 0; i < count; i++) f[i] = BitConverter.Int32BitsToSingle(BitConverter.ToUInt16(raw, 2 * i) << 16);
                    if (transform == "transpose")
                    {
                        int rows = shape[0], cols = shape[1];          // the graph's shape; the official tensor is cols x rows
                        var g = new float[count];
                        for (var r = 0; r < rows; r++) for (var c = 0; c < cols; c++) g[r * cols + c] = f[c * rows + r];
                        f = g;
                    }
                    else if (transform is not ("none" or "squeeze")) throw new InvalidDataException($"unknown transform {transform}");
                    var bytes = new byte[count * 4];
                    Buffer.BlockCopy(f, 0, bytes, 0, bytes.Length);
                    sha.AppendData(bytes);
                    dst.Write(bytes);
                }
                // on the disk before the rename: a file of the right size counts as built, and after a power cut one
                // with unwritten content would fail every load until it is rebuilt (run 207)
                dst.Flush(flushToDisk: true);
            }
            var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (hash != p.Sha256 || new FileInfo(tmp).Length != p.Size)
                throw new InvalidDataException($"rebuilt {p.File} does not match its recipe (SHA-256 {hash}); model.safetensors may be damaged");
        }
    }
}
