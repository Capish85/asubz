using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Asubz.Plugin.Local;

/// <summary>Jellyfin loads plugins from their own folder, where the .NET host does not look for native libraries.
/// Point ONNX Runtime's P/Invokes at runtimes/&lt;rid&gt;/native next to the plugin dll.</summary>
public static class NativeLoader
{
    private static readonly object Gate = new();
    private static bool _done;

    public static string Rid()
    {
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            var a => a.ToString().ToLowerInvariant(),
        };
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return $"{os}-{arch}";
    }

    private static string FileName =>
        OperatingSystem.IsWindows() ? "onnxruntime.dll" : OperatingSystem.IsMacOS() ? "libonnxruntime.dylib" : "libonnxruntime.so";

    public static string? NativePath()
    {
        var dir = Path.GetDirectoryName(typeof(NativeLoader).Assembly.Location);
        if (string.IsNullOrEmpty(dir)) return null;
        var p = Path.Combine(dir, "runtimes", Rid(), "native", FileName);
        return File.Exists(p) ? p : null;
    }

    public static void Ensure()
    {
        // a lock, not a flag swap: a second caller must not create a session before the resolver is in place
        lock (Gate)
        {
            if (_done) return;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
                // a resolver is already registered (by ONNX Runtime itself or the host): rely on it
            }
            _done = true;
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!name.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        var p = NativePath();
        return p is not null && NativeLibrary.TryLoad(p, out var h) ? h : IntPtr.Zero;
    }
}
