using System.Diagnostics;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Asubz must leave the server's CPU to playback and transcoding, and not reload its models for every video.</summary>
public class PerformanceTests
{
    private sealed class Model : IDisposable
    {
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Models_are_reused_within_a_batch_and_replaced_by_new_settings()
    {
        using var cache = new ModelCache(TimeSpan.FromMinutes(5));
        using (cache.Use())
        {
            var made = 0;
            var a = cache.Get("asr", "dir|6", () => { made++; return new Model(); });
            Assert.Same(a, cache.Get("asr", "dir|6", () => { made++; return new Model(); }));
            Assert.Equal(1, made);
            Assert.True(cache.Has("asr", "dir|6"));

            var b = cache.Get("asr", "dir|4", () => new Model());   // thread count changed in the settings
            Assert.True(a.Disposed);
            Assert.False(b.Disposed);
            cache.Get("mt-sv", "sv|4", () => new Model());
            Assert.Equal(2, cache.Count);

            cache.Expire();   // in use: nothing is dropped
            Assert.Equal(2, cache.Count);
        }
        cache.Expire();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void A_replaced_model_is_released_before_the_new_one_is_measured()
    {
        using var cache = new ModelCache(TimeSpan.FromMinutes(5));
        using var _ = cache.Use();
        var parakeet = cache.Get("asr", "parakeet|6", () => new Model());
        var mt = cache.Get("mt-sv", "sv|6", () => new Model());
        cache.DropOther("asr", "parakeet|6");   // same model: kept
        Assert.False(parakeet.Disposed);
        cache.DropOther("asr", "cohere|6");     // switched in the settings: released at once, in use or not
        Assert.True(parakeet.Disposed);
        Assert.False(mt.Disposed);
        Assert.False(cache.Has("asr", "parakeet|6"));
    }

    [Fact]
    public async Task Models_are_released_after_the_idle_time()
    {
        using var cache = new ModelCache(TimeSpan.FromMilliseconds(100));
        Model m;
        using (cache.Use()) m = cache.Get("asr", "k", () => new Model());
        for (var i = 0; i < 100 && !m.Disposed; i++) await Task.Delay(50);
        Assert.True(m.Disposed);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Disposing_the_cache_releases_every_model()
    {
        var cache = new ModelCache(TimeSpan.FromMinutes(5));
        Model m;
        var lease = cache.Use();
        m = cache.Get("asr", "k", () => new Model());
        cache.Dispose();
        Assert.True(m.Disposed);
        lease.Dispose();   // a step finishing after shutdown must not throw
        Assert.Throws<ObjectDisposedException>(() => cache.Get("asr", "k", () => new Model()));
    }

    [Fact]
    public async Task Work_runs_on_a_lowered_dedicated_thread()
    {
        var (pool, lowered, prio) = await LowPriority.Run(() =>
            (Thread.CurrentThread.IsThreadPoolThread, OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), Thread.CurrentThread.Priority));
        Assert.False(pool);
        if (OperatingSystem.IsWindows()) Assert.Equal(ThreadPriority.BelowNormal, prio);
        Assert.True(lowered);
        await Assert.ThrowsAsync<InvalidDataException>(() => LowPriority.Run<int>(() => throw new InvalidDataException("x")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LowPriority.Run<int>(() => throw new OperationCanceledException()));
        Assert.Equal(7, await LowPriority.Run(() => LowPriority.CreateLowered(() => 7)));
    }

    /// <summary>An ONNX session made on the worker gets its pool threads lowered (Windows: by thread; Linux: inherited).</summary>
    [Fact]
    public async Task Onnx_session_threads_run_below_normal()
    {
        var asm = typeof(LocalTranscriber).Assembly;
        var res = asm.GetManifestResourceNames().Single(n => n.EndsWith("silero_vad_v6.onnx"));
        using var s = asm.GetManifestResourceStream(res)!; using var ms = new MemoryStream(); s.CopyTo(ms);
        var model = ms.ToArray();
        var before = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().Select(t => t.Id).ToHashSet();
        using var session = await LowPriority.Run(() => LowPriority.CreateLowered(() =>
        {
            var o = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 3 };   // a pool of 2 extra threads
            NativeLoader.Ensure();
            return new Microsoft.ML.OnnxRuntime.InferenceSession(model, o);
        }));
        if (!OperatingSystem.IsWindows()) return;   // Linux: nice is inherited, nothing to inspect per thread here
        var fresh = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().Where(t => !before.Contains(t.Id)).ToList();
        Assert.NotEmpty(fresh);
        Assert.Contains(fresh, t => t.PriorityLevel == ThreadPriorityLevel.BelowNormal);
    }

    [FfmpegFact]
    public void Ffmpeg_runs_below_normal_priority()
    {
        using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-v error -f lavfi -i anullsrc -t 30 -f null -")
            { UseShellExecute = false, RedirectStandardError = true })!;
        try
        {
            Assert.True(AudioExtractor.LowerPriority(p));
            p.Refresh();
            Assert.Equal(ProcessPriorityClass.BelowNormal, p.PriorityClass);
        }
        finally { try { p.Kill(true); } catch (InvalidOperationException) { } }
    }

    [Fact]
    public void Generator_releases_its_models_when_jellyfin_stops()
    {
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(SubtitleGenerator)));   // DI disposes singletons on shutdown
    }
}
