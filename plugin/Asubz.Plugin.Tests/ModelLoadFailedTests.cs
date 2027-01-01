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

    [Fact]   // run 333: a damaged safetensors header failed each video instead of being fetched again
    public void A_damaged_cohere_download_header_counts_as_damaged_data()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-badcohere").FullName;
        try
        {
            var header = System.Text.Encoding.UTF8.GetBytes("{\"enc.w\": {\"dtype\": \"BF16\", \"data_off");   // cut short
            using (var f = File.Create(Path.Combine(dir, "model.safetensors")))
            {
                f.Write(BitConverter.GetBytes((long)header.Length));
                f.Write(header);
            }
            var e = Assert.Throws<InvalidDataException>(() => Asubz.Plugin.Local.CohereModel.Prepare(dir));
            Assert.Contains("damaged header", e.Message);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
