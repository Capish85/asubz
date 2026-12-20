using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Runs only when ASUBZ_ENGINE_URL and ASUBZ_TEST_FLAC are set (needs a live engine + GPU).</summary>
public class EngineIntegrationTests
{
    [EnvFact("ASUBZ_ENGINE_URL", "ASUBZ_TEST_FLAC")]
    public async Task Client_round_trips_a_job_through_the_real_engine()
    {
        var url = Environment.GetEnvironmentVariable("ASUBZ_ENGINE_URL");
        var flac = Environment.GetEnvironmentVariable("ASUBZ_TEST_FLAC");
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(flac)) return;

        var client = new EngineClient(new HttpClient(), url, "", NullLogger.Instance);
        Assert.True(await client.IsHealthyAsync(CancellationToken.None));
        var id = await client.SubmitAsync(flac, new[] { "sv", "es" }, CancellationToken.None);
        var st = await client.WaitAsync(id, TimeSpan.FromMinutes(10), null, CancellationToken.None);
        Assert.Equal("en", st.Language);
        foreach (var l in new[] { "en", "sv", "es" })
        {
            var srt = await client.GetSrtAsync(id, l, CancellationToken.None);
            Assert.Contains("-->", srt);
        }
        await client.DeleteAsync(id);
    }
}
