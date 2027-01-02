using MediaBrowser.Model.Plugins;

namespace Asubz.Plugin.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>false (default): transcribe inside Jellyfin on the CPU with the built-in engine (model downloaded on first use).
    /// true: send audio to a separate Asubz engine (Python, GPU) at <see cref="EngineUrl"/>.</summary>
    public bool UseRemoteEngine { get; set; } = false;

    /// <summary>The built-in engine's speech model: "parakeet" (NVIDIA Parakeet-TDT 0.6B v2, 610 MB, the faster), "cohere"
    /// (Cohere Transcribe 2 Nano: 95.1% of official-subtitle words found against 93.7% in deep-dive run 94, about 2×
    /// the time, a 910 MB download plus 1.8 GB rebuilt from it on first use, ~1 GB more memory) or "auto" (the default
    /// since run 137: Cohere on a server with 8 GB of memory or more, Parakeet otherwise and for a video when memory or
    /// disk is short at the time).</summary>
    public string SpeechModel { get; set; } = "auto";

    /// <summary>CPU threads for the built-in engine; 0 = half of the machine's cores (leaves room for transcoding).</summary>
    public int CpuThreads { get; set; } = 0;

    /// <summary>Base URL of the Asubz engine (Python service), only used when <see cref="UseRemoteEngine"/> is set.</summary>
    public string EngineUrl { get; set; } = "http://127.0.0.1:8765";

    /// <summary>Optional shared secret (engine env ASUBZ_API_KEY).</summary>
    public string EngineApiKey { get; set; } = string.Empty;

    public bool GenerateEnglish { get; set; } = true;
    public bool GenerateSwedish { get; set; } = true;
    public bool GenerateSpanish { get; set; } = true;

    /// <summary>More translations, by two-letter code: no, da, fi, de, fr, nl, it (see Local.Languages).</summary>
    public string[] MoreLanguages { get; set; } = Array.Empty<string>();

    /// <summary>Add ".asubz" to generated file names so they are recognisable (and never confused with human subs).</summary>
    public bool TagGeneratedFiles { get; set; } = true;

    /// <summary>When the speech is in a language the built-in engine can't transcribe, the video's own English subtitles
    /// (in the file or beside it) are the source of Asubz's set. Otherwise the set always comes from Asubz's own English
    /// (2 Jan 2027).</summary>
    public bool TranslateFromSubtitles { get; set; } = true;

    /// <summary>Before those English subtitles are translated, their timing is checked against the speech in the audio
    /// and a clear constant shift or frame-rate stretch is corrected in the translations (the English file is untouched).</summary>
    public bool CheckSubtitleTiming { get; set; } = true;

    /// <summary>Where the speech isn't English (a film's invented or foreign language), subtitles burned into the picture
    /// are read and put into the translations; the speech model's guesses there are left out (built-in engine).</summary>
    public bool ReadBurnedInSubtitles { get; set; } = true;

    /// <summary>Jellyfin's intro and credits markers (media segments, from intro detection plugins): words in those
    /// stretches (theme songs, credits songs) are left out of the transcript, and rolling credits are not read as subtitles.</summary>
    public bool SkipIntrosAndCredits { get; set; } = true;

    /// <summary>Misheard character names ("Ejamis", "Stogar") are corrected to the cast's names from the metadata.</summary>
    public bool FixCharacterNames { get; set; } = true;

    /// <summary>Songs get no subtitles, except in musicals (genre Musical or Music): sung phrases a sound model confirms
    /// are left out (<see cref="Local.SongCheck"/>). Without that model nothing is left out.</summary>
    public bool LeaveOutLyrics { get; set; } = true;

    /// <summary>Two sentences of one cue spoken by different voices get a dash each (<see cref="Local.SpeakerTurns"/>).</summary>
    public bool SpeakerDashes { get; set; } = true;

    /// <summary>Speech in a European language besides English is transcribed with the multilingual model and translated
    /// to English (<see cref="Local.Spoken"/>); off: such videos are only read for subtitles, as before.</summary>
    public bool TranscribeOtherLanguages { get; set; } = true;

    /// <summary>Transcribed cues start and end on nearby shot changes (<see cref="Local.ShotChanges"/>); about a second per
    /// minute of video.</summary>
    public bool TimeToShotChanges { get; set; } = true;

    /// <summary>When <see cref="CheckSubtitleTiming"/> corrects a video's English .srt, the file itself is corrected too
    /// (its times only; kept as it was in "name.srt.asubz-original"). Off: Asubz doesn't change files it didn't make.</summary>
    public bool FixEnglishSubtitleTiming { get; set; }

    /// <summary>Generate subtitles for newly added movies/episodes automatically (in the background, one at a time).</summary>
    public bool AutoProcessNewItems { get; set; } = true;

    /// <summary>Background work (scheduled task, new items) waits before each item while someone is watching a video, and an
    /// audio read in progress is stopped (the item is redone once nobody is watching).</summary>
    public bool PauseWhilePlaying { get; set; } = true;

    /// <summary>Paused from the settings page: background work (the scheduled task, new videos, the queue) starts nothing
    /// until resumed; the video in progress is finished. Kept over a restart. "Generate now" still works.</summary>
    public bool Paused { get; set; } = false;

    /// <summary>Background work only starts items between <see cref="WindowStartHour"/> and <see cref="WindowEndHour"/>
    /// (server's local time; start later than end spans midnight).</summary>
    public bool UseTimeWindow { get; set; } = false;
    public int WindowStartHour { get; set; } = 1;
    public int WindowEndHour { get; set; } = 7;

    /// <summary>Safety cap per scheduled run (0 = unlimited).</summary>
    public int MaxItemsPerRun { get; set; } = 0;

    /// <summary>A run of the task stops, between two videos, once it has run this many hours (0 = no limit); the next
    /// run carries on. With the nightly default schedule (02:00) it keeps the work to the night, as WhisperSubs does.</summary>
    public int RunHourLimit { get; set; } = 6;

    /// <summary>Ids of the libraries Asubz leaves alone (new videos and the task; "Generate now" still works). A list
    /// of the ones turned off, so a library added later is included.</summary>
    public string[] ExcludedLibraries { get; set; } = Array.Empty<string>();

    /// <summary>When an episode starts playing, the next one is queued for subtitles (without the settle wait), so they are
    /// ready by the time it is watched (subgen's QUEUE_NEXT_EPISODE). The work itself still waits for nobody watching
    /// when "pause while playing" is on.</summary>
    public bool QueueNextEpisode { get; set; } = true;

    /// <summary>A webhook told when a video's subtitles are written or it failed (Discord, Slack, ntfy, Home Assistant…);
    /// empty for none.</summary>
    public string NotifyUrl { get; set; } = string.Empty;

    /// <summary>asubz.log (in Jellyfin's log folder) rolls to asubz.log.1 past this size (MB, 1-100).</summary>
    public int LogMaxSizeMb { get; set; } = 5;

    /// <summary>How many rolled asubz.log files to keep (0 = none).</summary>
    public int LogMaxBackups { get; set; } = 2;

    /// <summary>Give up on one remote engine job after this many minutes.</summary>
    public int JobTimeoutMinutes { get; set; } = 120;
}
