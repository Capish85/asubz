using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Asubz.Plugin.Services;

/// <summary>Makes Jellyfin pick up new subtitle files of one item (instead of scanning the whole library each time).</summary>
public sealed class ItemRefresher
{
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fs;

    public ItemRefresher(IProviderManager providers, IFileSystem fs) { _providers = providers; _fs = fs; }

    /// <summary>Queues the refresh. Never throws: it comes after the subtitles are written, and a refresh Jellyfin refused
    /// counted the finished video as failed (the nightly count, the queue's "auto-processing failed"; run 324). The files
    /// are there either way and Jellyfin's next scan lists them.</summary>
    public void Refresh(BaseItem item) => Queue(item, new MetadataRefreshOptions(new DirectoryService(_fs))
        {
            MetadataRefreshMode = MetadataRefreshMode.Default,
            ImageRefreshMode = MetadataRefreshMode.None,
        }, RefreshPriority.High);

    private void Queue(BaseItem item, MetadataRefreshOptions options, RefreshPriority priority)
    {
        try { _providers.QueueRefresh(item.Id, options, priority); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Logging.AsubzLog.Instance?.Warn($"Asubz: {item.Path}: Jellyfin didn't take the refresh ({e.Message}); its next scan lists the new files");
        }
    }

    /// <summary>Has Jellyfin read the video file again (its streams), keeping the metadata and images it has: Jellyfin's
    /// "search for missing metadata". For a video Jellyfin lists no streams for: the usual refresh only reads a file again
    /// when it changed, so such a video was passed over every night (run 264).</summary>
    public void ReadAgain(BaseItem item) => Queue(item, new MetadataRefreshOptions(new DirectoryService(_fs))
        {
            MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
            ImageRefreshMode = MetadataRefreshMode.None,
            ReplaceAllMetadata = false,
            ReplaceAllImages = false,
        }, RefreshPriority.Normal);

    /// <summary>The item and its other versions (e.g. "Film - 1080p.mkv" and "Film - 4K.mkv" shown as one movie).</summary>
    public static IEnumerable<BaseItem> WithVersions(BaseItem item, ILibraryManager library)
    {
        yield return item;
        if (item is not Video v) yield break;
        var seen = new HashSet<Guid> { item.Id };
        foreach (var path in v.LocalAlternateVersions ?? Array.Empty<string>())
            if (Quiet(() => library.FindByPath(path, false)) is { } alt && seen.Add(alt.Id)) yield return alt;
        foreach (var link in v.LinkedAlternateVersions ?? Array.Empty<LinkedChild>())
            if (link.ItemId is { } id && seen.Add(id) && Quiet(() => library.GetItemById(id)) is { } alt) yield return alt;
    }

    /// <summary>A version Jellyfin can't look up is left out: this runs over the whole library for the nightly task, and
    /// one lookup that threw ended the run before its first video (run 322).</summary>
    private static BaseItem? Quiet(Func<BaseItem?> find)
    {
        try { return find(); }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { return null; }
    }
}
