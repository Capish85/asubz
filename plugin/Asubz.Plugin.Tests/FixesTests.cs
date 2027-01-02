using System.Diagnostics;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Audio must stay on the file's timeline, or every subtitle after a delay/gap is early. Needs ffmpeg on PATH.</summary>
public class AudioTimelineTests
{
    /// <summary>False when ffmpeg is not installed: the test then does nothing. CI sets ASUBZ_REQUIRE_FFMPEG=1 so a
    /// missing ffmpeg fails loudly instead of silently skipping the timing and clipping tests.</summary>
    internal static bool HaveFfmpeg()
    {
        bool ok;
        try { using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-version") { RedirectStandardOutput = true, UseShellExecute = false }); p!.WaitForExit(); ok = p.ExitCode == 0; }
        catch (Exception) { ok = false; }
        if (!ok && Environment.GetEnvironmentVariable("ASUBZ_REQUIRE_FFMPEG") == "1")
            throw new InvalidOperationException("ffmpeg is required (ASUBZ_REQUIRE_FFMPEG=1) but was not found");
        return ok;
    }

    private static void Ff(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!; var err = p.StandardError.ReadToEnd(); p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }

    private static async Task<short[]> Extract(string dir, string file, int stream)
    {
        var wav = Path.Combine(dir, file + ".wav");
        await new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(Path.Combine(dir, file), stream, 1, wav, CancellationToken.None);
        return Asubz.Plugin.Local.Wav.ReadMono16k(wav);
    }

    private static double FirstLoud(short[] pcm, double from = 0) =>
        Enumerable.Range((int)(from * 16000), pcm.Length - (int)(from * 16000)).First(i => Math.Abs((int)pcm[i]) > 3000) / 16000.0;

    [FfmpegFact]
    public async Task Audio_that_starts_after_the_video_keeps_its_delay()
    {
        if (!HaveFfmpeg()) return;
        var dir = Directory.CreateTempSubdirectory("asubz-delay").FullName;
        Ff(dir, "-f", "lavfi", "-i", "sine=f=1000:d=1", "beep.wav");
        Ff(dir, "-f", "lavfi", "-i", "testsrc=d=8:r=25", "-itsoffset", "2.5", "-i", "beep.wav", "-map", "0:v", "-map", "1:a", "-c:v", "mpeg4", "-c:a", "aac", "delayed.mkv");
        Assert.InRange(FirstLoud(await Extract(dir, "delayed.mkv", 1)), 2.45, 2.56);   // was 0.00 before the fix
    }

    [FfmpegFact]
    public async Task A_gap_in_the_audio_is_filled_not_squeezed_out()
    {
        if (!HaveFfmpeg()) return;
        var dir = Directory.CreateTempSubdirectory("asubz-gap").FullName;
        Ff(dir, "-f", "lavfi", "-i", "sine=f=500:d=2", "-c:a", "aac", "p1.ts");
        Ff(dir, "-f", "lavfi", "-i", "sine=f=1500:d=1", "-output_ts_offset", "5", "-c:a", "aac", "p2.ts");
        Ff(dir, "-i", "concat:p1.ts|p2.ts", "-c", "copy", "gap.ts");
        var pcm = await Extract(dir, "gap.ts", 0);
        Assert.InRange(pcm.Length / 16000.0, 5.8, 6.3);              // was 3.1 s before the fix
        Assert.InRange(FirstLoud(pcm, 2.5), 4.9, 5.2);              // the second tone stays at 5 s
    }
}

public class CandidateTests
{
    [Theory]
    [InlineData("Film.strm", false)] [InlineData("Film.iso", false)] [InlineData("Film.mkv", true)] [InlineData("Film.MP4", true)]
    public void Links_and_disc_images_are_skipped(string name, bool expected)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var path = Path.Combine(dir, name); File.WriteAllText(path, "http://example.invalid/stream");
        Assert.Equal(expected, SubtitleGenerator.IsCandidate(new Movie { Path = path }));
    }

    [Fact]
    public void Shortcut_items_are_skipped()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "Film.mkv"); File.WriteAllText(path, "x");
        Assert.False(SubtitleGenerator.IsCandidate(new Movie { Path = path, IsShortcut = true }));
    }
}

