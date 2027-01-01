using System.Globalization;
using System.Text;

namespace Asubz.Plugin.Local;

/// <param name="Pieces">How many speech-model tokens the word was spelled with (1 when unknown).</param>
/// <param name="Prob">The model's confidence in the word: the lowest probability among its pieces.</param>
public readonly record struct Word(double Start, double End, string Text, int Pieces = 1, double Prob = 1);

public sealed class Cue
{
    public Cue(double start, double end, string text) { Start = start; End = end; Text = text; }
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; }
}

/// <summary>Word timings → readable subtitle cues (port of engine/asubz_engine/cues.py, keep the two in step).</summary>
public static class CueBuilder
{
    public const int MaxCharsLine = 42;
    public const double MinDur = 1.0, MaxDur = 7.0, MaxCps = 17.0, Gap = 0.04;
    /// <summary>Lead: a cue shows this long before its first word, like official subtitles (run 35: they lead speech by
    /// ~0.2-0.3 s; the word times themselves match the audio).</summary>
    public const double Lead = 0.20, TailMin = 0.12, TailMax = 0.50;

    private static readonly char[] SentenceEnd = { '.', '?', '!', '…' };

    public static bool Fits(string text)
    {
        if (text.Length <= MaxCharsLine) return true;
        var w = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < w.Length; i++)
            if (string.Join(' ', w[..i]).Length <= MaxCharsLine && string.Join(' ', w[i..]).Length <= MaxCharsLine) return true;
        return false;
    }

    /// <summary>How far past <see cref="MaxCharsLine"/> a speaker's line may run to keep two speakers on lines of their own.</summary>
    public const int SpeakerSlack = 8;

    public static string Wrap(string text)
    {
        var w = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // two speakers ("- Where? - Here."): each turn on its own line when both fit, also when the whole would fit one
        // (run 53: "- Vaknar bara när deras... -\nDeras vampyrkollegor väcker dem.")
        if (w.Length > 2 && w[0] == "-" && w.Count(x => x == "-") == 2)
        {
            var t = Array.IndexOf(w, "-", 1);
            string a1 = string.Join(' ', w[..t]), b1 = string.Join(' ', w[t..]);
            // a few characters over is better than two speakers on one line ("- Är skyddsanordningen fortfarande /
            // aktuell? - Runt klockan.", run 167)
            if (a1.Length <= MaxCharsLine + SpeakerSlack && b1.Length <= MaxCharsLine + SpeakerSlack) return a1 + "\n" + b1;
        }
        if (text.Length <= MaxCharsLine) return text;
        string? best = null; var bestDiff = int.MaxValue;
        for (var i = 1; i < w.Length; i++)
        {
            string a = string.Join(' ', w[..i]), b = string.Join(' ', w[i..]);
            if (a.Length <= MaxCharsLine && b.Length <= MaxCharsLine && Math.Abs(a.Length - b.Length) < bestDiff)
            {
                best = a + "\n" + b; bestDiff = Math.Abs(a.Length - b.Length);
            }
        }
        if (best is not null || w.Length < 2) return best ?? text;
        // too long for two lines (a translation running longer than the English): the most even two lines, never one
        var cut = Enumerable.Range(1, w.Length - 1)
            .MinBy(i => Math.Max(string.Join(' ', w[..i]).Length, string.Join(' ', w[i..]).Length));
        return string.Join(' ', w[..cut]) + "\n" + string.Join(' ', w[cut..]);
    }

    private static string Join(IEnumerable<Word> ws) => string.Join(' ', ws.Select(x => x.Text.Trim())).Trim();

    public static List<Cue> Build(IReadOnlyList<Word> words)
    {
        var cues = new List<Cue>();
        var cur = new List<Word>();

        void Flush()
        {
            if (cur.Count > 0)
            {
                var text = Join(cur);
                if (text.Length > 0) cues.Add(new Cue(cur[0].Start, cur[^1].End, text));
            }
            cur = new List<Word>();
        }

        foreach (var w in words)
        {
            if (cur.Count > 0)
            {
                var pause = w.Start - cur[^1].End;
                var shortCue = cur.Count < 3 && pause < 1.5;   // never strand a one/two-word cue on a short pause
                if ((pause > 0.8 && !shortCue) || !Fits(Join(cur.Append(w))) || (w.End - cur[0].Start) > MaxDur) Flush();
            }
            cur.Add(w);
            var t = w.Text.Trim();
            if (t.Length > 0 && Array.IndexOf(SentenceEnd, t[^1]) >= 0 && (cur[^1].End - cur[0].Start) >= 1.2) Flush();
        }
        Flush();

        // Timing: short lead-in, short tail, extension only up to MinDur or to reading speed within TailMax. No overlaps.
        for (var i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            double speechStart = c.Start, speechEnd = c.End;
            c.Start = Math.Max(speechStart - Lead, i > 0 ? cues[i - 1].End + Gap : 0.0);
            var need = c.Text.Replace('\n', ' ').Length / MaxCps;
            var end = Math.Max(Math.Max(speechEnd + TailMin, c.Start + MinDur), Math.Min(speechEnd + TailMax, c.Start + need));
            end = Math.Min(end, c.Start + MaxDur);
            var last = i + 1 == cues.Count;
            if (!last) end = Math.Min(end, cues[i + 1].Start - Lead - Gap);
            c.End = Math.Max(Math.Max(end, last ? speechEnd : Math.Min(speechEnd, end)), c.Start + 0.3);
            c.Text = Wrap(c.Text);
        }
        return cues;
    }
}

