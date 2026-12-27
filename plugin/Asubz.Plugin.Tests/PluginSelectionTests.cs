using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Asubz.Plugin;
using Xunit;

/// <summary>Run 205: the server ran 0.5.14.0 and then 0.5.18.0 after 0.6.0.0 and 0.6.2.1 were installed, and both new
/// versions' folders were gone. Jellyfin 12.4 picks the plugin version to load as below (PluginManager.DiscoverPlugins,
/// LocalPlugin.Compare, LoadManifest; copied because the tests build against 12.0, whose rule differs): a folder without
/// meta.json gets an id made from its name, plugins are sorted by name, then id, then version, the first enabled one from
/// the end is loaded and every other folder of that name is deleted. The leftover without a manifest sorted last.</summary>
public class PluginSelectionTests
{
    private static readonly Guid AsubzId = Guid.Parse("6f1c2a4e-3b7d-4c55-9a0e-5d8b1e2f7a10");
    private static readonly Version App = new(12, 4, 0, 0);

    private sealed record Entry(string Path, Guid Id, string Name, Version Version, int Status, bool Supported)
    {
        public bool Enabled => Supported && Status >= 0;
    }

    private static int StatusValue(string? s) => s switch
    {
        "Restart" => 1, "Active" or null => 0, "Disabled" => -1, "NotSupported" => -2, "Malfunctioned" => -3,
        "Superseded" or "Superceded" => -4, "Deleted" => -5, _ => 0,
    };