public class GeneratedStoreTests
{
    private static (string Dir, string Media, string Sub, GeneratedStore Store) Setup()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-gen").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "release 1");
        var sub = Path.Combine(dir, "Film.en.asubz.srt"); File.WriteAllText(sub, "SRT");
        var store = new GeneratedStore(Path.Combine(dir, "data"));
        store.Record(sub, media, "en", "SRT");
        return (dir, media, sub, store);
    }

    private static readonly PluginConfiguration Cfg = new() { GenerateSwedish = false, GenerateSpanish = false };

    [Fact]
    public void Replaced_video_makes_our_subtitle_stale_and_it_is_regenerated()
    {
        var (_, media, sub, store) = Setup();
        Assert.Equal(GeneratedStore.State.Current, store.Check(sub));
        Assert.Empty(SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, Cfg, store));
        File.WriteAllText(media, "release 2, a different cut"); File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(GeneratedStore.State.Stale, store.Check(sub));
        // Jellyfin still lists our old file as an English stream: it must not count
        var stream = new MediaStream { Type = MediaStreamType.Subtitle, Language = "eng", IsExternal = true, Path = sub };
        Assert.Equal(new[] { "en" }, SubtitleGenerator.Missing(new[] { stream }, media, Cfg, store));
        Assert.True(store.RemoveStale(sub));
        Assert.False(File.Exists(sub));
    }

    [Fact]
    public void A_subtitle_the_user_deleted_is_not_regenerated_until_allowed()
    {
        var (_, media, sub, store) = Setup();
        File.Delete(sub);
        Assert.Equal(GeneratedStore.State.Deleted, store.Check(sub));
        Assert.Empty(SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, Cfg, store));
        Assert.Equal(1, store.ForgetDeleted());
        Assert.Equal(new[] { "en" }, SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, Cfg, store));
    }

    [Fact]
    public void An_edited_subtitle_is_never_touched()
    {
        var (_, media, sub, store) = Setup();
        File.WriteAllText(sub, "SRT fixed by hand");
        File.WriteAllText(media, "release 2"); File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(GeneratedStore.State.Edited, store.Check(sub));
        Assert.False(store.RemoveStale(sub));
        Assert.True(File.Exists(sub));
        Assert.Empty(SubtitleGenerator.Missing(Array.Empty<MediaStream>(), media, Cfg, store));
    }

    [Fact]
    public void Subtitles_of_a_removed_video_are_cleaned_up()
    {
        var (dir, media, sub, store) = Setup();
        var other = Path.Combine(dir, "Other.en.srt"); File.WriteAllText(other, "theirs");
        File.Delete(media);
        Assert.Equal(1, store.CleanOrphans());
        Assert.False(File.Exists(sub));
        Assert.True(File.Exists(other));
        Assert.Empty(store.Snapshot());
        Assert.Empty(new GeneratedStore(Path.Combine(dir, "data")).Snapshot());   // persisted
    }
}

[Collection("Plugin.Instance")]
public class ReadOnlyFolderTests
{
    [Fact]
    public async Task Read_only_media_folder_falls_back_to_the_metadata_folder()
    {
        var root = Directory.CreateTempSubdirectory("asubz-ro").FullName;
        var mediaDir = Directory.CreateDirectory(Path.Combine(root, "media")).FullName;
        var meta = Path.Combine(root, "metadata");
        var media = Path.Combine(mediaDir, "Film.mkv"); File.WriteAllText(media, "x");

        var paths = new Mock<MediaBrowser.Controller.IServerApplicationPaths>();
        paths.SetupGet(p => p.InternalMetadataPath).Returns(meta);
        var cm = new Mock<IServerConfigurationManager>(); cm.SetupGet(c => c.ApplicationPaths).Returns(paths.Object);
        var old = BaseItem.ConfigurationManager;
        BaseItem.ConfigurationManager = cm.Object;
        Video.RecordingsManager ??= new Mock<MediaBrowser.Controller.LiveTv.IRecordingsManager>().Object;   // set by Jellyfin
        PluginWiringTests.EnsurePlugin(new PluginConfiguration());
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        Assert.Null(Record.Exception(() => item.GetInternalMetadataPath()));
        var undo = MakeReadOnly(mediaDir);
        try
        {
            var dest = await gen.WriteSubtitleAsync(item, "en", "1\n00:00:00,000 --> 00:00:01,000\nHi\n", new PluginConfiguration(), CancellationToken.None);
            Assert.NotNull(dest);
            Assert.StartsWith(meta, dest);
            Assert.Equal(GeneratedStore.State.Current, gen.Generated.Check(dest!));
            Assert.DoesNotContain("en", gen.Missing(item, new PluginConfiguration()));
        }
        finally { undo(); BaseItem.ConfigurationManager = old; }
    }

