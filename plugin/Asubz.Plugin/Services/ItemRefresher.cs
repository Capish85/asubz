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

    public void Refresh(BaseItem item) =>
        _providers.QueueRefresh(item.Id, new MetadataRefreshOptions(new DirectoryService(_fs))
        {
            MetadataRefreshMode = MetadataRefreshMode.Default,
            ImageRefreshMode = MetadataRefreshMode.None,
        }, RefreshPriority.High);

    /// <summary>The item and its other versions (e.g. "Film - 1080p.mkv" and "Film - 4K.mkv" shown as one movie).</summary>
    public static IEnumerable<BaseItem> WithVersions(BaseItem item, ILibraryManager library)
    {
        yield return item;
        if (item is not Video v) yield break;
        var seen = new HashSet<Guid> { item.Id };
        foreach (var path in v.LocalAlternateVersions ?? Array.Empty<string>())
            if (library.FindByPath(path, false) is { } alt && seen.Add(alt.Id)) yield return alt;
        foreach (var link in v.LinkedAlternateVersions ?? Array.Empty<LinkedChild>())
            if (link.ItemId is { } id && seen.Add(id) && library.GetItemById(id) is { } alt) yield return alt;
    }
}
