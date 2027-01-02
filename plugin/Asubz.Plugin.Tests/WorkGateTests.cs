using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using MediaType = Jellyfin.Data.Enums.MediaType;

/// <summary>Background work waits while someone watches and outside the allowed hours; "Generate now" doesn't.</summary>
[Collection("Plugin.Instance")]
public class WorkGateTests
{
    private static SessionInfo Session(MediaType? playing, bool paused = false)
    {
        var s = new SessionInfo(new Mock<ISessionManager>().Object, NullLogger.Instance) { LastPlaybackCheckIn = DateTime.UtcNow };   // a playing client reports in
        if (playing is { } t) s.NowPlayingItem = new BaseItemDto { MediaType = t };
        s.PlayState = new PlayerStateInfo { IsPaused = paused };
        return s;
    }

    private static WorkGate Gate(List<SessionInfo> sessions, int hour = 12)
    {
        var sm = new Mock<ISessionManager>();
        sm.SetupGet(m => m.Sessions).Returns(() => sessions.ToList());
        return new WorkGate(sm.Object, NullLogger<WorkGate>.Instance) { PollInterval = TimeSpan.FromMilliseconds(20), Now = () => new DateTime(2026, 12, 20, hour, 30, 0) };
    }

    [Theory]
    [InlineData(1, 7, 0, false)] [InlineData(1, 7, 1, true)] [InlineData(1, 7, 6, true)] [InlineData(1, 7, 7, false)]
    [InlineData(22, 6, 23, true)] [InlineData(22, 6, 3, true)] [InlineData(22, 6, 6, false)] [InlineData(22, 6, 12, false)]
    [InlineData(5, 5, 12, true)]   // same hour: all day
    public void Hours_window(int start, int end, int hour, bool inside) => Assert.Equal(inside, WorkGate.InWindow(start, end, hour));

    [Fact]
    public void Only_a_playing_video_counts_as_watching()
    {
        var cfg = new PluginConfiguration();   // PauseWhilePlaying on by default
        Assert.Null(Gate(new() { Session(null) }).WaitReason(cfg));                          // idle client
        Assert.Null(Gate(new() { Session(MediaType.Audio) }).WaitReason(cfg));               // music
        Assert.Null(Gate(new() { Session(MediaType.Video, paused: true) }).WaitReason(cfg)); // paused, maybe for hours
        Assert.Equal("someone is watching", Gate(new() { Session(null), Session(MediaType.Video) }).WaitReason(cfg));
        Assert.Null(Gate(new() { Session(MediaType.Video) }).WaitReason(new PluginConfiguration { PauseWhilePlaying = false }));
    }

    [Fact]
    public void Outside_the_hours_waits_only_when_the_window_is_on()
    {
        var on = new PluginConfiguration { UseTimeWindow = true, WindowStartHour = 1, WindowEndHour = 7 };
        Assert.Contains("allowed hours", Gate(new(), hour: 12).WaitReason(on));
        Assert.Null(Gate(new(), hour: 3).WaitReason(on));
        Assert.Null(Gate(new(), hour: 12).WaitReason(new PluginConfiguration()));
    }

    [Fact]   // the settings page's Pause: nothing new starts, kept in the settings
    public void Paused_from_the_settings_page_waits_whatever_else_holds()
    {
        Assert.Equal("paused from the settings page", Gate(new()).WaitReason(new PluginConfiguration { Paused = true, PauseWhilePlaying = false }));
        Assert.Null(Gate(new()).WaitReason(new PluginConfiguration { PauseWhilePlaying = false }));
    }

