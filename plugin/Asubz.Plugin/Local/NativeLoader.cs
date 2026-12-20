using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Asubz.Plugin.Local;

/// <summary>Jellyfin loads plugins from their own folder, where the .NET host does not look for native libraries.
/// Point ONNX Runtime's P/Invokes at runtimes/&lt;rid&gt;/native next to the plugin dll (see <see cref="PackagedSuffix"/>).</summary>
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

    /// <summary>Suffix the release zip gives the native libraries. Jellyfin loads every *.dll in a plugin folder as a .NET
    /// assembly whenever meta.json's assemblies list is missing (it rewrites meta.json itself), and a native
    /// onnxruntime.dll then gets the whole plugin disabled; a name that is not *.dll is never scanned.</summary>
    public const string PackagedSuffix = ".native";

    public static string? NativePath() =>
        Path.GetDirectoryName(typeof(NativeLoader).Assembly.Location) is { Length: > 0 } dir ? NativePath(dir) : null;

    /// <summary>The release layout (&lt;lib&gt;.native) first, then the plain name a dotnet build output has.</summary>
    public static string? NativePath(string pluginDir)
    {
        var p = Path.Combine(pluginDir, "runtimes", Rid(), "native", FileName);
        if (File.Exists(p + PackagedSuffix)) return p + PackagedSuffix;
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
