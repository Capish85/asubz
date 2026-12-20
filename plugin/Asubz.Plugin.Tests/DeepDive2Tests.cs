using System.Net;
using System.Security.Cryptography;
using Asubz.Plugin.Local;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Deep-dive run 2: model downloads (disk space, stale partial files, oversized responses).</summary>
public class DeepDive2Tests
{
    private sealed class Server(Func<HttpRequestMessage, byte[]> body) : HttpMessageHandler
    {
        public int Requests;
        public List<long> RangeStarts = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            var from = r.Headers.Range?.Ranges.First().From ?? 0;
            RangeStarts.Add(from);
            var b = body(r);
            var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(b.AsMemory((int)Math.Min(from, b.Length)).ToArray()),
            };
            return Task.FromResult(resp);
        }
    }

    private static (byte[] Data, ModelStore.ModelFile File) Model(int size = 500_000)
    {
        var data = new byte[size]; new Random(size).NextBytes(data);
        return (data, new ModelStore.ModelFile("encoder-model.int8.onnx", data.Length, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()));
    }

    private static ModelStore Store(string root, HttpMessageHandler h, ModelStore.ModelFile f, Func<string, long?>? free = null) =>
        new(root, new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan }, NullLogger.Instance, new[] { f }, "http://models/")
        {
            StallTimeout = TimeSpan.FromSeconds(5),
            FreeBytes = free ?? (_ => null),
        };

    [Fact]
    public async Task Not_enough_disk_space_fails_before_downloading_anything()
    {
        var (data, file) = Model();
        var server = new Server(_ => data);
        var root = Directory.CreateTempSubdirectory("asubz-dd2").FullName;
        var store = Store(root, server, file, _ => file.Size + ModelStore.DiskMargin - 1);

        var e = await Assert.ThrowsAsync<IOException>(() => store.EnsureParakeetAsync(null, CancellationToken.None));
        Assert.Contains("not enough disk space", e.Message);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task Disk_space_check_counts_only_what_is_still_missing()
    {
        var (data, file) = Model();
        var root = Directory.CreateTempSubdirectory("asubz-dd2").FullName;
        var dir = Path.Combine(root, ModelStore.Parakeet.Key);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, file.Name + ".part"), data[..400_000]);   // 100 kB left to fetch
        var store = Store(root, new Server(_ => data), file, _ => 100_000 + ModelStore.DiskMargin);

        await store.EnsureParakeetAsync(null, CancellationToken.None);
        Assert.True(store.IsReady());
    }

    [Fact]
    public async Task Stale_partial_file_is_discarded_and_the_download_starts_over()
    {
        var (data, file) = Model();
        var root = Directory.CreateTempSubdirectory("asubz-dd2").FullName;
        var dir = Path.Combine(root, ModelStore.Parakeet.Key);
        Directory.CreateDirectory(dir);
        var stale = new byte[200_000]; new Random(7).NextBytes(stale);   // from an older revision: wrong bytes
        File.WriteAllBytes(Path.Combine(dir, file.Name + ".part"), stale);
        var server = new Server(_ => data);

        var got = await Store(root, server, file).EnsureParakeetAsync(null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(got, file.Name)));
        Assert.Equal(new long[] { 200_000, 0 }, server.RangeStarts);
    }

    [Fact]
    public async Task Oversized_response_is_cut_off_and_rejected()
    {
        var (data, file) = Model();
        var huge = new byte[data.Length * 4];
        var root = Directory.CreateTempSubdirectory("asubz-dd2").FullName;
        var store = Store(root, new Server(_ => huge), file);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureParakeetAsync(null, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(store.ParakeetDir, file.Name + ".part")));
        Assert.False(store.IsReady());
    }
}