    private static Action MakeReadOnly(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            var di = new DirectoryInfo(dir);
            var acl = di.GetAccessControl();
            var deny = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.CreateFiles | FileSystemRights.WriteData, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
            acl.AddAccessRule(deny); di.SetAccessControl(acl);
            return () => { var a = di.GetAccessControl(); a.RemoveAccessRule(deny); di.SetAccessControl(a); };
        }
        var mode = File.GetUnixFileMode(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return () => File.SetUnixFileMode(dir, mode);
    }
}

public class AutoProcessorBurstTests
{
    [Fact]
    public void A_whole_new_library_is_left_for_the_scheduled_task()
    {
        var ap = new AutoProcessor(new Mock<ILibraryManager>().Object, null!, null!, null!, NullLogger<AutoProcessor>.Instance);
        var t = DateTime.UtcNow;
        Assert.All(Enumerable.Range(0, AutoProcessor.BurstLimit), i => Assert.True(ap.AcceptBurst(t.AddSeconds(i))));
        Assert.False(ap.AcceptBurst(t.AddSeconds(30)));
        Assert.True(ap.AcceptBurst(t + AutoProcessor.BurstWindow + TimeSpan.FromMinutes(31)));   // quiet again later
    }
}

public class VersionTests
{
    [Fact]
    public void Every_version_of_a_movie_is_processed()
    {
        var alt = new Movie { Id = Guid.NewGuid(), Path = "/m/Film - 4K.mkv" };
        var linked = new Movie { Id = Guid.NewGuid(), Path = "/elsewhere/Film.mkv" };
        var main = new Movie { Id = Guid.NewGuid(), Path = "/m/Film - 1080p.mkv", LocalAlternateVersions = new[] { alt.Path },
            LinkedAlternateVersions = new[] { new LinkedChild { ItemId = linked.Id } } };
        var lib = new Mock<ILibraryManager>();
        lib.Setup(l => l.FindByPath(alt.Path, false)).Returns(alt);
        lib.Setup(l => l.GetItemById(linked.Id)).Returns(linked);
        Assert.Equal(new[] { main.Id, alt.Id, linked.Id }, ItemRefresher.WithVersions(main, lib.Object).Select(i => i.Id));
    }

    [Fact]   // run 324: a refresh Jellyfin refused counted the video, its subtitles written, as failed
    public void A_refresh_jellyfin_refuses_does_not_throw()
    {
        var providers = new Mock<MediaBrowser.Controller.Providers.IProviderManager>();
        providers.Setup(p => p.QueueRefresh(It.IsAny<Guid>(), It.IsAny<MediaBrowser.Controller.Providers.MetadataRefreshOptions>(),
            It.IsAny<MediaBrowser.Controller.Providers.RefreshPriority>())).Throws(new InvalidOperationException("shutting down"));
        var r = new ItemRefresher(providers.Object, new Mock<MediaBrowser.Model.IO.IFileSystem>().Object);
        var film = new Movie { Id = Guid.NewGuid(), Path = "/m/Film.mkv" };
        r.Refresh(film);
        r.ReadAgain(film);
        providers.Verify(p => p.QueueRefresh(film.Id, It.IsAny<MediaBrowser.Controller.Providers.MetadataRefreshOptions>(),
            It.IsAny<MediaBrowser.Controller.Providers.RefreshPriority>()), Times.Exactly(2));
    }

    [Fact]   // run 322: one lookup that threw ended the nightly run before its first video
    public void A_version_that_cannot_be_looked_up_is_left_out()
    {
        var linked = new Movie { Id = Guid.NewGuid(), Path = "/elsewhere/Film.mkv" };
        var main = new Movie { Id = Guid.NewGuid(), Path = "/m/Film - 1080p.mkv", LocalAlternateVersions = new[] { "/m/Film - 4K.mkv" },
            LinkedAlternateVersions = new[] { new LinkedChild { ItemId = linked.Id } } };
        var lib = new Mock<ILibraryManager>();
        lib.Setup(l => l.FindByPath("/m/Film - 4K.mkv", false)).Throws(new InvalidOperationException("database is locked"));
        lib.Setup(l => l.GetItemById(linked.Id)).Returns(linked);
        Assert.Equal(new[] { main.Id, linked.Id }, ItemRefresher.WithVersions(main, lib.Object).Select(i => i.Id));
    }
}

