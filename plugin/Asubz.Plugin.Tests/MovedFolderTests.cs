using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

/// <summary>Run 254: after a folder was renamed, the subtitles Asubz made inside it counted as the user's.</summary>
public class MovedFolderTests
{
    [Fact]
    public void Our_subtitles_moved_with_their_folder_are_still_ours()
    {
        var lib = Directory.CreateTempSubdirectory("asubz-move").FullName;
        Directory.CreateDirectory(Path.Combine(lib, "Other"));
        File.WriteAllText(Path.Combine(lib, "Other", "x.mkv"), "x");   // the library itself is still there
        var oldDir = Directory.CreateDirectory(Path.Combine(lib, "Film")).FullName;
        var media = Path.Combine(oldDir, "Film.mkv"); File.WriteAllText(media, "video");
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = true, GenerateSpanish = false };
        var store = new GeneratedStore(Directory.CreateTempSubdirectory("asubz-move-state").FullName);
        foreach (var l in new[] { "en", "sv" })
        {
            var p = SubtitleNaming.PathFor(media, l, cfg.TagGeneratedFiles);
            File.WriteAllText(p, $"1\n00:00:01,000 --> 00:00:02,000\n{l}\n");
            store.Record(p, media, l, File.ReadAllText(p));
        }
        // a copy of the English text beside a different video is not ours
        var otherMedia = Path.Combine(lib, "Other", "x.mkv");
        File.Copy(SubtitleNaming.PathFor(media, "en", cfg.TagGeneratedFiles), SubtitleNaming.PathFor(otherMedia, "en", cfg.TagGeneratedFiles));

        var newDir = Path.Combine(lib, "Film (2020)");
        Directory.Move(oldDir, newDir);
        var moved = Path.Combine(newDir, "Film.mkv");

