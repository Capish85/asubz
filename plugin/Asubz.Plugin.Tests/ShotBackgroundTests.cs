using Asubz.Plugin.Services;
using Xunit;

namespace Asubz.Plugin.Tests;

/// <summary>Run 357: the shot changes are looked for while the speech is transcribed.</summary>
public class ShotBackgroundTests
{
    [Fact]
    public async Task Disposing_stops_a_search_not_wanted_any_more()
    {
        var stopped = new TaskCompletionSource();
        var shots = new ShotChangeReader.Background(async stop =>
        {
            try { await Task.Delay(Timeout.Infinite, stop); }
            catch (OperationCanceledException) { stopped.SetResult(); throw; }
            return new List<double>();
        }, CancellationToken.None);
        var dispose = shots.DisposeAsync().AsTask();
        Assert.Same(dispose, await Task.WhenAny(dispose, Task.Delay(10000)));
        Assert.True(stopped.Task.IsCompleted);
    }

    [Fact]
    public async Task The_cuts_found_are_kept_and_a_failure_does_not_escape_disposing()
    {
        var done = new ShotChangeReader.Background(_ => Task.FromResult(new List<double> { 1.5, 3 }), CancellationToken.None);
        Assert.Equal(new[] { 1.5, 3 }, await done.Cuts);
        Assert.True(done.Took >= TimeSpan.Zero);
        await done.DisposeAsync();

        var failed = new ShotChangeReader.Background(_ => throw new InvalidOperationException("no ffmpeg"), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.Cuts);
        await failed.DisposeAsync();   // seen already: not thrown again
    }

    [Fact]
    public async Task The_job_being_cancelled_stops_the_search()
    {
        using var job = new CancellationTokenSource();
        var shots = new ShotChangeReader.Background(async stop => { await Task.Delay(Timeout.Infinite, stop); return new List<double>(); }, job.Token);
        job.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shots.Cuts);
        await shots.DisposeAsync();
    }
}