public class RemoteEngineConfigTests
{
    [Theory]
    [InlineData("http://192.168.1.20:8765", true)] [InlineData("https://engine.local", true)]
    [InlineData("192.168.1.20:8765", false)] [InlineData("", false)] [InlineData("ftp://x", false)] [InlineData("http//x", false)]
    public void Engine_url_is_checked(string url, bool ok)
    {
        Assert.Equal(ok, EngineClient.UrlProblem(url) is null);
        if (!ok) Assert.Throws<EngineUnavailableException>(() => new EngineClient(new HttpClient(), url, "", NullLogger.Instance));
    }

    private sealed class Hang : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_hung_engine_fails_status_checks_in_seconds_not_half_an_hour()
    {
        var c = new EngineClient(new HttpClient(new Hang()), "http://engine:8765", "", NullLogger.Instance) { ShortTimeout = TimeSpan.FromMilliseconds(300) };
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<EngineUnavailableException>(() => c.GetStatusAsync("x", CancellationToken.None));
        var (ok, problem) = await c.CheckAsync(CancellationToken.None);
        Assert.False(ok); Assert.Contains("no answer", problem);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }
}

public class MemoryTests
{
    [Fact]
    public void Free_memory_is_known_and_the_estimate_grows_with_the_audio()
    {
        Assert.NotNull(SubtitleGenerator.FreeMemoryBytes());
        Assert.True(SubtitleGenerator.SpeechMemoryNeeded(16000L * 7200) > SubtitleGenerator.SpeechMemoryNeeded(0));
    }
}