    [Fact]   // "Generate missing" for a show: only the episodes missing subtitles, the first now, nothing removed
    public async Task Generate_all_for_a_show_starts_the_first_missing_episode_and_queues_the_rest()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765" });
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new HealthyEngine()));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var dir = Directory.CreateTempSubdirectory("asubz-genall").FullName;
        var show = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Path = dir };
        var eps = Enumerable.Range(1, 3).Select(n =>
        {
            var e = new MediaBrowser.Controller.Entities.TV.Episode { Id = Guid.NewGuid(), Path = Path.Combine(dir, $"Show S01E0{n}.mkv"), ParentIndexNumber = 1, IndexNumber = n };
            File.WriteAllText(e.Path, "video");
            return e;
        }).ToList();
        var has = Path.ChangeExtension(eps[1].Path, ".sv.srt"); const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n";
        File.WriteAllText(has, Srt); gen.Generated.Record(has, eps[1].Path, "sv", Srt);
        lib.Setup(l => l.GetItemById(show.Id)).Returns(show);
        lib.Setup(l => l.GetItemList(It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>())).Returns(eps.Cast<MediaBrowser.Controller.Entities.BaseItem>().ToList());

        var r = await ap.GenerateAllAsync(show.Id, CancellationToken.None);

        Assert.Null(r.Problem);
        Assert.Equal((0, 2, 1), (r.Removed, r.Videos, r.Queued));   // episodes 1 and 3; episode 2 has its Swedish
        Assert.Equal(1, ap.QueuedCount);
        Assert.True(File.Exists(has));
        Assert.Equal("item not found", (await ap.GenerateAllAsync(Guid.NewGuid(), CancellationToken.None)).Problem);
        var film = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        lib.Setup(l => l.GetItemById(film.Id)).Returns(film);
        Assert.StartsWith("only a season or a show", (await ap.GenerateAllAsync(film.Id, CancellationToken.None)).Problem);
    }

    [Fact]   // run 312: a retry of an asked-for video lost the request and, with new videos off, was "left out"
    public async Task An_asked_for_video_that_is_not_ready_stays_asked_for_its_retry()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765", AutoProcessNewItems = false });
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new HealthyEngine()));
        var src = new Mock<IMediaSourceManager>();
        var looks = 0;
        var dir = Directory.CreateTempSubdirectory("asubz-asked").FullName;
        var show = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Path = dir };
        var eps = Enumerable.Range(1, 2).Select(n =>
        {
            var e = new MediaBrowser.Controller.Entities.TV.Episode { Id = Guid.NewGuid(), Path = Path.Combine(dir, $"Show S01E0{n}.mkv"), ParentIndexNumber = 1, IndexNumber = n };
            File.WriteAllText(e.Path, "video"); File.SetLastWriteTimeUtc(e.Path, DateTime.UtcNow.AddHours(-1));
            lib.Setup(l => l.GetItemById(e.Id)).Returns(e);
            return e;
        }).ToList();
        // a video stream and no audio: not ready (Jellyfin has read it)
        src.Setup(x => x.GetMediaStreams(It.IsAny<Guid>())).Returns((Guid id) =>
        {
            if (id == eps[1].Id) Interlocked.Increment(ref looks);
            return new List<MediaBrowser.Model.Entities.MediaStream> { new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Video, Index = 0 } };
        });
        var gen = new SubtitleGenerator(src.Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var gate = new WorkGate(new Mock<ISessionManager>().Object, NullLogger<WorkGate>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, gate, NullLogger<AutoProcessor>.Instance) { SizeCheck = TimeSpan.FromMilliseconds(10), SizeChecks = 1 };
        lib.Setup(l => l.GetItemById(show.Id)).Returns(show);
        lib.Setup(l => l.GetItemList(It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>())).Returns(eps.Cast<MediaBrowser.Controller.Entities.BaseItem>().ToList());
        try
        {
            looks = 0;
            var r = await ap.GenerateAllAsync(show.Id, CancellationToken.None);
            Assert.Null(r.Problem);
            looks = 0;   // GenerateAll itself looked at it
            await ap.StartAsync(CancellationToken.None);
            for (var i = 0; i < 100 && Volatile.Read(ref looks) < 2; i++) await Task.Delay(50);
            Assert.True(Volatile.Read(ref looks) >= 2);   // the queue reached it and it wasn't ready
            await Task.Delay(300);
            Assert.True(ap.IsAsked(eps[1].Id));   // its retry is still the user's request
        }
        finally { await ap.StopAsync(CancellationToken.None); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Waiting_ends_when_playback_stops()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration());
        var sessions = new List<SessionInfo> { Session(MediaType.Video) };
        var gate = Gate(sessions);
        var wait = gate.WaitAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(wait.IsCompleted);
        sessions.Clear();
        await wait.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void A_waiting_new_video_follows_settings_changed_meanwhile()
    {
        // run 259: turning new videos off, or leaving its library out, didn't stop a video already in the queue
        var on = new PluginConfiguration { AutoProcessNewItems = true };
        var off = new PluginConfiguration { AutoProcessNewItems = false };
        Assert.True(AutoProcessor.StillWanted(on, remake: false, libraryIncluded: true));
        Assert.False(AutoProcessor.StillWanted(off, remake: false, libraryIncluded: true));
        Assert.False(AutoProcessor.StillWanted(on, remake: false, libraryIncluded: false));
        Assert.True(AutoProcessor.StillWanted(off, remake: true, libraryIncluded: false));   // "Make again" is asked for
    }

    [Fact]
    public async Task A_run_whose_hours_are_up_stops_waiting()
    {
        // run 258: the allowed hours closed mid-run; the run waited a whole day for them, then did one more video
        PluginWiringTests.EnsurePlugin(new PluginConfiguration());
        var sessions = new List<SessionInfo> { Session(MediaType.Video) };
        var gate = Gate(sessions);
        var over = false;
        var wait = gate.WaitAsync(CancellationToken.None, () => over);
        await Task.Delay(100);
        Assert.False(wait.IsCompleted);
        over = true;
        Assert.False(await wait.WaitAsync(TimeSpan.FromSeconds(10)));   // gave up, still busy
        Assert.True(await Gate(new(), hour: 3).WaitAsync(CancellationToken.None, () => true));   // free: goes ahead
    }

    private static (AutoProcessor Ap, Mock<ILibraryManager> Lib, SubtitleGenerator Gen) Auto()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false });
        var lib = new Mock<ILibraryManager>();
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        return (new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance), lib, gen);
    }

    [Fact]
    public void Generate_now_explains_what_it_cannot_do()
    {
        var (ap, lib, _) = Auto();
        Assert.Equal("item not found", ap.GenerateNow(Guid.NewGuid()));

        var strm = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "Film.strm") };
        File.WriteAllText(strm.Path, "http://example.invalid/x");
        lib.Setup(l => l.GetItemById(strm.Id)).Returns(strm);
        Assert.StartsWith("not a video file", ap.GenerateNow(strm.Id));

        var dir = Directory.CreateTempSubdirectory("asubz-now").FullName;
        var done = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        File.WriteAllText(done.Path, "x");
        File.WriteAllText(Path.Combine(dir, "Film.en.asubz.srt"), "1\n00:00:00,000 --> 00:00:01,000\nHi\n");   // already has Asubz's English
        lib.Setup(l => l.GetItemById(done.Id)).Returns(done);
        Assert.Contains("already has Asubz subtitles", ap.GenerateNow(done.Id));
    }

    [Fact]
    public async Task Generate_now_refuses_when_the_separate_engine_does_not_answer()
    {
        // run 68: it used to say "Started" and drop the item in the background
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" });   // nothing listens on port 9
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var film = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(Directory.CreateTempSubdirectory("asubz-now2").FullName, "Film.mkv") };
        File.WriteAllText(film.Path, "x");
        lib.Setup(l => l.GetItemById(film.Id)).Returns(film);

        var why = await ap.GenerateNowAsync(film.Id, CancellationToken.None);
        Assert.NotNull(why);
        Assert.Contains("does not answer", why);
        Assert.Equal("item not found", await ap.GenerateNowAsync(Guid.NewGuid(), CancellationToken.None));   // cheap checks first
    }

    private sealed class KeyRefusingEngine : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StringContent("{\"status\":\"ok\",\"key_ok\":false}") });
    }

    [Fact]
    public async Task A_refused_key_is_named_instead_of_an_engine_that_does_not_answer()
    {
        // run 209: "does not answer (start it …)" sent the user restarting an engine that was running and refused the key
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.test:8765", EngineApiKey = "wrong" });
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new KeyRefusingEngine()));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var film = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(Directory.CreateTempSubdirectory("asubz-key").FullName, "Film.mkv") };
        File.WriteAllText(film.Path, "x");
        lib.Setup(l => l.GetItemById(film.Id)).Returns(film);

        var why = await ap.GenerateNowAsync(film.Id, CancellationToken.None);
        Assert.Contains("rejected the API key", why);
        Assert.DoesNotContain("does not answer", why);
        Assert.DoesNotContain("start it", why);

        var again = await ap.RemakeNowAsync(film.Id, CancellationToken.None);
        Assert.Contains("rejected the API key", again.Problem);
        Assert.EndsWith("so nothing was removed", again.Problem);
    }

    [Fact]
    public void An_engine_that_cannot_be_reached_is_told_with_its_reason_and_the_advice()
    {
        Assert.Equal("the separate engine at http://e:1 does not answer (engine answered 503) (start it)",
            EngineClient.Explain("http://e:1", "engine answered 503", "start it"));
        Assert.Equal("the separate engine at http://e:1 does not answer (no answer)", EngineClient.Explain("http://e:1", null));
    }

    private static (AutoProcessor, SubtitleGenerator, Mock<ILibraryManager>) MakeAgainSetup(PluginConfiguration cfg)
    {
        PluginWiringTests.EnsurePlugin(cfg);
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        return (new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance), gen, lib);
    }

    [Fact]
    public void Make_again_removes_only_asubz_unchanged_files_in_languages_it_makes_now()
    {
        var cfg = new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false };
        var (ap, gen, _) = MakeAgainSetup(cfg);
        var dir = Directory.CreateTempSubdirectory("asubz-again").FullName;
        var film = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        File.WriteAllText(film.Path, "video");
        const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n";
        string Make(string name, string lang) { var p = Path.Combine(dir, name); File.WriteAllText(p, Srt); gen.Generated.Record(p, film.Path, lang, Srt); return p; }
        var sv = Make("Film.sv.srt", "sv");
        var edited = Make("Film.sv.hi.srt", "sv"); File.WriteAllText(edited, Srt + "\n2\n00:00:03,000 --> 00:00:04,000\nRättad.\n");
        var es = Make("Film.es.srt", "es");                  // Spanish unticked since: not made again, so kept
        var users = Path.Combine(dir, "Film.en.srt"); File.WriteAllText(users, Srt);   // not ours

        var (removed, kept) = ap.RemoveOwnSubtitles(new[] { film }, cfg);

        Assert.Equal((1, 1), (removed, kept));
        Assert.False(File.Exists(sv));
        Assert.True(File.Exists(edited));
        Assert.True(File.Exists(es));
        Assert.True(File.Exists(users));
    }

    [Fact]
    public async Task Make_again_removes_nothing_while_the_separate_engine_does_not_answer()
    {
        var (ap, gen, lib) = MakeAgainSetup(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" });
        var dir = Directory.CreateTempSubdirectory("asubz-again2").FullName;
        var film = new Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        File.WriteAllText(film.Path, "video");
        lib.Setup(l => l.GetItemById(film.Id)).Returns(film);
        var sv = Path.Combine(dir, "Film.sv.srt"); File.WriteAllText(sv, "1\n00:00:01,000 --> 00:00:02,000\nHej.\n");
        gen.Generated.Record(sv, film.Path, "sv", File.ReadAllText(sv));

        var r = await ap.RemakeNowAsync(film.Id, CancellationToken.None);

        Assert.Contains("does not answer", r.Problem);
        Assert.True(File.Exists(sv));
        Assert.Equal("item not found", (await ap.RemakeNowAsync(Guid.NewGuid(), CancellationToken.None)).Problem);
        var library = new MediaBrowser.Controller.Entities.Folder { Id = Guid.NewGuid(), Path = dir };
        lib.Setup(l => l.GetItemById(library.Id)).Returns(library);
        Assert.StartsWith("only a movie", (await ap.RemakeNowAsync(library.Id, CancellationToken.None)).Problem);
    }

    private sealed class HealthyEngine : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/v1/health")
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"status\":\"ok\"}") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task Make_again_for_a_show_makes_the_first_episode_now_and_queues_the_rest()
    {
        // run 199: all of a show used to run at once, ignoring playback and the allowed hours
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765" });
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new HealthyEngine()));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var dir = Directory.CreateTempSubdirectory("asubz-show").FullName;
        var show = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Path = dir };
        var eps = Enumerable.Range(1, 3).Select(n =>
        {
            var e = new MediaBrowser.Controller.Entities.TV.Episode { Id = Guid.NewGuid(), Path = Path.Combine(dir, $"Show S01E0{n}.mkv"), ParentIndexNumber = 1, IndexNumber = n };
            File.WriteAllText(e.Path, "video");
            var sv = Path.ChangeExtension(e.Path, ".sv.srt"); const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n";
            File.WriteAllText(sv, Srt); gen.Generated.Record(sv, e.Path, "sv", Srt);
            return e;
        }).ToList();
        lib.Setup(l => l.GetItemById(show.Id)).Returns(show);
        lib.Setup(l => l.GetItemList(It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>())).Returns(eps.Cast<MediaBrowser.Controller.Entities.BaseItem>().Reverse().ToList());

        var r = await ap.RemakeNowAsync(show.Id, CancellationToken.None);

        Assert.Null(r.Problem);
        Assert.Equal((3, 3, 2), (r.Removed, r.Videos, r.Queued));
        Assert.Equal(2, ap.QueuedCount);   // episodes 2 and 3 wait for the gate; episode 1 started
        // run 202: only episode 1's file is gone now; the queued ones keep theirs until the queue reaches them, so a
        // restart in between (the queue is in memory) leaves them with their old subtitles rather than none
        Assert.False(File.Exists(Path.ChangeExtension(eps[0].Path, ".sv.srt")));
        Assert.True(File.Exists(Path.ChangeExtension(eps[1].Path, ".sv.srt")));
        Assert.True(File.Exists(Path.ChangeExtension(eps[2].Path, ".sv.srt")));
    }

    private sealed class SwitchEngine : HttpMessageHandler
    {
        public volatile bool Up = true;
        public int Health;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/v1/health") && Interlocked.Increment(ref Health) > 0 && Up
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"status\":\"ok\"}") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    [Fact]   // run 226: the wait for a growing file ends; its subtitles are made as it is
    public async Task A_file_that_never_stops_growing_is_made_after_the_limit()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765", AutoProcessNewItems = true });
        var engine = new SwitchEngine();
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(engine, false));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var gate = new WorkGate(new Mock<ISessionManager>().Object, NullLogger<WorkGate>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, gate, NullLogger<AutoProcessor>.Instance)
            { SizeCheck = TimeSpan.FromMilliseconds(20), SizeChecks = 2, GrowingFor = TimeSpan.FromMilliseconds(400) };
        var dir = Directory.CreateTempSubdirectory("asubz-grow2").FullName;
        var movie = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        File.WriteAllText(movie.Path, "part of a video");
        lib.Setup(l => l.GetItemById(movie.Id)).Returns(movie);
        try
        {
            Assert.True(ap.Requeue(movie.Id, DateTime.UtcNow));
            await ap.StartAsync(CancellationToken.None);
            await Task.Delay(200);
            Assert.Equal(0, Volatile.Read(ref engine.Health));   // still waiting
            for (var i = 0; i < 60 && Volatile.Read(ref engine.Health) == 0; i++) await Task.Delay(50);
            Assert.True(Volatile.Read(ref engine.Health) > 0);   // made after the limit, though never settled
        }
        finally { await ap.StopAsync(CancellationToken.None); Directory.Delete(dir, true); }
    }

    [Fact]   // run 225: after an hour of growing, the part written so far was transcribed and its subtitles stayed short
    public async Task A_file_still_being_written_goes_back_in_the_queue_instead_of_being_made()
    {
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765", AutoProcessNewItems = true });
        var engine = new SwitchEngine();
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(engine, false));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var gate = new WorkGate(new Mock<ISessionManager>().Object, NullLogger<WorkGate>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, gate, NullLogger<AutoProcessor>.Instance) { SizeCheck = TimeSpan.FromMilliseconds(20), SizeChecks = 2 };
        var dir = Directory.CreateTempSubdirectory("asubz-grow").FullName;
        var movie = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = Path.Combine(dir, "Film.mkv") };
        File.WriteAllText(movie.Path, "part of a video");   // written just now: not settled
        lib.Setup(l => l.GetItemById(movie.Id)).Returns(movie);
        try
        {
            Assert.True(ap.Requeue(movie.Id, DateTime.UtcNow));
            await ap.StartAsync(CancellationToken.None);
            await Task.Delay(600);   // several rounds of two 20 ms looks
            Assert.Equal(0, Volatile.Read(ref engine.Health));   // never got as far as the engine
            File.SetLastWriteTimeUtc(movie.Path, DateTime.UtcNow.AddHours(-1));   // the download finished
            for (var i = 0; i < 60 && Volatile.Read(ref engine.Health) == 0; i++) await Task.Delay(50);
            Assert.True(Volatile.Read(ref engine.Health) > 0);   // and now it is made
        }
        finally { await ap.StopAsync(CancellationToken.None); Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queued_make_again_episodes_lose_their_old_files_only_when_the_engine_answers(bool engineUp)
    {
        // runs 202 and 204: removed when the queue reaches them, after the engine check
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { GenerateEnglish = false, GenerateSwedish = true, GenerateSpanish = false,
            UseRemoteEngine = true, EngineUrl = "http://engine.invalid:8765", AutoProcessNewItems = false });
        var engine = new SwitchEngine();
        var lib = new Mock<ILibraryManager>();
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(engine, false));
        var gen = new SubtitleGenerator(new Mock<IMediaSourceManager>().Object, new Mock<IMediaEncoder>().Object, http.Object, NullLogger<SubtitleGenerator>.Instance);
        var gate = new WorkGate(new Mock<ISessionManager>().Object, NullLogger<WorkGate>.Instance);
        var ap = new AutoProcessor(lib.Object, gen, null!, gate, NullLogger<AutoProcessor>.Instance) { SizeCheck = TimeSpan.FromMilliseconds(20) };
        var dir = Directory.CreateTempSubdirectory("asubz-showq").FullName;
        var show = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Path = dir };
        var eps = Enumerable.Range(1, 2).Select(n =>
        {
            var e = new MediaBrowser.Controller.Entities.TV.Episode { Id = Guid.NewGuid(), Path = Path.Combine(dir, $"Show S01E0{n}.mkv"), ParentIndexNumber = 1, IndexNumber = n };
            File.WriteAllText(e.Path, "video"); File.SetLastWriteTimeUtc(e.Path, DateTime.UtcNow.AddHours(-1));   // settled
            var sv = Path.ChangeExtension(e.Path, ".sv.srt"); const string Srt = "1\n00:00:01,000 --> 00:00:02,000\nHej.\n";
            File.WriteAllText(sv, Srt); gen.Generated.Record(sv, e.Path, "sv", Srt);
            lib.Setup(l => l.GetItemById(e.Id)).Returns(e);
            return e;
        }).ToList();
        lib.Setup(l => l.GetItemById(show.Id)).Returns(show);
        lib.Setup(l => l.GetItemList(It.IsAny<MediaBrowser.Controller.Entities.InternalItemsQuery>())).Returns(eps.Cast<MediaBrowser.Controller.Entities.BaseItem>().ToList());
        var second = Path.ChangeExtension(eps[1].Path, ".sv.srt");

        Assert.Null((await ap.RemakeNowAsync(show.Id, CancellationToken.None)).Problem);
        Assert.True(File.Exists(second));
        engine.Up = engineUp;
        await Task.Delay(500);   // the first episode's own run asks the engine too
        var before = Volatile.Read(ref engine.Health);
        await ap.StartAsync(CancellationToken.None);
        try
        {
            // until the queue has asked the engine about the second episode (and, when up, removed its file)
            for (var i = 0; i < 100 && Volatile.Read(ref engine.Health) == before; i++) await Task.Delay(50);
            for (var i = 0; i < 40 && engineUp && File.Exists(second); i++) await Task.Delay(50);
            await Task.Delay(200);
            Assert.Equal(!engineUp, File.Exists(second));
        }
        finally { await ap.StopAsync(CancellationToken.None); }
    }
}
