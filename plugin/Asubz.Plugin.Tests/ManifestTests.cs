using System.Security.Cryptography;
using System.Text.Json;
using Jellyfin.Extensions.Json;
using MediaBrowser.Model.Updates;
using Xunit;

/// <summary>The repository manifest must deserialize with Jellyfin's own model and options (as InstallationManager does).
/// Uses ASUBZ_MANIFEST if set (plus ASUBZ_ZIP to verify the checksum), otherwise the repo's manifest.json.</summary>
public class ManifestTests
{
    private static string? FindRepoManifest()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "manifest.json");
            if (File.Exists(f) && Directory.Exists(Path.Combine(d.FullName, "plugin"))) return f;
        }
        return null;
    }

    /// <summary>Jellyfin loads every *.dll in the plugin folder unless meta.json lists the assemblies; the native ONNX
    /// Runtime libraries under runtimes/ must never be loaded as .NET assemblies.</summary>
    [Fact]
    public void Meta_json_limits_loading_to_the_managed_assemblies()
    {
        string? meta = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && meta is null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "plugin", "Asubz.Plugin", "meta.json");
            if (File.Exists(f)) meta = f;
        }
        Assert.NotNull(meta);
        var m = JsonSerializer.Deserialize<MediaBrowser.Common.Plugins.PluginManifest>(File.ReadAllText(meta!), JsonDefaults.Options);
        Assert.Equal(Guid.Parse("6f1c2a4e-3b7d-4c55-9a0e-5d8b1e2f7a10"), m!.Id);
        Assert.Equal(PrivateDependencies(), m.Assemblies.OrderBy(x => x, StringComparer.Ordinal));
    }

    /// <summary>Every assembly the plugin needs at run time that neither .NET nor Jellyfin provides: these must ship in
    /// the zip (and so be listed), or the plugin fails inside Jellyfin while every test here passes.</summary>
    private static List<string> PrivateDependencies()
    {
        var bin = AppContext.BaseDirectory;
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var todo = new Stack<string>(new[] { "Asubz.Plugin" });
        while (todo.Count > 0)
        {
            var name = todo.Pop();
            var file = Path.Combine(bin, name + ".dll");
            if (!File.Exists(file) || !found.Add(name + ".dll")) continue;   // in the shared framework, or seen
            // Jellyfin's own assemblies and the ASP.NET Core shared framework it runs on
            if (new[] { "Jellyfin", "MediaBrowser", "Emby", "Microsoft.Extensions.", "Microsoft.AspNetCore." }
                .Any(p => name.StartsWith(p, StringComparison.Ordinal))) { found.Remove(name + ".dll"); continue; }
            using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(file));
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            foreach (var h in md.AssemblyReferences) todo.Push(md.GetString(md.GetAssemblyReference(h).Name));
        }
        return found.ToList();
    }

    [Fact]
    public void Manifest_is_valid_for_jellyfin()
    {
        var path = Environment.GetEnvironmentVariable("ASUBZ_MANIFEST") ?? FindRepoManifest();
        Assert.NotNull(path);
        var packages = JsonSerializer.Deserialize<PackageInfo[]>(File.ReadAllText(path!), JsonDefaults.Options);
        Assert.NotNull(packages);
        foreach (var p in packages!)
        {
            Assert.Equal(Guid.Parse("6f1c2a4e-3b7d-4c55-9a0e-5d8b1e2f7a10"), p.Id);
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.NotEmpty(p.Versions);
            foreach (var v in p.Versions)
            {
                Assert.True(Version.TryParse(v.Version, out _), v.Version);
                Assert.True(Version.TryParse(v.TargetAbi, out var abi) && abi <= new Version(12, 0, 0, 0), $"targetAbi {v.TargetAbi} must not exceed 12.0");
                Assert.Matches("^[0-9a-f]{32}$", v.Checksum);
                Assert.StartsWith("https://", v.SourceUrl);
                Assert.EndsWith(".zip", v.SourceUrl);
            }
        }

        var zip = Environment.GetEnvironmentVariable("ASUBZ_ZIP");
        if (zip is not null)
        {
            var md5 = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(zip))).ToLowerInvariant();
            Assert.Contains(packages!.SelectMany(p => p.Versions), v => v.Checksum == md5);
        }
    }
}
