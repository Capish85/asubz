using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>Uses Jellyfin's own ffmpeg to turn any container/codec into 16 kHz mono audio for the engines.</summary>
public sealed class AudioExtractor
{
    /// <summary>ffmpeg is killed when its output hasn't grown for this long (a stalled network share, a broken file).</summary>
    public static TimeSpan StallTimeout { get; set; } = TimeSpan.FromMinutes(5);

    private readonly string _ffmpeg;
    private readonly ILogger _log;

    public AudioExtractor(string ffmpegPath, ILogger log) { _ffmpeg = ffmpegPath; _log = log; }

    /// <summary>The resampler keeps the audio on the file's timeline: async=1 fills timestamp gaps with silence (broken
    /// TV recordings) and first_pts=0 pads an audio track that starts later than the file (delayed audio). Without it
    /// every subtitle after a gap or delay would show up early by that amount.</summary>
    /// Surround: dialogue lives in the centre, so it is kept at full level, and a limiter stops loud scenes (all three
    /// front channels near full scale add up to +6 dB) from being hard-clipped; quiet passages are left untouched
    /// (keep in step with engine/asubz_engine/audio.py and pipeline.py).
    public static string BuildFilter(int channels) =>
        (channels > 2 ? "pan=mono|c0=1.0*FC+0.5*FL+0.5*FR,alimiter=limit=0.95:level=0," : "") + "aresample=16000:async=1:first_pts=0";

    /// <summary>For the built-in engine's surround audio: two tracks, the centre channel and the front pair at half level,
    /// so <see cref="Local.Wav.ReadDialogue16k"/> can take the centre alone (run 33: dialogue sits there, the front pair
    /// carries the music and effects) and fall back to the usual mix when the centre is near silent.</summary>
    public static string BuildSplitFilter() => "pan=stereo|c0=FC|c1=0.5*FL+0.5*FR,aresample=16000:async=1:first_pts=0";

    /// <summary>Output codec follows the file extension: .wav → 16-bit PCM (built-in engine; surround as the two tracks of
    /// <see cref="BuildSplitFilter"/>), anything else → mono FLAC (remote engine).</summary>
    public static IReadOnlyList<string> BuildArgs(string input, int streamIndex, int channels, string output)
    {
        var wav = output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
        var split = wav && channels > 2;
        return new[]
        {
            "-v", "error", "-y", "-i", input, "-map", $"0:{streamIndex}", "-vn", "-sn", "-dn",
            "-af", split ? BuildSplitFilter() : BuildFilter(channels), "-ac", split ? "2" : "1", "-ar", "16000",
            "-c:a", wav ? "pcm_s16le" : "flac", output,
        };
    }

    private static readonly string[] ReadErrors =
        { "Input/output error", "I/O error", "Connection reset", "Connection timed out", "Network is unreachable" };

    /// <summary>The line of ffmpeg's error output that says reading the input failed, or null. Damage inside the file
    /// ("invalid as first byte of an EBML number") is skipped over by ffmpeg and isn't counted.</summary>
    public static string? ReadBrokeOff(string? stderr) =>
        (stderr ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => ReadErrors.Any(e => l.Contains(e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Background work: Jellyfin's own transcodes (normal priority) and playback come first.</summary>
    public static bool LowerPriority(Process p)
    {
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; return true; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;   // exited already, or not allowed here: run at normal priority
        }
    }

    /// <param name="yieldWhen">Looked at every few seconds: when true, ffmpeg is stopped and <see cref="YieldException"/>
    /// thrown, so a stream that just started gets the network and the disk (pause while playing).</param>
    public async Task ExtractAsync(string input, int streamIndex, int channels, string output, CancellationToken ct, Func<bool>? yieldWhen = null)
    {
        var psi = new ProcessStartInfo(_ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in BuildArgs(input, streamIndex, channels, output)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
        LowerPriority(p);
        var err = p.StandardError.ReadToEndAsync(ct);
        var stalled = false; var yielded = false;
        try
        {
            // watchdog: the output must keep growing
            long lastSize = -1; var lastGrowth = DateTime.UtcNow;
            var exit = p.WaitForExitAsync(ct);
            while (!exit.IsCompleted)
            {
                await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(Math.Min(5, StallTimeout.TotalSeconds / 2)), ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!exit.IsCompleted && yieldWhen?.Invoke() == true)
                {
                    yielded = true;
                    try { p.Kill(true); } catch { /* already gone */ }
                    break;
                }
                var size = File.Exists(output) ? new FileInfo(output).Length : 0;
                if (size != lastSize) { lastSize = size; lastGrowth = DateTime.UtcNow; }
                else if (DateTime.UtcNow - lastGrowth > StallTimeout && !exit.IsCompleted)
                {
                    stalled = true;
                    try { p.Kill(true); } catch { /* already gone */ }
                    break;
                }
            }
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* already gone */ }
            // let it exit before the caller deletes its half-written file: a file still open can't be deleted on Windows
            // (run 54: a cancelled run left a 109 MB .wav in Jellyfin's temp folder)
            try { p.WaitForExit(10000); } catch (InvalidOperationException) { }
            throw;
        }
        if (yielded) throw new YieldException("someone started watching");
        if (stalled)
            throw new TimeoutException($"ffmpeg made no progress for {StallTimeout.TotalMinutes:F0} min reading {input} (stalled share or broken file)");
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed ({p.ExitCode}): {await err.ConfigureAwait(false)}");
        // ffmpeg ends "successfully" when reading the file failed partway (a network share dropping the connection, a bad
        // sector): the audio stops there, and subtitles were made for part of the video and never made again (run 272).
        // A failure instead, tried again on the next runs
        if (ReadBrokeOff(await err.ConfigureAwait(false)) is { } broke)
            throw new IOException($"reading {input} broke off ({broke})");
        _log.LogDebug("Asubz: extracted audio stream {Index} of {File}", streamIndex, input);
    }
}
