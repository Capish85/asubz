using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 262: a video too long for the free memory stopped every run at the same place, and memory running out
/// counted against the video.</summary>
public class MemoryShortTests
{
    private const long MB = 1024 * 1024;

    [Fact]
    public void A_long_video_waits_and_a_server_short_of_memory_stops_the_run()
    {
        var tenHours = 10L * 3600 * 16000;
        Assert.Null(SubtitleGenerator.MemoryShort(8000 * MB, 3600L * 16000, cohere: false));
        Assert.IsType<ItemNotReadyException>(SubtitleGenerator.MemoryShort(3000 * MB, tenHours, cohere: false));
        Assert.IsType<EngineUnavailableException>(SubtitleGenerator.MemoryShort(500 * MB, 600L * 16000, cohere: false));
        Assert.IsType<ItemNotReadyException>(SubtitleGenerator.MemoryShort(4000 * MB, tenHours, cohere: true));
        Assert.IsType<EngineUnavailableException>(SubtitleGenerator.MemoryShort(2000 * MB, tenHours, cohere: true));
    }

    [Fact]
    public void Running_out_of_memory_is_recognised()
    {
        Assert.True(SubtitleGenerator.OutOfMemory(new OutOfMemoryException()));
        Assert.True(SubtitleGenerator.OutOfMemory(new AggregateException(new OutOfMemoryException())));
        Assert.False(SubtitleGenerator.OutOfMemory(new InvalidOperationException("Failed to allocate")));   // not ONNX Runtime's
        Assert.False(SubtitleGenerator.OutOfMemory(new IOException("x")));
        Assert.False(SubtitleGenerator.OutOfMemory(null));
    }
}
