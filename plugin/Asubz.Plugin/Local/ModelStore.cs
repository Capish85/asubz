using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Local;

/// <summary>Downloads the speech model on first use into the plugin's data folder (pinned revision, SHA-256 checked).</summary>
public sealed class ModelStore
{
    public sealed record ModelFile(string Name, long Size, string Sha256);

    public const string ParakeetRepo = "istupakov/parakeet-tdt-0.6b-v2-onnx";
    public const string ParakeetRevision = "41d4fb3bd557d47b9d48e0af8160f2fe7d3c05b9";

    public static readonly ModelFile[] ParakeetFiles =
    {
        new("config.json", 221, "eaab520009b972fb278a2ecdadb80661031aac7d14cda8b23b6a89eefe1ddd1c"),
        new("vocab.txt", 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
        new("decoder_joint-model.int8.onnx", 16218774, "17de74bc12c87e81556d22d811a836cdab8ff271ea4aedb66c8122422e692804"),
        new("encoder-model.int8.onnx", 636386400, "cae99be49f7c3534ca5325aa268a824cea7892041683d52e2827d6797b1da93f"),
    };

    private readonly string _root;
    private readonly HttpClient _http;
    private readonly ILogger _log;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public ModelStore(string root, HttpClient http, ILogger log) { _root = root; _http = http; _log = log; }

    public string ParakeetDir => Path.Combine(_root, "parakeet-tdt-0.6b-v2-int8");

    public static long TotalBytes => ParakeetFiles.Sum(f => f.Size);

    /// <summary>True when every file is present with the expected size (hashes are checked when downloading).</summary>
    public bool IsReady() => ParakeetFiles.All(f => new FileInfo(Path.Combine(ParakeetDir, f.Name)) is { Exists: true } fi && fi.Length == f.Size);

    public async Task<string> EnsureParakeetAsync(IProgress<double>? progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ParakeetDir);
            long done = 0;
            foreach (var f in ParakeetFiles)
            {
                var dest = Path.Combine(ParakeetDir, f.Name);
                if (new FileInfo(dest) is { Exists: true } fi && fi.Length == f.Size) { done += f.Size; continue; }
                var url = $"https://huggingface.co/{ParakeetRepo}/resolve/{ParakeetRevision}/{f.Name}";
                _log.LogInformation("Asubz: downloading speech model file {Name} ({MB} MB)", f.Name, f.Size / 1048576);
                var tmp = dest + ".part";
                using (var r = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    r.EnsureSuccessStatusCode();
                    await using var src = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var dst = File.Create(tmp);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[1 << 20];
                    long got = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        sha.AppendData(buf, 0, n);
                        got += n;
                        progress?.Report((done + got) / (double)TotalBytes);
                    }
                    var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    if (got != f.Size || hash != f.Sha256)
                    {
                        dst.Close(); File.Delete(tmp);
                        throw new InvalidDataException($"download of {f.Name} is corrupt (size {got}, sha256 {hash})");
                    }
                }
                File.Move(tmp, dest, overwrite: true);
                done += f.Size;
            }
            return ParakeetDir;
        }
        finally { Gate.Release(); }
    }
}
