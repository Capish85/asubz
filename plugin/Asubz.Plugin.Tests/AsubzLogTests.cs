using Asubz.Plugin;
using Asubz.Plugin.Api;
using Asubz.Plugin.Logging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

/// <summary>asubz.log: the plugin's own rolling log next to Jellyfin's, shown on the settings page.</summary>
[Collection("Plugin.Instance")]   // AsubzLog.Instance is global
public class AsubzLogTests
{
    private static AsubzLog NewLog() => new(Directory.CreateTempSubdirectory("asubz-log").FullName);

    [Fact]
    public void Lines_carry_time_level_and_source_on_one_line()
    {
        var log = NewLog();
        log.Write(LogLevel.Information, "SubtitleGenerator", "Asubz: \"a.mkv\": 265 English cues in 26 s", null);
        log.Write(LogLevel.Error, null, "first\nsecond", new InvalidOperationException("outer", new IOException("disk full")));
        var lines = File.ReadAllLines(log.FilePath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} [+-]\d\d:\d\d \[INF\] SubtitleGenerator: ""a\.mkv"": 265 English cues in 26 s$", lines[0]);
        Assert.EndsWith("[ERR] first | second | InvalidOperationException: outer | IOException: disk full", lines[1]);
    }

    [Fact]
    public void Backups_survive_while_a_viewer_holds_the_log_open()
    {
        if (!OperatingSystem.IsWindows()) return;   // only Windows refuses to move a file opened without delete sharing
        var log = NewLog();
        log.Configure(maxSizeMb: 1, maxBackups: 2);
        File.WriteAllText(log.FilePath + ".1", "backup one");
        File.WriteAllText(log.FilePath + ".2", "backup two");
        File.WriteAllText(log.FilePath, new string('x', 1024 * 1024 + 10));

        using (new FileStream(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))   // run 206
            for (var i = 0; i < 5; i++) log.Info("while open");

        Assert.Equal("backup one", File.ReadAllText(log.FilePath + ".1"));
        Assert.Equal("backup two", File.ReadAllText(log.FilePath + ".2"));
        Assert.Contains("while open", File.ReadAllText(log.FilePath));   // the lines still went in

        log.Info("closed");   // rolls now
        Assert.Contains("while open", File.ReadAllText(log.FilePath + ".1"));
        Assert.Equal("backup one", File.ReadAllText(log.FilePath + ".2"));
        Assert.False(File.Exists(log.FilePath + ".rolling"));
    }

    [Fact]
    public void A_roll_that_stopped_halfway_is_finished_at_the_next_one()
    {
        var log = NewLog();
        log.Configure(maxSizeMb: 1, maxBackups: 2);
        File.WriteAllText(log.FilePath + ".1", "backup one");
        File.WriteAllText(log.FilePath + ".rolling", "set aside");
        File.WriteAllText(log.FilePath, new string('x', 1024 * 1024 + 10));

        log.Info("a"); log.Info("b");

        Assert.False(File.Exists(log.FilePath + ".rolling"));
        Assert.Equal("set aside", File.ReadAllText(log.FilePath + ".2"));   // two rolls with two backups: only the oldest went
        Assert.Contains("x", File.ReadAllText(log.FilePath + ".1"));
    }

    [Fact]
    public void Rolls_past_the_size_and_keeps_the_configured_backups()
    {
        var log = NewLog();
        log.Configure(maxSizeMb: 1, maxBackups: 2);
        var big = new string('x', 700 * 1024);
        for (var i = 1; i <= 5; i++) log.Info($"{i} {big}");
        Assert.True(File.Exists(log.FilePath + ".1") && File.Exists(log.FilePath + ".2"));
        Assert.False(File.Exists(log.FilePath + ".3"));
        Assert.Contains("] 5 x", File.ReadAllText(log.FilePath));
        Assert.True(new FileInfo(log.FilePath).Length < 1024 * 1024 + 1024);

        log.Configure(1, 0);
        log.Info(big); log.Info(big);
        Assert.True(new FileInfo(log.FilePath).Length < 1024 * 1024 + 1024);   // no backups: starts over

        log.Clear();
        Assert.Equal(0, new FileInfo(log.FilePath).Length);
        Assert.False(File.Exists(log.FilePath + ".1") || File.Exists(log.FilePath + ".2"));   // left from the 2-backup setting
    }

    [Fact]
    public void Written_without_a_byte_order_mark()
    {
        var log = NewLog();
        log.Info("first");
        Assert.Equal((byte)'2', File.ReadAllBytes(log.FilePath)[0]);   // the year, not EF BB BF
    }