public class StoreBackupTests
{
    [Theory]
    [InlineData("{ \"broken")]
    [InlineData("")]                 // what a power cut can leave
    public void A_damaged_list_of_generated_files_falls_back_to_the_previous_save(string damage)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-bak").FullName;
        try
        {
            var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "video");
            var a = Path.Combine(dir, "Film.sv.srt"); File.WriteAllText(a, "1\n00:00:01,000 --> 00:00:02,000\nHej.\n");
            var b = Path.Combine(dir, "Film.es.srt"); File.WriteAllText(b, "1\n00:00:01,000 --> 00:00:02,000\nHola.\n");
            var store = new Asubz.Plugin.Services.GeneratedStore(dir);
            store.Record(a, media, "sv", File.ReadAllText(a));
            store.Record(b, media, "es", File.ReadAllText(b));   // the save before this one is kept as .bak
            File.WriteAllText(Path.Combine(dir, "generated.json"), damage);
            var again = new Asubz.Plugin.Services.GeneratedStore(dir);
            Assert.True(again.IsOurs(a));    // from the backup
            Assert.True(File.Exists(Path.Combine(dir, "generated.json.bad")) || damage.Length == 0);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Without_a_backup_a_damaged_list_starts_over()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-bak").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "generated.json"), "{ \"broken");
            Assert.False(new Asubz.Plugin.Services.GeneratedStore(dir).IsOurs(Path.Combine(dir, "x.srt")));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class StaleListingTests
{
    [Fact]
    public void A_listed_subtitle_file_that_was_deleted_does_not_count_as_present()
    {
        // run 192: "Make again" and the check task delete our file and then ask what is missing before Jellyfin has
        // refreshed the video, so its listing still shows the deleted file and nothing was made again
        var dir = Directory.CreateTempSubdirectory("asubz-stale").FullName;
        try
        {
            var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "video");
            var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false };
            // since 2 Jan 2027 only files at Asubz's own path count, whatever Jellyfin lists
            var gone = new MediaBrowser.Model.Entities.MediaStream { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, IsExternal = true,
                Language = "swe", Path = Path.Combine(dir, "Film.sv.asubz.srt") };
            Assert.Equal(new[] { "sv" }, Asubz.Plugin.Services.SubtitleGenerator.Missing(new[] { gone }, media, cfg));
            File.WriteAllText(gone.Path, "1\n00:00:01,000 --> 00:00:02,000\nHej.\n");
            Assert.Empty(Asubz.Plugin.Services.SubtitleGenerator.Missing(new[] { gone }, media, cfg));   // there: present
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class DeletedAskedForTests
{
    [Fact]
    public void A_deleted_subtitle_is_missing_when_asked_for_by_hand_and_its_mark_lifts_for_that_language_only()
    {
        // run 195: Jellyfin's subtitle search offered nothing for a language whose subtitle of ours the user had deleted
        var dir = Directory.CreateTempSubdirectory("asubz-asked").FullName;
        try
        {
            var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "video");
            var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = true };
            var store = new Asubz.Plugin.Services.GeneratedStore(dir);
            const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n";
            foreach (var l in new[] { "sv", "es" })
            {
                var p = Asubz.Plugin.Services.SubtitleNaming.PathFor(media, l, cfg.TagGeneratedFiles);
                File.WriteAllText(p, Srt); store.Record(p, media, l, Srt); File.Delete(p);   // both deleted by the user
            }
            var none = Array.Empty<MediaBrowser.Model.Entities.MediaStream>();
            Assert.Empty(Asubz.Plugin.Services.SubtitleGenerator.Missing(none, media, cfg, store));
            Assert.Equal(new[] { "sv", "es" }, Asubz.Plugin.Services.SubtitleGenerator.Missing(none, media, cfg, store, deletedCounts: false));

            Assert.Equal(1, store.ForgetDeleted(media, "sv"));
            Assert.Equal(new[] { "sv" }, Asubz.Plugin.Services.SubtitleGenerator.Missing(none, media, cfg, store));   // Spanish stays deleted
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_offer_id_carries_the_language()
    {
        var id = Guid.NewGuid();
        var o = Asubz.Plugin.Providers.AsubzSubtitleProvider.Offer(false, "sv", id, new[] { "sv" }, "swe", false);
        Assert.Equal(id.ToString("N") + "-sv", Assert.Single(o).Id);
    }
}

public class LogBackupLimitTests
{
    [Fact]
    public void Lowering_the_number_of_log_backups_removes_the_extra_ones_at_the_next_roll()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-logroll").FullName;
        try
        {
            var log = new Asubz.Plugin.Logging.AsubzLog(dir);
            var file = Path.Combine(dir, Asubz.Plugin.Logging.AsubzLog.FileName);
            for (var i = 1; i <= 5; i++) File.WriteAllText(file + "." + i, "old");   // kept with 5 backups
            File.WriteAllText(file, new string('x', 1024 * 1024 + 10));             // over 1 MB
            log.Configure(1, 2);
            log.Info("roll now");
            Assert.True(File.Exists(file + ".1"));
            Assert.True(File.Exists(file + ".2"));
            Assert.False(File.Exists(file + ".3"));
            Assert.False(File.Exists(file + ".5"));
            Assert.Contains("roll now", File.ReadAllText(file));
        }
        finally { Directory.Delete(dir, true); }
    }
}

[Collection("Plugin.Instance")]
public class NotifyTestBodyTests
{
    [Fact]
    public async Task The_test_webhook_address_is_taken_from_the_body()
    {
        // run 197: the page now sends it in the body (Jellyfin logs slow requests' URLs with their query)
        PluginWiringTests.EnsurePlugin(new Asubz.Plugin.Configuration.PluginConfiguration());
        var http = new Moq.Mock<IHttpClientFactory>();
        var gen = new Asubz.Plugin.Services.SubtitleGenerator(new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
            new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Asubz.Plugin.Services.SubtitleGenerator>.Instance);
        var c = new Asubz.Plugin.Api.AsubzController(gen, null!, null!);
        var r = await c.NotifyTest(null, new Asubz.Plugin.Api.AsubzController.NotifyTestBody("not an address"));
        var bad = Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(r);
        Assert.Contains("webhook address", bad.Value!.ToString());
        Assert.Contains("not an address", bad.Value!.ToString());   // the body's value was the one checked
    }
}

public class AdminOnlyApiTests
{
    [Fact]
    public void Every_asubz_endpoint_needs_an_administrator()
    {
        // run 198: the log, Make again, clearing failures: none of it for ordinary users or anonymous callers
        var t = typeof(Asubz.Plugin.Api.AsubzController);
        var auth = t.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
        Assert.Equal(MediaBrowser.Common.Api.Policies.RequiresElevation, auth.Policy);
        var open = t.GetMethods().Where(m => m.GetCustomAttributes(true).Any(a =>
            a is Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute
            || (a is Microsoft.AspNetCore.Authorization.AuthorizeAttribute x && x.Policy != MediaBrowser.Common.Api.Policies.RequiresElevation)))
            .Select(m => m.Name).ToList();
        Assert.Empty(open);
    }
}
