using System.Text.Json;
using System.Text.RegularExpressions;

namespace Asubz.Plugin;

/// <summary>Keeps Asubz's footprint in Jellyfin's plugins folder small. The release zip carries ONNX Runtime for four
/// platforms (about 106 MB this server never uses), and on Windows Jellyfin can't delete the previous version's
/// folder while it runs (its native runtime is loaded), so every update left one behind: on the server Asubz_0.5.2.0
/// and Asubz_0.5.3.0 stayed next to the running 0.5.4.0 (127 MB). At start-up Asubz removes the other platforms'
/// runtimes from its own folder and its own older version folders that Jellyfin has given up on.</summary>
public static partial class PluginFolders
{
    [GeneratedRegex(@"^Asubz_(\d+(?:\.\d+){1,3})$")]
    private static partial Regex VersionFolder();

    /// <param name="Newer">A newer Asubz installed next to this one that Jellyfin didn't load ("0.5.16.0 (Malfunctioned)"), or
    /// null. Run 42: after an in-place update the server ran an old version for an hour with nothing in the log.</param>
    public sealed record Result(int Runtimes, int Folders, long Bytes, string? Newer = null);

    /// <param name="ownDir">The running version's folder; nothing happens unless it is a Jellyfin install (Asubz_&lt;version&gt;).</param>
    /// <param name="rid">This machine's runtime id; its runtime must be present, or nothing is removed.</param>
    public static Result Tidy(string ownDir, Version own, string rid)
    {
        int runtimes = 0, folders = 0; long bytes = 0; string? newer = null; Version? newest = null;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(ownDir));
        if (!VersionFolder().IsMatch(name)) return new(0, 0, 0);   // a build output or test folder: leave it alone

        var mine = Path.Combine(ownDir, "runtimes", rid);
        if (Directory.Exists(mine) && Directory.EnumerateFiles(mine, "*", SearchOption.AllDirectories).Any())
            foreach (var d in Directory.EnumerateDirectories(Path.Combine(ownDir, "runtimes")))
                if (!string.Equals(Path.GetFileName(d), rid, StringComparison.OrdinalIgnoreCase) && TryDelete(d, ref bytes)) runtimes++;

        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ownDir));
        if (parent is not null)
            foreach (var d in Directory.EnumerateDirectories(parent, "Asubz_*"))
            {
                var m = VersionFolder().Match(Path.GetFileName(d));
                if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var v) || v == own) continue;
                if (v > own)
                {
                    if (newest is not null && v <= newest || !File.Exists(Path.Combine(d, "Asubz.Plugin.dll"))) continue;
                    var status = Status(d);
                    if (status is "Deleted") continue;   // Jellyfin removes it at the next start
                    newest = v; newer = status is null ? $"{v}" : $"{v} ({status})";
                    continue;
                }
                if (IsAbandoned(d) && TryDelete(d, ref bytes, first: "Asubz.Plugin.dll")) folders++;
            }
        return new(runtimes, folders, bytes, newer);
    }

    /// <summary>Any older Asubz: Jellyfin loads one version of a plugin, so while this one runs an older folder is unused,
    /// whatever its status. Run 38: after an in-place update Jellyfin gave a leftover 0.5.2.0 folder a fresh "Active"
    /// meta.json and loaded it instead of the new version; keeping Active folders left that trap in place.</summary>
    private static bool IsAbandoned(string dir)
    {
        var meta = Path.Combine(dir, "meta.json");
        if (!File.Exists(meta)) return true;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(meta));
            var root = doc.RootElement;
            var isAsubz = root.TryGetProperty("name", out var n) && n.GetString() == "Asubz";
            return isAsubz;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// <summary>The status in a version folder's meta.json ("Active", "Malfunctioned", "Deleted"), or null.</summary>
    private static string? Status(string dir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "meta.json")));
            return doc.RootElement.TryGetProperty("status", out var s) ? s.GetString() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <param name="first">Deleted before anything else; when it can't be (still loaded), nothing is touched. A partial delete
    /// once removed an old version's meta.json but not its locked DLL, and Jellyfin then loaded that folder as a plugin
    /// without a manifest: the server ran 0.5.2.0 again after a restart (run 37).</param>
    private static bool TryDelete(string dir, ref long bytes, string? first = null)
    {
        long size = 0;
        try { size = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (first is not null && File.Exists(Path.Combine(dir, first)))
        {
            try { File.Delete(Path.Combine(dir, first)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // loaded: next start
        }
        try { Directory.Delete(dir, recursive: true); bytes += size; return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // in use: next start
    }
}
