using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Local;

/// <summary>Downloads the models on first use into the plugin's data folder (pinned revisions, SHA-256 checked).</summary>
public sealed class ModelStore
{
    /// <param name="Name">Local file name.</param>
    /// <param name="Remote">Path in the repository, when it differs from <paramref name="Name"/>.</param>
    public sealed record ModelFile(string Name, long Size, string Sha256, string? Remote = null);

    /// <param name="Key">Folder name under the models folder.</param>
    public sealed record ModelSet(string Key, string What, string BaseUrl, ModelFile[] Files)
    {
        public long TotalBytes => Files.Sum(f => f.Size);
    }

    public const string ParakeetRepo = "istupakov/parakeet-tdt-0.6b-v2-onnx";
    public const string ParakeetRevision = "41d4fb3bd557d47b9d48e0af8160f2fe7d3c05b9";

    public static readonly ModelFile[] ParakeetFiles =
    {
        new("config.json", 221, "eaab520009b972fb278a2ecdadb80661031aac7d14cda8b23b6a89eefe1ddd1c"),
        new("vocab.txt", 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
        new("decoder_joint-model.int8.onnx", 16218774, "17de74bc12c87e81556d22d811a836cdab8ff271ea4aedb66c8122422e692804"),
        new("encoder-model.int8.onnx", 636386400, "cae99be49f7c3534ca5325aa268a824cea7892041683d52e2827d6797b1da93f"),
    };

    public static readonly ModelSet Parakeet = new("parakeet-tdt-0.6b-v2-int8", "speech model",
        $"https://huggingface.co/{ParakeetRepo}/resolve/{ParakeetRevision}/", ParakeetFiles);

    // Helsinki-NLP Opus-MT (Apache-2.0), ONNX export by Xenova (int8 encoder + merged decoder)
    public static readonly ModelSet OpusEnSv = new("opus-mt-en-sv-int8", "English→Swedish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-sv/resolve/33d522d806c041cdebecd549c558d22a2b9b4ea4/", new ModelFile[]
        {
            new("config.json", 1376, "5e2d3cf07dc92aa6c6dd82b9d552a4c1d7ef43f60c5054804ac2e4ee232e552d"),
            new("vocab.json", 1404356, "460d831ec477916c208f144b0d2368385d78626b946dca077a3e86ae33f0f644"),
            new("source.spm", 790085, "70d69a2c08a7a2c18e4529c8ff62886aad2f8fd0e94fedeafe4bafc47a5f0d69"),
            new("encoder_model_int8.onnx", 48340249, "9cb3ab1d4cc47259e7950c1478b36edd17ffe869202fded42d284cadebe191a3", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 55592446, "4c7a2d6d78ede57d86040898e41d00ae3b163cd3e18ceaa680f47a847c4c1084", "onnx/decoder_model_merged_int8.onnx"),
        });

    public static readonly ModelSet OpusEnEs = new("opus-mt-en-es-int8", "English→Spanish translation model",
        "https://huggingface.co/Xenova/opus-mt-en-es/resolve/4b002a4c7edd54a7ced58877258b87f7efd3f892/", new ModelFile[]
        {
            new("config.json", 1468, "499eae1f97eeba63172fc884f92fd727ae803b7ceb79c0f653aa4b011152af2f"),
            new("vocab.json", 1720044, "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163"),
            new("source.spm", 801636, "4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791"),
            new("encoder_model_int8.onnx", 52726553, "6527d0b9983fca39166e97475b6328c8d49c34749b0ac7ab4e5457711f140ee1", "onnx/encoder_model_int8.onnx"),
            new("decoder_model_merged_int8.onnx", 60013018, "f5025bc7b2f391da048b13deb8ec5217e3dba3039181362d139562335fb4aaef", "onnx/decoder_model_merged_int8.onnx"),
        });

    // PaddleOCR (Apache-2.0): PP-OCRv3 mobile text detector and PP-OCRv5 English recogniser, ONNX export by monkt
    public static readonly ModelSet ScreenText = new("ppocr-en", "on-screen text reader",
        "https://huggingface.co/monkt/paddleocr-onnx/resolve/7b02d0a30a07ba2b92ad1ff5a8941ae2c633de65/", new ModelFile[]
        {
            new("det.onnx", 2429873, "ee40e80071ba3a320d4efda75f3e22047a7d049e9bf7bcaaf9daea23fc21b935", "detection/v3/det.onnx"),
            new("rec.onnx", 7830888, "4e16deb22c4da6468bdca539b2cd3c8687825538b67109177c47d359ab994cd7", "languages/english/rec.onnx"),
            new("dict.txt", 1416, "e025a66d31f327ba0c232e03f407ae8d105e1e709e7ccb3f408aa778c24e70d6", "languages/english/dict.txt"),
        });

    /// <summary>The English→<paramref name="lang"/> translation model.</summary>
    public static ModelSet Translation(string lang) => lang switch
    {
        "sv" => OpusEnSv,
        "es" => OpusEnEs,
        _ => throw new ArgumentException($"no built-in translation model for '{lang}'", nameof(lang)),
    };

    private readonly string _root;
    private readonly ModelSet _parakeet;
    private readonly HttpClient _http;
    private readonly ILogger _log;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>A download that receives nothing for this long is abandoned and resumed.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxAttempts { get; init; } = 4;

    /// <summary>Free bytes on the volume holding a folder, or null when that cannot be told (replaceable for tests).</summary>
    public Func<string, long?> FreeBytes { get; init; } = DefaultFreeBytes;

    /// <summary>Kept free beyond the download itself, so Jellyfin's own database and logs are not starved.</summary>
    public const long DiskMargin = 200L * 1024 * 1024;

    private static long? DefaultFreeBytes(string dir)
    {
        try { return new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    public ModelStore(string root, HttpClient http, ILogger log, ModelFile[]? files = null, string? baseUrl = null)
    {
        _root = root; _http = http; _log = log;
        _parakeet = files is null && baseUrl is null ? Parakeet
            : Parakeet with { BaseUrl = baseUrl ?? Parakeet.BaseUrl, Files = files ?? Parakeet.Files };
    }

    /// <summary>Checks each present file of <paramref name="set"/> in <paramref name="dir"/> against its SHA-256 and deletes the
    /// ones that don't match. Returns their names.</summary>
    public static List<string> RemoveDamaged(string dir, ModelSet set)
    {
        var bad = new List<string>();
        foreach (var f in set.Files)
        {
            var path = Path.Combine(dir, f.Name);
            try
            {
                if (!File.Exists(path)) continue;
                string hash;
                using (var s = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
                if (hash == f.Sha256) continue;
                File.Delete(path); bad.Add(f.Name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return bad;
    }

    public string DirOf(ModelSet set) => Path.Combine(_root, set.Key);

    public string ParakeetDir => DirOf(_parakeet);

    public static long TotalBytes => Parakeet.TotalBytes;

    /// <summary>True when the speech model is complete (hashes are checked when downloading).</summary>
    public bool IsReady() => IsReady(_parakeet);

    /// <summary>True when every file of the set is present with the expected size.</summary>
    public bool IsReady(ModelSet set) =>
        set.Files.All(f => new FileInfo(Path.Combine(DirOf(set), f.Name)) is { Exists: true } fi && fi.Length == f.Size);

    public Task<string> EnsureParakeetAsync(IProgress<double>? progress, CancellationToken ct) => EnsureAsync(_parakeet, progress, ct);

    /// <summary>Bytes of <paramref name="set"/> not yet downloaded (a partial download counts as missing).</summary>
    public long MissingBytes(ModelSet set) =>
        set.Files.Where(f => !(new FileInfo(Path.Combine(DirOf(set), f.Name)) is { Exists: true } fi && fi.Length == f.Size)).Sum(f => f.Size);

    /// <summary>Downloads whatever is missing of <paramref name="set"/> and returns its folder.</summary>
    public async Task<string> EnsureAsync(ModelSet set, IProgress<double>? progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = DirOf(set);
            Directory.CreateDirectory(dir);
            long total = set.TotalBytes, done = 0;

            // say "disk full" up front instead of failing after hundreds of MB, with retries that cannot help
            long need = set.Files.Sum(f =>
            {
                var dest = Path.Combine(dir, f.Name);
                if (new FileInfo(dest) is { Exists: true } fi && fi.Length == f.Size) return 0L;
                var part = new FileInfo(dest + ".part");
                return f.Size - (part.Exists && part.Length < f.Size ? part.Length : 0);
            });
            if (need > 0 && FreeBytes(dir) is long free && free < need + DiskMargin)
                throw new IOException($"not enough disk space for the {set.What}: needs {need / 1048576 + 1} MB plus {DiskMargin / 1048576} MB headroom, " +
                    $"only {free / 1048576} MB free in {dir}");

            foreach (var f in set.Files)
            {
                var dest = Path.Combine(dir, f.Name);
                if (new FileInfo(dest) is { Exists: true } fi && fi.Length == f.Size) { done += f.Size; continue; }
                _log.LogInformation("Asubz: downloading {What} file {Name} ({MB} MB)", set.What, f.Name, Math.Max(1, f.Size / 1048576));
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        var start = done;
                        await DownloadAsync(set.BaseUrl + (f.Remote ?? f.Name), f, dest + ".part", got => progress?.Report((start + got) / (double)total), ct).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception e) when (attempt < MaxAttempts && !ct.IsCancellationRequested
                        && e is HttpRequestException or IOException or TimeoutException)
                    {
                        _log.LogWarning("Asubz: download of {Name} interrupted ({Error}); resuming (attempt {N})", f.Name, e.Message, attempt + 1);
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * attempt)), ct).ConfigureAwait(false);
                    }
                }
                File.Move(dest + ".part", dest, overwrite: true);
                done += f.Size;
            }
            progress?.Report(1);
            return dir;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Downloads into <paramref name="part"/>, resuming what is already there (HTTP Range), and verifies size and
    /// SHA-256. A read that delivers nothing for <see cref="StallTimeout"/> throws <see cref="TimeoutException"/>.</summary>
    private async Task DownloadAsync(string url, ModelFile f, string part, Action<long> onBytes, CancellationToken ct)
    {
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have >= f.Size) { File.Delete(part); have = 0; }

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            stall.CancelAfter(StallTimeout);
            using var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
            if (have > 0 && r.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0;   // server ignored the range

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            await using (var dst = new FileStream(part, have > 0 ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite))
            {
                // hash what we already have, then append
                int n;
                if (have > 0)
                {
                    dst.SetLength(have);
                    while ((n = await dst.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) sha.AppendData(buf, 0, n);
                }
                await using var src = await r.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                long got = have;
                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    n = await src.ReadAsync(buf, stall.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    sha.AppendData(buf, 0, n);
                    got += n;
                    if (got > f.Size) break;   // not the file we pinned: don't keep filling the disk
                    onBytes(got);
                }
                if (got < f.Size) throw new IOException($"connection closed after {got} of {f.Size} bytes");
                var hash = got == f.Size ? Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() : "(too long)";
                if (got != f.Size || hash != f.Sha256)
                {
                    dst.Close(); File.Delete(part);
                    // a resumed .part may be left over from an older or broken download: start over (retried)
                    if (have > 0) throw new IOException($"resumed download of {f.Name} did not verify; starting it over");
                    throw new InvalidDataException($"download of {f.Name} is corrupt (size {got}, sha256 {hash})");
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"no data from the model server for {StallTimeout.TotalSeconds:F0} s");
        }
    }
}
