using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Asubz.Plugin.Services;

/// <summary>Which libraries Asubz works in (as Subtitles on Demand and Bazarr+ let you choose per library).</summary>
public static class Libraries
{
    /// <summary>False when every library the item belongs to is turned off on the settings page.</summary>
    public static bool Included(BaseItem item, ILibraryManager library, IReadOnlyCollection<string>? excluded)
    {
        if (excluded is not { Count: > 0 }) return true;
        List<Folder> folders;
        try { folders = library.GetCollectionFolders(item); }
        catch (Exception e) when (e is not OperationCanceledException) { return true; }   // unknown: don't lose work over it
        return Included(folders.Select(f => f.Id), excluded);
    }

    public static bool Included(IEnumerable<Guid> libraryIds, IReadOnlyCollection<string> excluded)
    {
        var ids = libraryIds.ToList();
        if (ids.Count == 0) return true;
        var off = excluded.Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).ToHashSet();
        return ids.Any(id => !off.Contains(id));
    }
}
