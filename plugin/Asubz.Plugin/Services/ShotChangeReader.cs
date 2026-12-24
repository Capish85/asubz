using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Asubz.Plugin.Services;

/// <summary>Shot changes of a video, by ffmpeg's scene score on frames scaled to 160 px wide: about 1 s per minute of
/// 1080p video (run 109: 10 minutes of Dune: Part Two in 9 s, 152 cuts).</summary>
public static partial class ShotChangeReader
{
    public const double SceneScore = 0.3;
    public static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(5);

    public static IReadOnlyList<string> Args(string video) => new[]
    {
        "-v", "info", "-nostdin", "-i", video, "-map", "0:v:0", "-an", "-sn", "-dn",
        "-vf", $"scale=160:-2,select='gt(scene,{SceneScore.ToString(CultureInfo.InvariantCulture)})',showinfo", "-f", "null", "-",
    };

    /// <summary>The time of a showinfo line, or null.</summary>
    public static double? Time(string line) =>
        line.Contains("Parsed_showinfo", StringComparison.Ordinal) && PtsTime().Match(line) is { Success: true } m
            && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : null;

    [GeneratedRegex(@"pts_time:\s*(-?[0-9.]+)")] private static partial Regex PtsTime();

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
            try { p.Kill(true); } catch { /* already gone */ }
            throw;
        }
        if (yielded || stalled)
        {
            try { p.Kill(true); } catch { /* already gone */ }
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