    private static Entry Load(string dir)
    {
        var meta = Path.Combine(dir, "meta.json");
        if (File.Exists(meta))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(meta));
            var r = doc.RootElement;
            string? Str(string k) => r.TryGetProperty(k, out var v) ? v.GetString() : null;
            var id = Guid.TryParse(Str("guid"), out var g) ? g : Guid.Empty;
            var abi = Version.TryParse(Str("targetAbi"), out var t) ? t : new Version(0, 0, 0, 1);
            return new(dir, id, Str("name") ?? "", Version.Parse(Str("version")!), StatusValue(Str("status")), App >= abi);
        }
        var folder = Path.GetFileName(dir);
        var i = folder.LastIndexOf('_');
        var name = folder[..i];
        var md5 = new Guid(MD5.HashData(Encoding.Unicode.GetBytes(name)));   // MediaBrowser.Common.Extensions.GetMD5
        return new(dir, md5, name, Version.Parse(folder[(i + 1)..]), 0, true);
    }

    /// <returns>The version Jellyfin loads and the versions it deletes.</returns>
    private static (Version? Loaded, List<Version> Deleted) Discover(string plugins, bool jellyfin124)
    {
        var all = Directory.EnumerateDirectories(plugins).Select(Load).ToList();
        all.Sort((a, b) =>
        {
            int c;
            if (jellyfin124)
            {
                c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                if (!a.Id.Equals(b.Id) && c == 0) c = a.Id.CompareTo(b.Id);
            }
            else c = a.Id.CompareTo(b.Id);   // master after 12.4
            return c == 0 ? a.Version.CompareTo(b.Version) : c;
        });
        Version? loaded = null; var deleted = new List<Version>();
        string lastName = ""; Guid lastId = Guid.Empty;
        for (int x = all.Count - 1; x >= 0; x--)
        {
            var e = all[x];
            bool newGroup = jellyfin124 ? !string.Equals(lastName, e.Name, StringComparison.OrdinalIgnoreCase)
                                        : e.Id == Guid.Empty || !lastId.Equals(e.Id);
            if (newGroup)
            {
                lastName = ""; lastId = Guid.Empty;
                if (e.Enabled) { lastName = e.Name; lastId = e.Id; if (e.Name == "Asubz") loaded ??= e.Version; }
                continue;
            }
            if (jellyfin124 && lastName.Length == 0) continue;
            if (e.Name == "Asubz") deleted.Add(e.Version);
        }
        return (loaded, deleted);
    }

    private static string Folder(string plugins, string version, string? status)
    {
        var d = Path.Combine(plugins, "Asubz_" + version);
        Directory.CreateDirectory(d);
        File.WriteAllBytes(Path.Combine(d, "Asubz.Plugin.dll"), new byte[10]);
        if (status is not null)
            File.WriteAllText(Path.Combine(d, "meta.json"),
                $"{{\"guid\":\"{AsubzId}\",\"name\":\"Asubz\",\"version\":\"{version}\",\"targetAbi\":\"12.0.0.0\",\"status\":\"{status}\"}}");
        return d;
    }

    [Fact]
    public void The_name_based_id_of_a_folder_without_a_manifest_sorts_after_Asubz_s_own()
    {
        var md5 = new Guid(MD5.HashData(Encoding.Unicode.GetBytes("Asubz")));
        Assert.True(md5.CompareTo(AsubzId) > 0);   // why the leftover won on Jellyfin 12.4, whatever its version
    }

    [Fact]
    public void The_server_s_folders_make_Jellyfin_12_4_load_the_old_leftover_and_delete_the_new_version()
    {
        var plugins = Directory.CreateTempSubdirectory("asubz-select-server").FullName;
        Folder(plugins, "0.5.14.0", "Superseded");   // the running one, superseded by the install
        Folder(plugins, "0.5.18.0", null);           // its meta.json went with a failed delete on 24 December
        Folder(plugins, "0.5.23.0", "Deleted");
        Folder(plugins, "0.6.2.1", "Active");        // just installed

        var (loaded, deleted) = Discover(plugins, jellyfin124: true);

        Assert.Equal(new Version(0, 5, 18, 0), loaded);   // what the log said on 27 December
        Assert.Equal(new[] { new Version(0, 6, 2, 1), new Version(0, 5, 23, 0), new Version(0, 5, 14, 0) }, deleted);   // in the log's order
    }

    /// <summary>The server on 27 December after 0.6.2.1 was lost: 0.5.18.0 runs, 0.5.23.0 has no manifest. A version from
    /// before the fix can't repair that, so 0.5.23.0 is given the manifest the fix writes; then installing 0.6.3.0 loads it,
    /// and a service restart before that keeps the running 0.5.18.0.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_server_s_folders_with_the_one_manifest_written_load_the_update(bool jellyfin124)
    {
        var plugins = Directory.CreateTempSubdirectory("asubz-select-now").FullName;
        Folder(plugins, "0.5.14.0", "Deleted");
        Folder(plugins, "0.5.18.0", "Active");
        var lost = Folder(plugins, "0.5.23.0", null);

        Assert.Equal(new Version(0, 5, 23, 0), Discover(plugins, jellyfin124: true).Loaded);   // as it is: the leftover would win

        File.WriteAllText(Path.Combine(lost, "meta.json"),
            $"{{\"guid\":\"{AsubzId}\",\"name\":\"Asubz\",\"version\":\"0.5.23.0\",\"targetAbi\":\"12.0.0.0\",\"status\":\"Deleted\",\"autoUpdate\":false,\"assemblies\":[]}}");
        Assert.Equal(new Version(0, 5, 18, 0), Discover(plugins, jellyfin124).Loaded);   // a restart before updating changes nothing

        File.WriteAllText(Path.Combine(plugins, "Asubz_0.5.18.0", "meta.json"),           // what installing does to the running one
            $"{{\"guid\":\"{AsubzId}\",\"name\":\"Asubz\",\"version\":\"0.5.18.0\",\"targetAbi\":\"12.4.0.0\",\"status\":\"Superseded\"}}");
        Folder(plugins, "0.6.3.0", "Active");
        var (loaded, deleted) = Discover(plugins, jellyfin124);
        Assert.Equal(new Version(0, 6, 3, 0), loaded);
        Assert.Equal(new[] { new Version(0, 5, 23, 0), new Version(0, 5, 18, 0), new Version(0, 5, 14, 0) }, deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_Asubz_tidies_a_leftover_it_cannot_delete_the_next_update_is_the_one_loaded(bool jellyfin124)
    {
        if (!OperatingSystem.IsWindows()) return;   // only Windows refuses to delete a loaded DLL
        var plugins = Directory.CreateTempSubdirectory("asubz-select-tidy").FullName;
        var lost = Folder(plugins, "0.5.23.0", null);     // meta.json removed by Jellyfin's failed delete
        var stale = Folder(plugins, "0.5.18.0", "Active"); // a manifest Jellyfin rewrote, still Active
        var broken = Folder(plugins, "0.5.20.0", null);   // a manifest Jellyfin can't read counts as none
        File.WriteAllText(Path.Combine(broken, "meta.json"), "{\"name\":\"Asubz\",");
        var own = Folder(plugins, "0.6.3.0", "Active");

        using (new FileStream(Path.Combine(lost, "Asubz.Plugin.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (new FileStream(Path.Combine(stale, "Asubz.Plugin.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (new FileStream(Path.Combine(broken, "Asubz.Plugin.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = PluginFolders.Tidy(own, new Version(0, 6, 3, 0), "win-x64", AsubzId);
            Assert.Equal((0, 3), (r.Folders, r.Marked));
            Assert.Equal(0, PluginFolders.Tidy(own, new Version(0, 6, 3, 0), "win-x64", AsubzId).Marked);   // once is enough
        }
        Folder(plugins, "0.6.4.0", "Active");   // the next update

        var (loaded, deleted) = Discover(plugins, jellyfin124);

        Assert.Equal(new Version(0, 6, 4, 0), loaded);
        Assert.Contains(new Version(0, 5, 23, 0), deleted);
        Assert.DoesNotContain(new Version(0, 6, 4, 0), deleted);
    }

    [Fact]
    public void Without_the_tidy_the_same_folders_would_lose_the_update()
    {
        var plugins = Directory.CreateTempSubdirectory("asubz-select-untidy").FullName;
        Folder(plugins, "0.5.23.0", null);
        Folder(plugins, "0.6.3.0", "Superseded");
        Folder(plugins, "0.6.4.0", "Active");

        var (loaded, deleted) = Discover(plugins, jellyfin124: true);

        Assert.Equal(new Version(0, 5, 23, 0), loaded);
        Assert.Contains(new Version(0, 6, 4, 0), deleted);
    }

    [Fact]
    public void A_marked_folder_keeps_its_manifest_when_another_file_in_it_is_still_in_use()
    {
        if (!OperatingSystem.IsWindows()) return;
        var plugins = Directory.CreateTempSubdirectory("asubz-select-partial").FullName;
        var own = Folder(plugins, "0.6.3.0", "Active");
        var old = Folder(plugins, "0.5.23.0", "Superseded");
        var native = Path.Combine(old, "runtimes", "win-x64", "native", "onnxruntime.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(native)!);
        File.WriteAllBytes(native, new byte[10]);

        using (new FileStream(native, FileMode.Open, FileAccess.Read, FileShare.Read))   // the native runtime is never unloaded
        {
            var r = PluginFolders.Tidy(own, new Version(0, 6, 3, 0), "win-x64", AsubzId);
            Assert.Equal((0, 1), (r.Folders, r.Marked));
        }
        Assert.False(File.Exists(Path.Combine(old, "Asubz.Plugin.dll")));
        var meta = Load(old);
        Assert.Equal((AsubzId, new Version(0, 5, 23, 0), -5), (meta.Id, meta.Version, meta.Status));

        Assert.Equal(1, PluginFolders.Tidy(own, new Version(0, 6, 3, 0), "win-x64", AsubzId).Folders);   // unlocked: gone
        Assert.False(Directory.Exists(old));
    }
}
