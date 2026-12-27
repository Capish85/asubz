using Asubz.Plugin.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Providers;

/// <summary>Thrown by <see cref="AsubzSubtitleProvider.GetSubtitles"/> once the work is queued: Jellyfin then logs this
/// message, writes no file of its own and tells the web page the download is queued. Asubz writes, tags and records the
/// subtitle itself when it is done, as for every other video.</summary>
public sealed class SubtitleQueuedException(string message) : Exception(message);

/// <summary>"Make with Asubz" in a video's Edit subtitles → Search dialog: the per-video button WhisperSubs adds by
/// changing Jellyfin's index.html, here through Jellyfin's own subtitle-provider interface, so no Jellyfin file is
/// touched. Offered only for a language Asubz is set to make and the video is missing, and never to Jellyfin's
/// automatic "Download missing subtitles" task (that would queue whole libraries behind the settings' back).</summary>
public sealed class AsubzSubtitleProvider : ISubtitleProvider
{
    private readonly ILibraryManager _library;
    private readonly SubtitleGenerator _generator;
    private readonly AutoProcessor _auto;
    private readonly ILogger<AsubzSubtitleProvider> _log;

    public AsubzSubtitleProvider(ILibraryManager library, SubtitleGenerator generator, AutoProcessor auto, ILogger<AsubzSubtitleProvider> log)
    {
        _library = library; _generator = generator; _auto = auto; _log = log;
    }

    public string Name => "Asubz";

    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Episode, VideoContentType.Movie };

    public static string LanguageName(string lang) => Local.Languages.Name(lang);

    /// <summary>Our code for the language Jellyfin asks for: its two-letter code isn't always ours (Norwegian Bokmål is
    /// "nb", our files say "no"; run 121), so both codes go through the same table as the subtitle tags.</summary>
    public static string? RequestedLanguage(string? twoLetter, string? threeLetter) =>
        Services.SubtitleNaming.Normalize(twoLetter) ?? Services.SubtitleNaming.Normalize(threeLetter) ?? twoLetter?.ToLowerInvariant();

    /// <summary>The one result for <paramref name="lang"/>, or none.</summary>
    public static RemoteSubtitleInfo[] Offer(bool automated, string? lang, Guid itemId, IReadOnlyCollection<string> missing, string? threeLetter, bool remote)
    {
        if (automated || lang is null || !missing.Contains(lang)) return Array.Empty<RemoteSubtitleInfo>();
        var how = lang == "en" ? "from the audio" : "from the audio or the English subtitles, translated";
        return new[]
        {
            new RemoteSubtitleInfo
            {
                ProviderName = "Asubz",
                Id = itemId.ToString("N") + "-" + lang,
                Name = $"Make {LanguageName(lang)} subtitles with Asubz ({how})",
                Comment = $"Made in the background{(remote ? " by the separate engine" : "")}; it shows up in this video's subtitles in a few minutes, with every other missing language",
                Format = "srt",
                ThreeLetterISOLanguageName = threeLetter,
                Author = "Asubz",
            },
        };
    }

    public Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        IEnumerable<RemoteSubtitleInfo> none = Array.Empty<RemoteSubtitleInfo>();
        try
        {
            if (request.IsAutomated || Plugin.Instance?.Configuration is not { } cfg || string.IsNullOrEmpty(request.MediaPath)) return Task.FromResult(none);
            if (_library.FindByPath(request.MediaPath, false) is not { } item || !SubtitleGenerator.IsCandidate(item)) return Task.FromResult(none);
            var lang = RequestedLanguage(request.TwoLetterISOLanguageName, request.Language);
            return Task.FromResult<IEnumerable<RemoteSubtitleInfo>>(Offer(false, lang, item.Id,
                // asked for by hand: also a language whose subtitle of ours was deleted (run 195: nothing was offered)
                _generator.Missing(item, cfg, deletedCounts: false), request.Language, cfg.UseRemoteEngine));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogDebug(e, "Asubz: subtitle search for {Path} failed", request.MediaPath);
            return Task.FromResult(none);
        }
    }

    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        // "<item>-<lang>"; a bare item id from before run 195 still works
        var dash = id.IndexOf('-');
        var lang = dash == 32 ? id[33..] : null;
        if (!Guid.TryParse(dash == 32 ? id[..32] : id, out var itemId)) throw new ArgumentException($"not an Asubz subtitle id: {id}", nameof(id));
        // the user asked for this language: a subtitle of ours deleted earlier no longer keeps it from being made
        if (lang is not null && _library.GetItemById(itemId) is { } asked)
            foreach (var v in ItemRefresher.WithVersions(asked, _library))
                _generator.Generated.ForgetDeleted(v.Path, lang);
        var why = await _auto.GenerateNowAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (why is not null) throw new InvalidOperationException($"Asubz could not start: {why}");
        _log.LogInformation("Asubz: queued from the subtitle search dialog: {Item}", _library.GetItemById(itemId)?.Path ?? id);
        throw new SubtitleQueuedException("Asubz is making these subtitles in the background (not an error: Jellyfin reports every " +
            "subtitle that is not handed over at once this way); they appear in the video's subtitles when done");
    }
}
