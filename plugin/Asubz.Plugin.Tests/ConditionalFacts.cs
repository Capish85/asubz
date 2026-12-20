using Xunit;

/// <summary>A test that needs outside resources (models, a running engine, sample media). Without the environment
/// variables it is reported as Skipped with what to set, instead of passing without having checked anything.</summary>
public sealed class EnvFactAttribute : FactAttribute
{
    public EnvFactAttribute(params string[] variables)
    {
        var missing = variables.Where(v => string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))).ToArray();
        if (missing.Length > 0) Skip = "set " + string.Join(", ", missing) + " to run";
    }
}

/// <summary>A test that needs ffmpeg on PATH: Skipped without it, unless ASUBZ_REQUIRE_FFMPEG=1 (CI), where it runs and
/// fails.</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Have = new(() =>
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg", "-version")
                { RedirectStandardOutput = true, UseShellExecute = false });
            p!.WaitForExit(); return p.ExitCode == 0;
        }
        catch (Exception) { return false; }
    });

    public FfmpegFactAttribute()
    {
        if (!Have.Value && Environment.GetEnvironmentVariable("ASUBZ_REQUIRE_FFMPEG") != "1")
            Skip = "ffmpeg not on PATH";
    }
}
