using Asubz.Plugin.Services;
using Xunit;

/// <summary>Deep-dive run 11: leftover temporary audio after an interrupted job.</summary>
public class DeepDive11Tests
{
    [Fact]
    public void Old_leftover_audio_of_ours_is_removed_and_nothing_else()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-dd11").FullName;
        var now = DateTime.UtcNow;
        string Make(string name, TimeSpan age)
        {
            var p = Path.Combine(dir, name); File.WriteAllText(p, "x"); File.SetLastWriteTimeUtc(p, now - age); return p;
        }
        var oldWav = Make($"asubz-{Guid.NewGuid():N}.wav", TimeSpan.FromDays(2));
        var oldFlac = Make($"asubz-{Guid.NewGuid():N}.flac", TimeSpan.FromHours(13));
        var running = Make($"asubz-{Guid.NewGuid():N}.wav", TimeSpan.FromMinutes(5));      // a job in progress
        var notOurs = Make("asubz-notes.wav", TimeSpan.FromDays(9));                       // someone else's name
        var otherExt = Make($"asubz-{Guid.NewGuid():N}.txt", TimeSpan.FromDays(9));
        // run 211: a video's own subtitles read out of it, and the timing check's audio, were left behind too
        var oldSrt = Make($"asubz-{Guid.NewGuid():N}.srt", TimeSpan.FromDays(1));
        var oldSup = Make($"asubz-{Guid.NewGuid():N}.sup", TimeSpan.FromDays(1));
        var oldSync = Make($"asubz-sync-{Guid.NewGuid():N}.wav", TimeSpan.FromDays(1));
        var notOursSync = Make("asubz-sync-notes.wav", TimeSpan.FromDays(9));

        Assert.Equal(5, SubtitleGenerator.CleanTempFiles(dir, TimeSpan.FromHours(12), now));
        Assert.False(File.Exists(oldWav) || File.Exists(oldFlac) || File.Exists(oldSrt) || File.Exists(oldSup) || File.Exists(oldSync));
        Assert.True(File.Exists(running)); Assert.True(File.Exists(notOurs)); Assert.True(File.Exists(otherExt)); Assert.True(File.Exists(notOursSync));
    }

    [Fact]
    public void A_missing_temp_folder_is_not_an_error() =>
        Assert.Equal(0, SubtitleGenerator.CleanTempFiles(Path.Combine(Path.GetTempPath(), "asubz-none-" + Guid.NewGuid()), TimeSpan.FromHours(12), DateTime.UtcNow));
}
