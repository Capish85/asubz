using System.Diagnostics;
using System.Runtime.CompilerServices;

/// <summary>Every temp file and folder the tests make (Directory.CreateTempSubdirectory, Path.GetTempPath, ffmpeg's
/// output) goes into one folder per test run, deleted when the run ends. Before this, each run left ~80 folders in the
/// machine's temp folder (9 GB after a few hundred runs). Folders of earlier runs whose process is gone (a crash, a
/// killed run) are removed at the start of the next run.</summary>
internal static class TestTemp
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "asubz-tests");
    public static string RunFolder { get; private set; } = "";

    [ModuleInitializer]
    internal static void Init()
    {
        Directory.CreateDirectory(Root);
        foreach (var old in Directory.EnumerateDirectories(Root))
            if (int.TryParse(Path.GetFileName(old), out var pid) && !Alive(pid))
                TryDelete(old);
        RunFolder = Path.Combine(Root, Environment.ProcessId.ToString());
        Directory.CreateDirectory(RunFolder);
        // Path.GetTempPath reads these every call (TMP/TEMP on Windows, TMPDIR elsewhere); child processes inherit them
        Environment.SetEnvironmentVariable("TMP", RunFolder);
        Environment.SetEnvironmentVariable("TEMP", RunFolder);
        Environment.SetEnvironmentVariable("TMPDIR", RunFolder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(RunFolder);
    }

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a file still locked: next run */ }
    }
}
