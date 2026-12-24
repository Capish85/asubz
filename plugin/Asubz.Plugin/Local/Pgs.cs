namespace Asubz.Plugin.Local;

/// <summary>Blu-ray image subtitles (PGS, a .sup stream as ffmpeg copies it out): each shown subtitle as a grey image
/// with its exact start and end. The text in the images is read with <see cref="ScreenText"/>.</summary>
public static class Pgs
{
    /// <summary>One subtitle on screen: a grey image (light text on black, 1 byte a pixel) of the area its objects cover.</summary>
    public sealed record Picture(double Start, double End, int Width, int Height, byte[] Grey);

    private sealed class Obj { public int Width, Height; public List<byte> Data = new(); }

    /// <summary>A subtitle with no end (the stream stops) stays up this long.</summary>
    public const double LastFor = 5;

    public static List<Picture> Read(byte[] sup)
    {
        var res = new List<Picture>();
        var palette = new (byte Y, byte A)[256];
        var objects = new Dictionary<int, Obj>();
        double? openAt = null;
        List<(int Id, int X, int Y)>? openSet = null;
        var openObjects = new Dictionary<int, Obj>();
        var openPalette = palette;
        var pos = 0;
        while (pos + 13 <= sup.Length)
        {
            if (sup[pos] != 0x50 || sup[pos + 1] != 0x47) { pos++; continue; }   // resync on damage
            var pts = (uint)(sup[pos + 2] << 24 | sup[pos + 3] << 16 | sup[pos + 4] << 8 | sup[pos + 5]) / 90000.0;
            int type = sup[pos + 10], size = sup[pos + 11] << 8 | sup[pos + 12];
            var d = pos + 13;
            if (d + size > sup.Length) break;
            switch (type)
            {
                case 0x16:   // presentation composition: what is on screen from now on
                {
                    if (size < 11) break;
                    var n = sup[d + 10];
                    var set = new List<(int, int, int)>();
                    var o = d + 11;
                    for (var i = 0; i < n && o + 8 <= d + size; i++)
                    {
                        int id = sup[o] << 8 | sup[o + 1], flags = sup[o + 3], x = sup[o + 4] << 8 | sup[o + 5], y = sup[o + 6] << 8 | sup[o + 7];
                        set.Add((id, x, y));
                        o += (flags & 0x80) != 0 ? 16 : 8;
                    }
                    if (openAt is { } at && openSet is { Count: > 0 } && pts > at)
                        Add(res, at, pts, openSet, openObjects, openPalette);
                    if ((sup[d + 7] & 0xC0) != 0) objects.Clear();   // epoch start / acquisition point: objects follow anew
                    openAt = null; openSet = null;
                    if (set.Count > 0) { openAt = pts; openSet = set; }
                    break;
                }
                case 0x14:   // palette
                {
                    var p = (((byte, byte)[])palette.Clone());
                    for (var o = d + 2; o + 5 <= d + size; o += 5) p[sup[o]] = (sup[o + 1], sup[o + 4]);
                    palette = p;
                    break;
                }
                case 0x15:   // object (image), maybe in fragments
                {
                    if (size < 4) break;
                    int id = sup[d] << 8 | sup[d + 1], seq = sup[d + 3];
                    var o = d + 4;
                    if ((seq & 0x80) != 0)
                    {
                        if (size < 11) break;
                        var obj = new Obj { Width = sup[d + 7] << 8 | sup[d + 8], Height = sup[d + 9] << 8 | sup[d + 10] };
                        objects[id] = obj;
                        o = d + 11;
                    }
                    if (objects.TryGetValue(id, out var cur)) for (var i = o; i < d + size; i++) cur.Data.Add(sup[i]);
                    break;
                }
                case 0x80:   // end of display set: the objects and palette of the open subtitle are now complete
                    if (openAt is not null) { openObjects = new Dictionary<int, Obj>(objects); openPalette = palette; }
                    break;
            }
            pos = d + size;
        }
        if (openAt is { } last && openSet is { Count: > 0 }) Add(res, last, last + LastFor, openSet, openObjects, openPalette);
        return res;
    }

    private static void Add(List<Picture> res, double start, double end, List<(int Id, int X, int Y)> set, Dictionary<int, Obj> objects, (byte Y, byte A)[] palette)
    {
        var parts = set.Where(s => objects.ContainsKey(s.Id) && objects[s.Id].Width > 0 && objects[s.Id].Height > 0).ToList();
        if (parts.Count == 0) return;
        int x1 = parts.Min(p => p.X), y1 = parts.Min(p => p.Y);
        int x2 = parts.Max(p => p.X + objects[p.Id].Width), y2 = parts.Max(p => p.Y + objects[p.Id].Height);
        int w = x2 - x1, h = y2 - y1;
        if (w <= 0 || h <= 0 || (long)w * h > 4096L * 2160) return;
        var grey = new byte[w * h];
        foreach (var (id, px, py) in parts)
        {
            var o = objects[id];
            var idx = Decode(o.Data, o.Width, o.Height);
            for (var y = 0; y < o.Height; y++)
                for (var x = 0; x < o.Width; x++)
                {
                    var (yy, a) = palette[idx[y * o.Width + x]];
                    // a subtitle's colours drawn over black: brightness times opacity, the Y of BT.709 video range
                    var v = Math.Clamp((yy - 16) * 255 / 219, 0, 255) * a / 255;
                    grey[(py - y1 + y) * w + (px - x1 + x)] = (byte)v;
                }
        }
        res.Add(new Picture(start, end, w, h, grey));
    }

    /// <summary>PGS run-length decoding to palette indices.</summary>
    public static byte[] Decode(List<byte> data, int width, int height)
    {
        var px = new byte[width * height];
        int i = 0, x = 0, y = 0;
        void Put(int n, byte c)
        {
            for (var k = 0; k < n && y < height; k++)
            {
                if (x < width) px[y * width + x] = c;
                x++;
            }
        }
        while (i < data.Count && y < height)
        {
            var b = data[i++];
            if (b != 0) { Put(1, b); continue; }
            if (i >= data.Count) break;
            var f = data[i++];
            if (f == 0) { x = 0; y++; continue; }   // end of line
            var n = f & 0x3F;
            if ((f & 0x40) != 0 && i < data.Count) n = n << 8 | data[i++];
            byte c = 0;
            if ((f & 0x80) != 0 && i < data.Count) c = data[i++];
            Put(n, c);
        }
        return px;
    }

    /// <summary>The picture as BGR with a margin of black around it, the way <see cref="ScreenText"/> reads best (text not
    /// touching the edge), scaled so a line of text is about 40 pixels high when the picture is from a 1080p video.</summary>
    public static (byte[] Bgr, int Width, int Height) ForReading(Picture p, double scale = 0.5, int margin = 16)
    {
        int w = Math.Max(1, (int)(p.Width * scale)) + 2 * margin, h = Math.Max(1, (int)(p.Height * scale)) + 2 * margin;
        var bgr = new byte[w * h * 3];
        for (var y = margin; y < h - margin; y++)
            for (var x = margin; x < w - margin; x++)
            {
                int sx = Math.Min(p.Width - 1, (int)((x - margin) / scale)), sy = Math.Min(p.Height - 1, (int)((y - margin) / scale));
                var v = p.Grey[sy * p.Width + sx];
                var i = (y * w + x) * 3;
                bgr[i] = bgr[i + 1] = bgr[i + 2] = v;
            }
        return (bgr, w, h);
    }
}
