using Asubz.Plugin;
using Xunit;

/// <summary>The server's plugins folder after a few updates: 0.5.2.0 without meta.json, 0.5.3.0 marked Deleted, both
/// left behind because Windows wouldn't let Jellyfin delete them, next to a 127 MB running version.</summary>
public class PluginFoldersTests
{
    private static void File_(string path, int bytes = 10) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[bytes]); }

    private static void Meta(string dir, string name, string status) =>
        File.WriteAllText(Path.Combine(dir, "meta.json"), $"{{\"name\":\"{name}\",\"version\":\"x\",\"status\":\"{status}\"}}");

    [Fact]
    public void Other_platforms_and_abandoned_old_versions_are_removed()
    {
        var plugins = Directory.CreateTempSubdirectory("asubz-plugins").FullName;
        var own = Path.Combine(plugins, "Asubz_0.5.8.0");
        foreach (var rid in new[] { "win-x64", "linux-x64", "linux-arm64", "osx-arm64" })
            File_(Path.Combine(own, "runtimes", rid, "native", "lib.native"), 1000);
        File_(Path.Combine(own, "Asubz.Plugin.dll"));
        var gone1 = Path.Combine(plugins, "Asubz_0.5.2.0"); File_(Path.Combine(gone1, "Asubz.Plugin.dll"));       // no meta.json
        var gone2 = Path.Combine(plugins, "Asubz_0.5.3.0"); File_(Path.Combine(gone2, "x.native")); Meta(gone2, "Asubz", "Deleted");
        var active = Path.Combine(plugins, "Asubz_0.5.1.0"); File_(Path.Combine(active, "a.dll")); Meta(active, "Asubz", "Active");
        var newer = Path.Combine(plugins, "Asubz_0.6.0.0"); File_(Path.Combine(newer, "a.dll"));
        var other = Path.Combine(plugins, "Jellyfink_1.23.1.0"); File_(Path.Combine(other, "a.dll"));
        var data = Path.Combine(plugins, "Asubz.Plugin"); File_(Path.Combine(data, "models", "encoder-model.int8.onnx"));   // the data folder
        var renamed = Path.Combine(plugins, "Asubz_0.5.0.0"); File_(Path.Combine(renamed, "a.dll")); Meta(renamed, "Something else", "Deleted");

        var r = PluginFolders.Tidy(own, new Version(0, 5, 8, 0), "win-x64");

        Assert.Equal(3, r.Runtimes);
        Assert.Equal(3, r.Folders);
        Assert.True(r.Bytes >= 3000);
        Assert.True(File.Exists(Path.Combine(own, "runtimes", "win-x64", "native", "lib.native")));
        Assert.Equal(new[] { "win-x64" }, Directory.GetDirectories(Path.Combine(own, "runtimes")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(gone1) || Directory.Exists(gone2) || Directory.Exists(active));   // an older Active one too (run 38)
        Assert.True(Directory.Exists(newer) && Directory.Exists(other) && Directory.Exists(renamed));
        Assert.True(File.Exists(Path.Combine(data, "models", "encoder-model.int8.onnx")));   // models, generated.json: never touched
    }

    [Fact]
    public void A_build_folder_or_a_missing_own_runtime_is_left_alone()
    {
        var bin = Directory.CreateTempSubdirectory("asubz-bin").FullName;   // not Asubz_<version>
        foreach (var rid in new[] { "win-x64", "linux-x64" }) File_(Path.Combine(bin, "runtimes", rid, "native", "lib"));
        Assert.Equal(new PluginFolders.Result(0, 0, 0), PluginFolders.Tidy(bin, new Version(0, 5, 8, 0), "win-x64"));
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(bin, "runtimes")).Length);

        var plugins = Directory.CreateTempSubdirectory("asubz-plugins").FullName;
        var own = Path.Combine(plugins, "Asubz_0.5.8.0");
        File_(Path.Combine(own, "runtimes", "linux-x64", "native", "lib"));   // no runtime for this machine: keep everything
        Assert.Equal(0, PluginFolders.Tidy(own, new Version(0, 5, 8, 0), "win-x64").Runtimes);
        Assert.True(Directory.Exists(Path.Combine(own, "runtimes", "linux-x64")));
    }

    [Fact]
    public void A_loaded_old_version_is_left_whole_so_Jellyfin_never_sees_a_DLL_without_its_manifest()
    {
        if (!OperatingSystem.IsWindows()) return;   // only Windows refuses to delete a loaded DLL
        var plugins = Directory.CreateTempSubdirectory("asubz-plugins-locked").FullName;
        var own = Path.Combine(plugins, "Asubz_0.5.13.0"); File_(Path.Combine(own, "Asubz.Plugin.dll"));
        var old = Path.Combine(plugins, "Asubz_0.5.10.0");
        File_(Path.Combine(old, "Asubz.Plugin.dll")); File_(Path.Combine(old, "runtimes", "win-x64", "native", "lib.native"));
        Meta(old, "Asubz", "Superseded");

        using (new FileStream(Path.Combine(old, "Asubz.Plugin.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(0, PluginFolders.Tidy(own, new Version(0, 5, 13, 0), "win-x64").Folders);
        Assert.True(File.Exists(Path.Combine(old, "meta.json")));
        Assert.True(File.Exists(Path.Combine(old, "runtimes", "win-x64", "native", "lib.native")));

        Assert.Equal(1, PluginFolders.Tidy(own, new Version(0, 5, 13, 0), "win-x64").Folders);   // the next start, unlocked
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void A_newer_Asubz_that_Jellyfin_did_not_load_is_reported_and_left_alone()
    {
        var plugins = Directory.CreateTempSubdirectory("asubz-plugins-newer").FullName;
        var own = Path.Combine(plugins, "Asubz_0.5.15.0"); File_(Path.Combine(own, "Asubz.Plugin.dll"));
        var skipped = Path.Combine(plugins, "Asubz_0.5.16.0"); File_(Path.Combine(skipped, "Asubz.Plugin.dll")); Meta(skipped, "Asubz", "Malfunctioned");
        var removed = Path.Combine(plugins, "Asubz_0.5.17.0"); File_(Path.Combine(removed, "Asubz.Plugin.dll")); Meta(removed, "Asubz", "Deleted");
        var empty = Path.Combine(plugins, "Asubz_0.5.18.0"); File_(Path.Combine(empty, "meta.json"));   // no DLL: not a version

        var r = PluginFolders.Tidy(own, new Version(0, 5, 15, 0), "win-x64");

        Assert.Equal("0.5.16.0 (Malfunctioned)", r.Newer);
        Assert.True(Directory.Exists(skipped) && Directory.Exists(removed) && Directory.Exists(empty));   // never deletes newer ones
        Assert.Null(PluginFolders.Tidy(skipped, new Version(0, 5, 16, 0), "win-x64").Newer);              // the newest itself: nothing to report
    }
}
