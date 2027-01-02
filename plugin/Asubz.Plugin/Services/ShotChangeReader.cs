using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Asubz.Plugin.Services;

/// <summary>Shot changes of a video, by ffmpeg's scene score on frames scaled to 160 px wide: about 1 s per minute of
/// 1080p video (run 109: 10 minutes of Dune: Part Two in 9 s, 152 cuts).</summary>
public static partial class ShotChangeReader
{
    public const double SceneScore = 0.3;

    /// <summary>Every frame is decoded (only 16 of 152 cuts in 10 minutes of Dune: Part Two are keyframes): 1080p H.264
    /// about 1 s per minute of video, 1080p HEVC 2.8 s, 4K about four times that (some 20 minutes for a film). Videos
    /// over 1080p (2.2 megapixels) are left with the speech timing.</summary>
    public static bool TooBig(int? width, int? height) => (long)(width ?? 0) * (height ?? 0) > 2_200_000;
    public static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(5);

    public static IReadOnlyList<string> Args(string video) => new[]
    {
        "-v", "info", "-nostdin", "-i", video, "-map", "0:V:0", "-an", "-sn", "-dn",
        // fast_bilinear: the default (bicubic) shrinking of each full-size frame to 160 px cost a fifth of the time; the
        // cuts found are the same to the frame (run 244: 5 min of H.264 1080p 3.5 → 2.8 s, 2 min of 10-bit HEVC 3.8 →
        // 2.9 s). Skipping the decoder's loop filter gained nothing measurable
        "-vf", $"scale=160:-2:flags=fast_bilinear,select='gt(scene,{SceneScore.ToString(CultureInfo.InvariantCulture)})',showinfo", "-f", "null", "-",
    };

    /// <summary>The time of a showinfo line, or null.</summary>
    public static double? Time(string line) =>
        line.Contains("Parsed_showinfo", StringComparison.Ordinal) && PtsTime().Match(line) is { Success: true } m
            && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null;

    [GeneratedRegex(@"pts_time:\s*(-?[0-9.]+)")] private static partial Regex PtsTime();

    /// <summary>Kills ffmpeg and lets it exit before the process is disposed, so the stderr reader ends on its own.</summary>
    private static void Stop(Process p, Task reader)
    {
        try { p.Kill(true); } catch { /* already gone */ }
        try { p.WaitForExit(10000); } catch (InvalidOperationException) { }
        _ = reader.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Shot changes looked for while the speech is transcribed (run 357: 10 minutes of 1080p HEVC, 48 s for the
    /// cuts and 30 s for the speech one after the other, 58 s side by side). Disposing stops ffmpeg when the cuts are
    /// not wanted after all (the job failed, was cancelled or read burned-in subtitles instead).</summary>
    public sealed class Background : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        public Task<List<double>> Cuts { get; }
        private readonly DateTime _started = DateTime.UtcNow;

        /// <summary>How long ffmpeg took, once <see cref="Cuts"/> is done.</summary>
        public TimeSpan Took { get; private set; }

        public Background(Func<CancellationToken, Task<List<double>>> read, CancellationToken ct)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _stop.Token;
            Cuts = Task.Run(async () =>
            {
                try { return await read(token).ConfigureAwait(false); }
                finally { Took = DateTime.UtcNow - _started; }
            }, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            if (!Cuts.IsCompleted) _stop.Cancel();
            try { await Cuts.ConfigureAwait(false); }
            catch { /* not wanted, or already seen by the job */ }
            _stop.Dispose();
        }
    }

    /// <param name="yieldWhen">Looked at every few seconds: when true, ffmpeg is stopped and <see cref="YieldException"/> thrown.</param>
    public static async Task<List<double>> ReadAsync(string ffmpeg, string video, CancellationToken ct, Func<bool>? yieldWhen = null)
    {
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in Args(video)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
        AudioExtractor.LowerPriority(p);
        var cuts = new List<double>();
        var lastLine = DateTime.UtcNow;
        var tail = new Queue<string>();
        var reader = Task.Run(async () =>
        {
            while (await p.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                lastLine = DateTime.UtcNow;
                if (Time(line) is { } t) lock (cuts) cuts.Add(t);
                else lock (tail) { tail.Enqueue(line); if (tail.Count > 5) tail.Dequeue(); }
            }
        }, CancellationToken.None);
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var yielded = false; var stalled = false;
        try
        {
            var exit = p.WaitForExitAsync(ct);
            while (!exit.IsCompleted)
            {
                await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(5), ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (exit.IsCompleted) break;
                if (yieldWhen?.Invoke() == true) { yielded = true; break; }
                if (DateTime.UtcNow - lastLine > StallTimeout) { stalled = true; break; }
            }
        }
        catch (OperationCanceledException)
        {
            Stop(p, reader);
            throw;
        }
        if (yielded || stalled)
        {
            Stop(p, reader);
            if (yielded) throw new YieldException("someone started watching");
            throw new TimeoutException($"ffmpeg made no progress for {StallTimeout.TotalMinutes:F0} min finding shot changes in {video}");
        }
        await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await reader.ConfigureAwait(false);
        await stdout.ConfigureAwait(false);
        if (p.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed ({p.ExitCode}): {string.Join(" | ", tail)}");
        cuts.Sort();
        return cuts;
    }
}