    [Fact]
    public void Lines_keep_coming_when_the_file_cannot_be_rolled()
    {
        if (!OperatingSystem.IsWindows()) return;   // only Windows refuses to rename a file another program has open
        var log = NewLog();
        log.Configure(maxSizeMb: 1, maxBackups: 2);
        log.Info(new string('x', 1100 * 1024));
        // opened the way log viewers usually open it: shared for reading and writing, not for delete
        using (new FileStream(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            log.Info("written while the file is open");
        Assert.Contains("written while the file is open", log.Tail());
        log.Info("after it is closed");
        Assert.True(File.Exists(log.FilePath + ".1"));   // rolled at the next line
        Assert.Contains("after it is closed", log.Tail());
    }

    [Fact]   // run 315: "Download" gave only the last 300 lines
    public void All_gives_the_rolled_files_oldest_first_then_the_current_one()
    {
        var log = NewLog();
        Assert.Equal("", log.All());
        File.WriteAllText(log.FilePath + ".2", "oldest\n");
        File.WriteAllText(log.FilePath + ".1", "older\n");
        File.WriteAllText(log.FilePath + ".rolling", "half-rolled\n");   // not a numbered backup
        for (var i = 0; i < 400; i++) log.Info("line " + i);
        var all = log.All();
        Assert.StartsWith("oldest\nolder\n", all);
        Assert.Contains("line 0", all);
        Assert.Contains("line 399", all);
        Assert.DoesNotContain("half-rolled", all);
        Assert.DoesNotContain("line 0\n", log.Tail() + "\n");   // the page's view stays 300 lines
    }

    [Fact]   // run 346: "Download" read every log file whole into memory, with no ceiling on their size
    public void All_keeps_only_the_newest_part_of_a_log_past_its_limit_and_says_so()
    {
        var log = NewLog();
        File.WriteAllText(log.FilePath + ".2", "oldest line\n" + new string('a', 200) + "\n");
        File.WriteAllText(log.FilePath + ".1", "older line one\nolder line two\n");
        File.WriteAllText(log.FilePath, "newest line\n");
        var all = log.All(limit: 30);
        Assert.StartsWith("(older lines left out", all);
        Assert.EndsWith("older line two\nnewest line\n", all);
        Assert.DoesNotContain("oldest", all);
        Assert.DoesNotContain("older line one", all);   // cut in its middle: the partial line is dropped
        Assert.DoesNotContain("left out", log.All());   // under the limit: whole, no note
    }

    [Fact]
    public void Tail_returns_the_last_lines()
    {
        var log = NewLog();
        Assert.Equal("", log.Tail());
        for (var i = 0; i < 50; i++) log.Info("line " + i);
        var tail = log.Tail(maxLines: 3).Split('\n');
        Assert.Equal(3, tail.Length);
        Assert.EndsWith("line 49", tail[2]);
    }

    [Fact]
    public void Tee_logger_writes_the_server_log_and_asubz_log()
    {
        var log = NewLog();
        var inner = new Mock<ILogger>();
        inner.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(inner.Object);
        var previous = AsubzLog.Instance;
        AsubzLog.Instance = log;
        try
        {
            ILogger<AsubzLogTests> tee = new TeeLogger<AsubzLogTests>(factory.Object);
            tee.LogInformation("Asubz: {Path}: extracting audio", "x.mkv");
            tee.LogDebug("not for asubz.log");
            tee.LogWarning(new TimeoutException("slow"), "Asubz: gave up");
        }
        finally { AsubzLog.Instance = previous; }

        inner.Verify(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Exactly(3));
        var lines = File.ReadAllLines(log.FilePath);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("[INF] AsubzLogTests: x.mkv: extracting audio", lines[0]);
        Assert.EndsWith("[WRN] AsubzLogTests: gave up | TimeoutException: slow", lines[1]);
    }

    /// <summary>Every Asubz class that takes an ILogger&lt;T&gt; must get the tee, or its lines never reach asubz.log.</summary>
    [Fact]
    public void Every_asubz_logger_is_registered_as_a_tee()
    {
        var sc = new ServiceCollection();
        sc.AddLogging();
        new PluginServiceRegistrator().RegisterServices(sc, null!);
        using var sp = sc.BuildServiceProvider();
        var wanted = typeof(Plugin).Assembly.GetTypes()
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters()))
            .Select(p => p.ParameterType)
            .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ILogger<>))
            .Distinct().ToList();
        Assert.NotEmpty(wanted);
        foreach (var t in wanted)
            Assert.IsType(typeof(TeeLogger<>).MakeGenericType(t.GetGenericArguments()), sp.GetRequiredService(t));
    }

    [Fact]
    public void Settings_page_endpoints_show_and_clear_the_log()
    {
        var log = NewLog();
        var previous = AsubzLog.Instance;
        AsubzLog.Instance = log;
        try
        {
            var api = new AsubzController(null!, null!, null!);
            Assert.Equal("(the log is empty)", Assert.IsType<ContentResult>(api.GetLog().Result).Content);
            log.Info("hello");
            Assert.EndsWith("[INF] hello", Assert.IsType<ContentResult>(api.GetLog().Result).Content);
            Assert.IsType<NoContentResult>(api.ClearLog());
            Assert.EndsWith("[INF] Log cleared from the settings page", Assert.IsType<ContentResult>(api.GetLog().Result).Content);

            AsubzLog.Instance = null;
            Assert.StartsWith("(no Asubz log", Assert.IsType<ContentResult>(api.GetLog().Result).Content);
        }
        finally { AsubzLog.Instance = previous; }
    }
}
