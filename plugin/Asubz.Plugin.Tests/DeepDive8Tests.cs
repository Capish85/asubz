using System.Net;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Deep-dive run 8: EngineClient and settings.</summary>
public class DeepDive8Tests
{
    private sealed class Engine(Func<HttpRequestMessage, string> status) : HttpMessageHandler
    {
        public readonly List<string?> Keys = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Keys.Add(r.Headers.TryGetValues("X-Api-Key", out var v) ? v.Single() : null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(status(r)) });
        }
    }

    private sealed class NotFound(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(body) });
    }

    [Fact]   // run 321: a language the job didn't make is the video's trouble; a job the engine forgot stops the run
    public async Task A_missing_language_fails_the_video_and_a_forgotten_job_stops_the_run()
    {
        var lang = new EngineClient(new HttpClient(new NotFound("{\"detail\":\"language not produced\"}")), "http://engine:8765", "", NullLogger.Instance);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => lang.GetSrtAsync("job", "sv", CancellationToken.None));
        Assert.StartsWith("engine job failed", e.Message);
        Assert.Contains("Swedish", e.Message);
        var gone = new EngineClient(new HttpClient(new NotFound("{\"detail\":\"no such job\"}")), "http://engine:8765", "", NullLogger.Instance);
        await Assert.ThrowsAsync<EngineUnavailableException>(() => gone.GetSrtAsync("job", "sv", CancellationToken.None));
    }

    [Fact]
    public async Task Time_waiting_in_the_engine_queue_does_not_count_toward_the_job_timeout()
    {
        var polls = 0;
        var engine = new Engine(_ => ++polls < 3 ? "{\"status\":\"queued\"}" : "{\"status\":\"done\"}");
        var c = new EngineClient(new HttpClient(engine), "http://engine:8765", "", NullLogger.Instance);
        // two queued polls are 3 s apart, far beyond the 1 s limit: before the fix this timed out
        var s = await c.WaitAsync("job", TimeSpan.FromSeconds(1), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("done", s.Status);
    }

    [Theory]
    [InlineData("{\"status\":\"failed\",\"error\":\"OutOfMemoryError: CUDA out of memory. Tried to allocate 2.00 GiB\"}", true)]
    [InlineData("{\"status\":\"failed\",\"error\":\"LocalEntryNotFoundError: cannot find the requested files in the cache\"}", true)]
    [InlineData("{\"status\":\"failed\",\"error\":\"OSError: [Errno 28] No space left on device\"}", true)]
    [InlineData("{\"status\":\"cancelled\",\"error\":null}", true)]
    [InlineData("{\"status\":\"failed\",\"error\":\"SystemExit: 1\"}", true)]          // run 201: the engine (since run 200) fails the job instead of dying
    [InlineData("{\"status\":\"failed\",\"error\":\"KeyboardInterrupt: \"}", true)]
    [InlineData("{\"status\":\"failed\",\"error\":\"CalledProcessError: ffmpeg returned 1 (Invalid data found when processing input)\"}", false)]
    public async Task Engine_side_failures_do_not_count_against_the_file(string status, bool engineSide)
    {
        // run 73: GPU memory, a model download or a full disk on the engine used to count as the video's failure
        var c = new EngineClient(new HttpClient(new Engine(_ => status)), "http://engine:8765", "", NullLogger.Instance);
        var e = await Assert.ThrowsAnyAsync<Exception>(() => c.WaitAsync("job", TimeSpan.FromMinutes(5), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(engineSide, e is EngineUnavailableException);
    }

    [Fact]
    public async Task An_engine_that_never_starts_the_job_counts_as_unavailable_not_as_a_file_failure()
    {
        var engine = new Engine(_ => "{\"status\":\"queued\"}");   // worker thread died: queued forever
        var c = new EngineClient(new HttpClient(engine), "http://engine:8765", "", NullLogger.Instance) { QueueLimit = TimeSpan.FromMilliseconds(200) };
        var e = await Assert.ThrowsAsync<EngineUnavailableException>(() => c.WaitAsync("job", TimeSpan.FromMinutes(5), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("stuck", e.Message);
    }

    [Fact]
    public async Task A_running_job_still_times_out()
    {
        var engine = new Engine(_ => "{\"status\":\"running\"}");
        var c = new EngineClient(new HttpClient(engine), "http://engine:8765", "", NullLogger.Instance);
        await Assert.ThrowsAsync<TimeoutException>(() => c.WaitAsync("job", TimeSpan.FromMilliseconds(500), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_pasted_API_key_with_a_trailing_newline_is_sent_trimmed()
    {
        var engine = new Engine(_ => "{\"ok\":true}");
        var c = new EngineClient(new HttpClient(engine), "http://engine:8765", "  s3cret-key\r\n", NullLogger.Instance);
        Assert.True(await c.IsHealthyAsync(CancellationToken.None));
        Assert.Equal("s3cret-key", engine.Keys.Single());
    }

    [Fact]
    public void An_API_key_with_control_characters_is_a_clear_configuration_error()
    {
        var e = Assert.Throws<EngineUnavailableException>(() => new EngineClient(new HttpClient(), "http://engine:8765", "ab\u0001cd", NullLogger.Instance));
        Assert.Contains("API key", e.Message);
    }

    [Fact]
    public void CPU_threads_are_capped_at_the_core_count()
    {
        Assert.Equal(Environment.ProcessorCount, SubtitleGenerator.Threads(new PluginConfiguration { CpuThreads = 10_000 }));
        Assert.Equal(1, SubtitleGenerator.Threads(new PluginConfiguration { CpuThreads = 1 }));
    }
}
