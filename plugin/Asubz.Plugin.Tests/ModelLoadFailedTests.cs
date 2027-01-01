using Asubz.Plugin.Services;
using Xunit;

public class ModelLoadFailedTests
{
    [Fact]   // run 332: a damaged config.json or vocab.json failed each video instead of stopping the run
    public void A_damaged_json_file_of_a_translation_model_counts_as_a_model_that_will_not_load()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-badmodel").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "config.json"), "{\"eos_token_id\": 0, \"pad_tok");   // cut short
            var e = Assert.ThrowsAny<Exception>(() => new Asubz.Plugin.Local.OpusMt(dir, 1));
            Assert.True(SubtitleGenerator.ModelLoadFailed(e), e.GetType().Name);
            File.WriteAllText(Path.Combine(dir, "config.json"), "{}");   // a field missing
            var missing = Assert.ThrowsAny<Exception>(() => new Asubz.Plugin.Local.OpusMt(dir, 1));
            Assert.True(SubtitleGenerator.ModelLoadFailed(missing), missing.GetType().Name);
        }
        finally { Directory.Delete(dir, true); }
        Assert.False(SubtitleGenerator.ModelLoadFailed(new IOException("the share went away")));   // not the model's files
    }
}
