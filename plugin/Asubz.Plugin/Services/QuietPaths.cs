using MediaBrowser.Controller.Library;

namespace Asubz.Plugin.Services;

/// <summary>Tells Jellyfin's file watcher that a change of ours is finished, a few minutes late. Jellyfin ignores a
/// reported path (and change events for its folder) only for 45 s after "complete", but over a network share the change
/// notifications can come later: after the cleanup deleted 180 subtitles at 15:43:42, events arrived about two minutes
/// later, and because they were in sibling folders (Naruto, One Piece) Jellyfin's watcher rebased its refresh onto their
/// parent, the whole TV library (run 55). Asubz refreshes the videos it changed itself, so nothing is missed.</summary>
public static class QuietPaths
{
    /// <summary>How long after our change the path stays ignored, on top of Jellyfin's own 45 s.</summary>
    public static TimeSpan Hold { get; set; } = TimeSpan.FromMinutes(3);

    public static void Done(ILibraryMonitor? monitor, string path)
    {
        if (monitor is null) return;
        var hold = Hold;
        if (hold <= TimeSpan.Zero) { monitor.ReportFileSystemChangeComplete(path, false); return; }
        _ = Task.Run(async () =>
        {
            await Task.Delay(hold).ConfigureAwait(false);
            try { monitor.ReportFileSystemChangeComplete(path, false); }
            catch (Exception e) when (e is ArgumentException or ObjectDisposedException or InvalidOperationException) { /* shutting down */ }
        });
    }
}
