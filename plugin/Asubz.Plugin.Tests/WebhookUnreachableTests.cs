using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

/// <summary>Run 263: a webhook that couldn't be reached was only logged at debug level.</summary>
public class WebhookUnreachableTests
{
    private sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            throw new HttpRequestException("No such host is known.");
    }

    private sealed class Warnings : ILogger
    {
        public int Count;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel l) => true;
        public void Log<TState>(LogLevel l, EventId id, TState s, Exception? e, Func<TState, Exception?, string> f)
        { if (l == LogLevel.Warning) Interlocked.Increment(ref Count); }
    }

    [Fact]
    public async Task An_unreachable_webhook_is_warned_about_once_an_hour()
    {
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Down()));
        var log = new Warnings();
        var n = new Notifier(http.Object, log);
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Name = "Film", Path = "/m/Film.mkv" };
        for (var i = 0; i < 5; i++) n.Send("http://hooks.invalid/x", "written", item, new[] { "en" });
        for (var i = 0; i < 100 && log.Count == 0; i++) await Task.Delay(20);
        await Task.Delay(200);
        Assert.Equal(1, log.Count);
        Assert.True(n.UnreachableDue(DateTime.UtcNow.AddHours(2)));
    }
}