public static class Srt
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Whether the bytes are text in UTF-8 (or carry a UTF-16 byte-order mark), which ffmpeg and
    /// <see cref="Decode"/> read as it is.</summary>
    public static bool IsUnicode(ReadOnlySpan<byte> b)
    {
        if (Wide(b) is not null) return true;
        try { StrictUtf8.GetCharCount(b); return true; } catch (DecoderFallbackException) { return false; }
    }

    /// <summary>A subtitle file's text: UTF-8 or UTF-16 by its byte-order mark, else UTF-8 when it is valid, else
    /// Windows-1252, the encoding of most older English .srt files. Read as UTF-8 their curly quotes, "…", dashes and
    /// accents all became "�" before translating (run 171).</summary>
    public static string Decode(byte[] b)
    {
        if (b.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (Wide(b) is var (enc, skip)) return enc.GetString(b, skip, b.Length - skip);
        if (IsUnicode(b)) return Encoding.UTF8.GetString(b);
        return Windows1252.GetString(b);
    }

    /// <summary>UTF-16 or UTF-32, and the length of its byte-order mark (0 without one), or null. Run 289: UTF-32's mark
    /// starts as UTF-16's does, and was read as UTF-16 (a null after every letter); and UTF-16 without a mark passed as
    /// "valid UTF-8" (its zero bytes are), so no timing was found and the file counted as unreadable. Without a mark it
    /// is told by its zero bytes: in UTF-16 text in a Latin script, every other byte.</summary>
    public static (Encoding Encoding, int Mark)? Wide(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith(new byte[] { 0xFF, 0xFE, 0, 0 })) return (new UTF32Encoding(false, false), 4);
        if (b.StartsWith(new byte[] { 0, 0, 0xFE, 0xFF })) return (new UTF32Encoding(true, false), 4);
        if (b.StartsWith(new byte[] { 0xFF, 0xFE })) return (Encoding.Unicode, 2);
        if (b.StartsWith(new byte[] { 0xFE, 0xFF })) return (Encoding.BigEndianUnicode, 2);
        if (b.Length < 16) return null;
        int pairs = Math.Min(b.Length / 2, 4096), evenZero = 0, oddZero = 0;
        for (var i = 0; i < pairs; i++) { if (b[2 * i] == 0) evenZero++; if (b[2 * i + 1] == 0) oddZero++; }
        if (oddZero > pairs * 0.6 && evenZero < pairs * 0.05) return (Encoding.Unicode, 0);
        if (evenZero > pairs * 0.6 && oddZero < pairs * 0.05) return (Encoding.BigEndianUnicode, 0);
        return null;
    }

    private static Encoding Windows1252
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // idempotent; .NET has only Latin-1 built in
            return Encoding.GetEncoding(1252);
        }
    }

    public static string Timestamp(double t)
    {
        // a time before the start (a shifted or copied line) would come out as "00:00:00,-200", which players reject (run 337)
        var ms = Math.Max(0, (long)Math.Round(t * 1000, MidpointRounding.ToEven));
        var h = ms / 3600000; ms %= 3600000;
        var m = ms / 60000; ms %= 60000;
        var s = ms / 1000; ms %= 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{h:00}:{m:00}:{s:00},{ms:000}");
    }

    private static readonly System.Text.RegularExpressions.Regex Timing = new(
        // [0-9], not \d: \d also matches other scripts' digits, which int.Parse refused, failing the whole video (run 213)
        @"([0-9]{1,3}):([0-9]{1,2}):([0-9]{1,2})[,.]([0-9]{1,3})\s*-->\s*([0-9]{1,3}):([0-9]{1,2}):([0-9]{1,2})[,.]([0-9]{1,3})", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Cues of an SRT file: tolerates a BOM, CRLF, missing or wrong numbers, "." before the milliseconds and blank
    /// lines inside a block (a block runs to the next timing line). Sorted by start.</summary>
    /// <param name="sort">False: in the file's order, for <see cref="Services.SubtitleCheck"/>, which looks for lines out
    /// of order and could never find one in a sorted list (run 220).</param>
    public static List<Cue> Read(string srt, bool sort = true)
    {
        var res = new List<Cue>();
        var lines = srt.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        Cue? cur = null; var text = new List<string>();
        void Flush()
        {
            if (cur is null) return;
            TrimBlank(text);
            // the next block's number: after a blank line, or the number that block should have. Not a line of
            // dialogue that is only a number ("What year?" / "1984"), which used to be dropped (run 59)
            if (text.Count > 0 && IsNumber(text[^1]) && ((text.Count > 1 && text[^2].Trim().Length == 0) || text[^1].Trim() == (res.Count + 2).ToString(CultureInfo.InvariantCulture)))
            {
                text.RemoveAt(text.Count - 1);
                TrimBlank(text);
            }
            cur.Text = string.Join('\n', text.Select(t => t.Trim()).Where(t => t.Length > 0));
            res.Add(cur); text.Clear();
        }
        foreach (var l in lines)
        {
            var m = Timing.Match(l);
            if (m.Success)
            {
                Flush();
                double T(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[g + 1].Value, CultureInfo.InvariantCulture) * 60
                    + int.Parse(m.Groups[g + 2].Value, CultureInfo.InvariantCulture) + int.Parse(m.Groups[g + 3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) / 1000.0;
                cur = new Cue(T(1), T(5), "");
            }
            else if (cur is not null) text.Add(l);
        }
        Flush();
        // stable: cues starting together (a sign at the top, the dialogue below) keep the file's order; List.Sort doesn't
        // past 16 cues (run 213)
        return sort ? res.OrderBy(c => c.Start).ToList() : res;
    }

    private static void TrimBlank(List<string> text)
    {
        while (text.Count > 0 && text[^1].Trim().Length == 0) text.RemoveAt(text.Count - 1);
    }

    private static bool IsNumber(string l) => l.Trim().Length > 0 && l.Trim().All(char.IsDigit);

    /// <summary>SRT text. Cues without text are dropped (an empty text line would end the block early).</summary>
    public static string Write(IEnumerable<Cue> cues)
    {
        var sb = new StringBuilder();
        var n = 0;
        // in start order, always (stable): the check task removes and remakes a file with lines out of order (run 220)
        foreach (var c in cues.OrderBy(c => c.Start))
        {
            var text = string.Join('\n', c.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
            if (text.Length == 0) continue;
            // a line with no length (to the millisecond) shows nothing, and the check task calls the file damaged; one
            // copied from the video's English subtitles came back with every remake (run 241)
            string from = Timestamp(c.Start), to = Timestamp(c.End);
            if (string.CompareOrdinal(to, from) <= 0) continue;
            if (n > 0) sb.Append('\n');
            sb.Append(++n).Append('\n').Append(from).Append(" --> ").Append(to).Append('\n').Append(text).Append('\n');
        }
        return sb.ToString();
    }
}