        Assert.Equal(0, store.CleanOrphans());
        Assert.Empty(SubtitleGenerator.Missing(new List<MediaStream>(), moved, cfg, store));
        foreach (var l in new[] { "en", "sv" })
        {
            var p = SubtitleNaming.PathFor(moved, l, cfg.TagGeneratedFiles);
            Assert.True(store.IsOurs(p), p);
            Assert.Equal(GeneratedStore.State.Current, store.Check(p, verify: true));
        }
        SubtitleGenerator.Missing(new List<MediaStream>(), otherMedia, cfg, store);
        Assert.False(store.IsOurs(SubtitleNaming.PathFor(otherMedia, "en", cfg.TagGeneratedFiles)));
    }

    /// <summary>Run 285: the page's quality line for the video moves with it (it was dropped as gone at the start of the run).</summary>
    [Fact]
    public void The_quality_line_follows_a_moved_video()
    {
        var lib = Directory.CreateTempSubdirectory("asubz-move-q").FullName;
        Directory.CreateDirectory(Path.Combine(lib, "Other"));
        File.WriteAllText(Path.Combine(lib, "Other", "x.mkv"), "x");
        var oldDir = Directory.CreateDirectory(Path.Combine(lib, "Film")).FullName;
        var media = Path.Combine(oldDir, "Film.mkv"); File.WriteAllText(media, "video");
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false };
        var state = Directory.CreateTempSubdirectory("asubz-move-q-state").FullName;
        var quality = new QualityStore(state);
        var store = new GeneratedStore(state) { Adopted = (was, now) => quality.Moved(was, now) };
        var p = SubtitleNaming.PathFor(media, "en", cfg.TagGeneratedFiles);
        File.WriteAllText(p, "1\n00:00:01,000 --> 00:00:02,000\nHello.\n");
        store.Record(p, media, "en", File.ReadAllText(p));
        quality.Set(media, new QualityStore.Entry { Name = "Film (2020)", Source = "transcribed", Words = 900, UnsureShare = 0.05 });

        var newDir = Path.Combine(lib, "Film (2020)");
        Directory.Move(oldDir, newDir);
        var moved = Path.Combine(newDir, "Film.mkv");

        Assert.Equal(1, quality.ForgetGone());   // as the task does first
        Assert.Equal(0, store.CleanOrphans());
        // run 287: recognised in a later session (Jellyfin restarted)
        quality = new QualityStore(state);
        store = new GeneratedStore(state) { Adopted = (was, now) => quality.Moved(was, now) };
        Assert.Empty(SubtitleGenerator.Missing(new List<MediaStream>(), moved, cfg, store));
        var lines = quality.Snapshot();
        Assert.False(lines.ContainsKey(media));
        Assert.Equal(900, lines[moved].Words);
        Assert.Equal(900, new QualityStore(state).Snapshot()[moved].Words);   // saved
        Assert.Null(lines[moved].GoneUtc);
        // a line nobody comes back for goes after 30 days
        quality.Set(Path.Combine(lib, "Other", "gone.mkv"), new QualityStore.Entry { Name = "Gone", Words = 5 });
        quality.ForgetGone(DateTime.UtcNow);
        Assert.Contains("gone.mkv", File.ReadAllText(Path.Combine(state, "quality-gone.json")));
        quality.ForgetGone(DateTime.UtcNow.AddDays(31));
        Assert.DoesNotContain("gone.mkv", File.ReadAllText(Path.Combine(state, "quality-gone.json")));
    }

    /// <summary>Run 286: a move seen by one run (the new folder not yet in the library, or the run stopped before it) is
    /// still recognised after a restart, for 30 days.</summary>
    [Fact]
    public void A_move_is_still_recognised_after_a_restart()
    {
        var lib = Directory.CreateTempSubdirectory("asubz-move-r").FullName;
        Directory.CreateDirectory(Path.Combine(lib, "Other"));
        File.WriteAllText(Path.Combine(lib, "Other", "x.mkv"), "x");
        var oldDir = Directory.CreateDirectory(Path.Combine(lib, "Film")).FullName;
        var media = Path.Combine(oldDir, "Film.mkv"); File.WriteAllText(media, "video");
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false };
        var state = Directory.CreateTempSubdirectory("asubz-move-r-state").FullName;
        var first = new GeneratedStore(state);
        var p = SubtitleNaming.PathFor(media, "en", cfg.TagGeneratedFiles);
        File.WriteAllText(p, "1\n00:00:01,000 --> 00:00:02,000\nHello.\n");
        first.Record(p, media, "en", File.ReadAllText(p));
        var newDir = Path.Combine(lib, "Film (2020)");
        Directory.Move(oldDir, newDir);
        var moved = Path.Combine(newDir, "Film.mkv");
        Assert.Equal(0, first.CleanOrphans());   // the run sees the old one gone; the new folder isn't listed yet

        var later = new GeneratedStore(state);   // Jellyfin restarted, next night
        Assert.Equal(0, later.CleanOrphans());
        Assert.Empty(SubtitleGenerator.Missing(new List<MediaStream>(), moved, cfg, later));
        Assert.True(later.IsOurs(SubtitleNaming.PathFor(moved, "en", cfg.TagGeneratedFiles)));

        // a move nobody comes back to is forgotten after 30 days
        var media2 = Path.Combine(lib, "Other", "Gone.mkv"); File.WriteAllText(media2, "v2");
        var p2 = SubtitleNaming.PathFor(media2, "en", cfg.TagGeneratedFiles);
        File.WriteAllText(p2, "1\n00:00:01,000 --> 00:00:02,000\nBye.\n");
        later.Record(p2, media2, "en", File.ReadAllText(p2));
        var keep = File.ReadAllBytes(p2); var mt = File.GetLastWriteTimeUtc(media2); File.Delete(p2); File.Delete(media2);
        later.CleanOrphans(DateTime.UtcNow);
        new GeneratedStore(state).CleanOrphans(DateTime.UtcNow.AddDays(31));
        File.WriteAllText(media2, "v2"); File.SetLastWriteTimeUtc(media2, mt); File.WriteAllBytes(p2, keep);   // as it was
        var after = new GeneratedStore(state);
        SubtitleGenerator.Missing(new List<MediaStream>(), media2, cfg, after);
        Assert.False(after.IsOurs(p2));
    }
}


