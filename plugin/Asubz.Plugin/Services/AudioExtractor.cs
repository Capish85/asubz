using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>Uses Jellyfin's own ffmpeg to turn any container/codec into a small 16 kHz mono FLAC for the engine.</summary>
public sealed class AudioExtractor
{
    private readonly string _ffmpeg;
    private readonly ILogger _log;

    public AudioExtractor(string ffmpegPath, ILogger log) { _ffmpeg = ffmpegPath; _log = log; }

    public static string BuildFilter(int channels) =>
        channels > 2 ? "pan=mono|c0=1.0*FC+0.5*FL+0.5*FR,aresample=16000" : "aresample=16000";

    /// <summary>Output codec follows the file extension: .wav → 16-bit PCM (built-in engine), anything else → FLAC (remote engine).</summary>
    public static IReadOnlyList<string> BuildArgs(string input, int streamIndex, int channels, string output) => new[]
    {
        "-v", "error", "-y", "-i", input, "-map", $"0:{streamIndex}", "-vn", "-sn", "-dn",
        "-af", BuildFilter(channels), "-ac", "1", "-ar", "16000",
        "-c:a", output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? "pcm_s16le" : "flac", output,
    };

    public async Task ExtractAsync(string input, int streamIndex, int channels, string output, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in BuildArgs(input, streamIndex, channels, output)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start ffmpeg");
        var err = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { /* already gone */ } throw; }
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed ({p.ExitCode}): {await err.ConfigureAwait(false)}");
        _log.LogDebug("Asubz: extracted audio stream {Index} of {File}", streamIndex, input);
    }
}
