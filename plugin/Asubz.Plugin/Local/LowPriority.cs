using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Asubz.Plugin.Local;

/// <summary>Speech recognition and translation run below normal priority, so playback, transcoding and the web UI always
/// get the CPU first and Asubz only uses what is left over. ONNX Runtime does its work on its own native thread pool,
/// created with each session: on Linux those threads inherit the creating thread's nice value; on Windows thread
/// priority is not inherited, so the pool threads a session creates are lowered right after it is made.</summary>
public static class LowPriority
{
    /// <summary>Runs <paramref name="work"/> on a dedicated below-normal thread (a thread-pool thread must not be lowered:
    /// on Linux an unprivileged process can never raise it back).</summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try
            {
                LowerCurrentThread();
                done.TrySetResult(work());
            }
            catch (OperationCanceledException e) { done.TrySetCanceled(e.CancellationToken); }
            catch (Exception e) { done.TrySetException(e); }
        })
        { IsBackground = true, Name = "Asubz worker" };
        t.Start();
        return done.Task;
    }

    /// <summary>Creates ONNX sessions so that their pool threads run below normal too (see the class summary).</summary>
    public static T CreateLowered<T>(Func<T> create)
    {
        if (!OperatingSystem.IsWindows()) return create();   // Linux: inherited from the (lowered) creating thread
        var before = ThreadIds();
        var made = create();
        try { LowerNativeThreadsExcept(before); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { /* best effort */ }
        return made;
    }

    /// <summary>The lowering actually applied to the calling thread, for the log and tests.</summary>
    public static bool LowerCurrentThread()
    {
        try
        {
            if (OperatingSystem.IsWindows()) { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; return true; }
            // Linux: nice is per thread, and setpriority(PRIO_PROCESS, 0) changes only the calling thread
            if (OperatingSystem.IsLinux()) return setpriority(0, 0, 10) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ThreadStateException) { }
        return false;   // macOS: setpriority(0) would lower the whole Jellyfin process
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static HashSet<int> ThreadIds()
    {
        using var p = Process.GetCurrentProcess();
        return p.Threads.Cast<ProcessThread>().Select(t => t.Id).ToHashSet();
    }

    /// <summary>Windows: new threads that .NET did not start (their start address is outside coreclr.dll) are the
    /// session's ONNX Runtime pool threads.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]   // only called behind OperatingSystem.IsWindows()
    private static void LowerNativeThreadsExcept(HashSet<int> before)
    {
        using var p = Process.GetCurrentProcess();
        var clr = p.Modules.Cast<ProcessModule>().FirstOrDefault(m => string.Equals(m.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase));
        if (clr is null) return;
        long lo = clr.BaseAddress, hi = lo + clr.ModuleMemorySize;
        foreach (ProcessThread t in p.Threads)
        {
            if (before.Contains(t.Id)) continue;
            try
            {
                var start = (long)t.StartAddress;
                if (start >= lo && start < hi) continue;   // a .NET thread
                t.PriorityLevel = ThreadPriorityLevel.BelowNormal;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* exited meanwhile */ }
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setpriority(int which, int who, int prio);
}
