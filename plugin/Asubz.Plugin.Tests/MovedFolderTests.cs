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
        Assert.Empty(SubtitleGenerator.Missing(new List<MediaStream>(), moved, cfg, store));
        var lines = quality.Snapshot();
        Assert.False(lines.ContainsKey(media));
        Assert.Equal(900, lines[moved].Words);
        Assert.Equal(900, new QualityStore(state).Snapshot()[moved].Words);   // saved
    }
}

