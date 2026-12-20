using System.Runtime.InteropServices;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
using Xunit;

/// <summary>How the release zip is laid out and how the plugin presents itself in Jellyfin's dashboard.</summary>
[Collection("Plugin.Instance")]
public class PackagingTests
{
    private static string BuiltNative()
    {
        var p = NativeLoader.NativePath();
        Assert.NotNull(p);
        return p!;
    }

    /// <summary>The release zip ships the native library as &lt;lib&gt;.native so Jellyfin's *.dll scan (used whenever
    /// meta.json's assemblies list is lost) never sees it; it must still be found first and load from that name.</summary>
    [Fact]
    public void Native_library_loads_under_its_packaged_name()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-pkg").FullName;
        try
        {
            var native = Path.Combine(dir, "runtimes", NativeLoader.Rid(), "native");
            Directory.CreateDirectory(native);
            var plain = Path.Combine(native, Path.GetFileName(BuiltNative()));
            File.Copy(BuiltNative(), plain);
            Assert.Equal(plain, NativeLoader.NativePath(dir));                      // a dotnet build output

            File.Copy(plain, plain + NativeLoader.PackagedSuffix);
            Assert.Equal(plain + NativeLoader.PackagedSuffix, NativeLoader.NativePath(dir));   // the release layout wins
            File.Delete(plain);
            Assert.Equal(plain + NativeLoader.PackagedSuffix, NativeLoader.NativePath(dir));

            Assert.True(NativeLibrary.TryLoad(plain + NativeLoader.PackagedSuffix, out var h), "the OS loader must accept the .native name");
            Assert.NotEqual(IntPtr.Zero, NativeLibrary.GetExport(h, "OrtGetApiBase"));
            Assert.DoesNotContain(Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories), _ => true);   // Jellyfin's scan
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }   // Windows keeps the loaded copy locked
        }
    }

    [Fact]
    public void Test_temp_files_go_to_the_run_folder()
    {
        Assert.StartsWith(TestTemp.RunFolder, Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        var d = Directory.CreateTempSubdirectory("asubz-x");
        Assert.StartsWith(TestTemp.RunFolder, d.FullName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_page_is_listed_in_the_dashboard_menu()
    {
        var page = Assert.Single(PluginWiringTests.EnsurePlugin(new PluginConfiguration()).GetPages());
        Assert.True(page.EnableInMainMenu);
        Assert.Equal("Asubz", page.DisplayName);
        Assert.False(string.IsNullOrEmpty(page.MenuIcon));
    }
}
