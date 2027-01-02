using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Logging;

/// <summary>Asubz's own rolling log file, asubz.log in Jellyfin's log folder (as Jellyfink keeps jellyfink.log), so
/// what Asubz did can be followed without digging through the server log. Every Asubz logger writes here as well as
/// to the server log (<see cref="TeeLogger{T}"/>). Asubz logs a few lines per video, so writes are synchronous: a
/// line is on disk when the call returns, and nothing is lost when Jellyfin stops.</summary>
public sealed class AsubzLog
{
    public const string FileName = "asubz.log";

    /// <summary>The log the plugin writes to; null until the plugin knows Jellyfin's log folder.</summary>
    public static AsubzLog? Instance { get; set; }

    /// <summary>UTF-8 without a byte-order mark, like Jellyfin's own logs (a BOM shows up as junk in some viewers).</summary>
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private readonly object _gate = new();
    private long _maxBytes = 5L * 1024 * 1024;
    private int _maxBackups = 2;

    public AsubzLog(string directory)
    {
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, FileName);
    }

    public string FilePath { get; }

    /// <summary>The largest log file the settings may ask for, in MB.</summary>
    public const int MaxSizeMb = 100;

    /// <summary>The most of the log <see cref="All"/> returns, newest kept: it is read into memory, under the lock every
    /// line written waits on.</summary>
    public const long DownloadLimit = 64L * 1024 * 1024;

    /// <summary>Limits from the settings: the file rolls to asubz.log.1 (.2, …) past <paramref name="maxSizeMb"/>.</summary>
    public void Configure(int maxSizeMb, int maxBackups)
    {
        // at most 100 MB a file (run 346): with no ceiling, a large size (2000) kept one file growing for good, and
        // "Download" read all of them into memory
        _maxBytes = Math.Clamp(maxSizeMb, 1, MaxSizeMb) * 1024L * 1024L;
        _maxBackups = Math.Clamp(maxBackups, 0, 20);
    }

    public void Info(string message) => Write(LogLevel.Information, null, message, null);
    public void Warn(string message, Exception? ex = null) => Write(LogLevel.Warning, null, message, ex);
    public void Error(string message, Exception? ex = null) => Write(LogLevel.Error, null, message, ex);

    /// <summary>One line: local time with offset (as in Jellyfin's own log, so the two line up), level, source.</summary>
    public void Write(LogLevel level, string? source, string message, Exception? ex)
    {
        if (message.StartsWith("Asubz: ", StringComparison.Ordinal)) message = message["Asubz: ".Length..];   // the whole file is Asubz
        var line = new StringBuilder()
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(" [").Append(Level(level)).Append("] ");
        if (!string.IsNullOrEmpty(source)) line.Append(source).Append(": ");
        line.Append(message.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " | ", StringComparison.Ordinal));
        for (var e = ex; e is not null; e = e.InnerException)
            line.Append(" | ").Append(e.GetType().Name).Append(": ").Append(e.Message.ReplaceLineEndings(" "));
        line.Append(Environment.NewLine);
        lock (_gate)
        {
            // a roll can fail while another program has the file open without delete sharing (a log viewer
            // or editor on Windows); the line still goes into the current file then
            try { Roll(); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            try { File.AppendAllText(FilePath, line.ToString(), Utf8); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                // logging must never break the work it describes
            }
        }
    }

    private static string Level(LogLevel l) => l switch
    {
        LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF",
        LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "CRT",
    };

    private void Roll()
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists || info.Length < _maxBytes) return;
        // backups past the limit (it was lowered since) would stay forever (run 196)
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(FilePath)!, FileName + ".*"))
            if (int.TryParse(Path.GetExtension(f).TrimStart('.'), out var n) && n > _maxBackups) File.Delete(f);
        if (_maxBackups == 0) { File.Delete(FilePath); return; }
        // The current file is moved aside first: when another program holds it open, that fails before any backup moved.
        // Run 206: the backups were shifted first and the last move failed, so every further line shifted them again and
        // after a few lines with the log open in a viewer all of them were gone. A file left aside by a failed shift is
        // finished at the next roll.
        var aside = FilePath + ".rolling";
        if (!File.Exists(aside)) File.Move(FilePath, aside);
        File.Delete(FilePath + "." + _maxBackups);
        for (var i = _maxBackups - 1; i >= 1; i--)
            if (File.Exists(FilePath + "." + i)) File.Move(FilePath + "." + i, FilePath + "." + (i + 1));
        File.Move(aside, FilePath + ".1");
    }

    /// <summary>The last <paramref name="maxLines"/> lines (at most the last 256 KB of the file), for the settings page.</summary>
    public string Tail(int maxLines = 300)
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath)) return string.Empty;
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - 256 * 1024);
            fs.Seek(start, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            if (start > 0) sr.ReadLine();   // a partial first line
            var lines = sr.ReadToEnd().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            return string.Join("\n", lines.Length > maxLines ? lines[^maxLines..] : lines);
        }
    }

    /// <summary>The whole log for a download: the rolled files oldest first (asubz.log.3, .2, .1), then asubz.log
    /// (run 315: "Download" gave only the last 300 lines the page shows).</summary>
    public string All(long limit = DownloadLimit)
    {
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            var rolled = Directory.EnumerateFiles(dir, FileName + ".*")
                .Select(f => (Path: f, N: int.TryParse(Path.GetExtension(f).TrimStart('.'), out var n) ? n : 0))
                .Where(x => x.N > 0).OrderByDescending(x => x.N).Select(x => x.Path).ToList();
            if (File.Exists(FilePath)) rolled.Add(FilePath);
            // only the newest `limit` bytes: the files are taken from the newest back, the oldest one kept perhaps from
            // a line in its middle (run 346)
            var parts = new List<string>();
            long left = limit;
            var cut = false;
            for (var i = rolled.Count - 1; i >= 0 && left > 0; i--)
            {
                using var fs = new FileStream(rolled[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var start = Math.Max(0, fs.Length - left);
                left -= fs.Length - start;
                fs.Seek(start, SeekOrigin.Begin);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                if (start > 0) { sr.ReadLine(); cut = true; }
                parts.Add(sr.ReadToEnd());
                if (left <= 0 && i > 0) cut = true;
            }
            parts.Reverse();
            var text = string.Concat(parts);
            return cut ? $"(older lines left out: the download holds the newest {limit / 1048576} MB of the log)\n" + text : text;
        }
    }

    /// <summary>Empties the log and deletes its rolled files.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                File.WriteAllText(FilePath, string.Empty);
                foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(FilePath)!, FileName + ".*"))
                    if (int.TryParse(Path.GetExtension(f).TrimStart('.'), out _)) File.Delete(f);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                // best effort
            }
        }
    }
}

/// <summary>An Asubz class's logger: writes to Jellyfin's server log as before, and Information and above also to
/// asubz.log.</summary>
public sealed class TeeLogger<T> : ILogger<T>
{
    private readonly ILogger _inner;
    private readonly string _source = typeof(T).Name;

    public TeeLogger(ILoggerFactory factory) => _inner = factory.CreateLogger<T>();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => _inner.IsEnabled(logLevel) || logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (_inner.IsEnabled(logLevel)) _inner.Log(logLevel, eventId, state, exception, formatter);
        if (logLevel >= LogLevel.Information && logLevel != LogLevel.None)
            AsubzLog.Instance?.Write(logLevel, _source, formatter(state, exception), exception);
    }
}
