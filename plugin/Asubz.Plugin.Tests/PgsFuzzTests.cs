using System.Diagnostics;
using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 265: the PGS reader takes bytes straight out of video files; damaged ones must never throw or hang.</summary>
public class PgsFuzzTests
{
    private static byte[] Seg(Random r, uint pts, byte type, byte[] data) =>
        new byte[] { 0x50, 0x47, (byte)(pts >> 24), (byte)(pts >> 16), (byte)(pts >> 8), (byte)pts, 0, 0, 0, 0, type, (byte)(data.Length >> 8), (byte)data.Length }
            .Concat(data).ToArray();

    private static byte[] Bytes(Random r, int n) { var b = new byte[n]; r.NextBytes(b); return b; }

    [Fact]
    public void Random_and_damaged_streams_never_throw()
    {
        var rnd = new Random(265);
        byte[] types = { 0x14, 0x15, 0x16, 0x17, 0x80, 0x00 };
        var sw = Stopwatch.StartNew();
        var made = 0;
        for (var run = 0; run < 1500; run++)
        {
            var parts = new List<byte>();
            var n = rnd.Next(1, 15);
            uint pts = 0;
            for (var i = 0; i < n; i++)
            {
                // a display set: composition, palette, objects, end; mostly well formed, sometimes not
                pts += (uint)rnd.Next(0, 900000);
                var objs = rnd.Next(0, 3);
                var pcs = new List<byte> { 0x07, 0x80, 0x04, 0x38, 0x10, 0, 1, (byte)(rnd.Next(3) == 0 ? 0x80 : rnd.Next(256)), 0, 0, (byte)objs };
                for (var o = 0; o < objs; o++)
                {
                    var crop = rnd.Next(8) == 0;
                    pcs.AddRange(new byte[] { 0, (byte)rnd.Next(3), 0, (byte)(crop ? 0x80 : 0), (byte)rnd.Next(8), (byte)rnd.Next(256), (byte)rnd.Next(5), (byte)rnd.Next(256) });
                    if (crop) pcs.AddRange(Bytes(rnd, 8));
                }
                parts.AddRange(Seg(rnd, pts, 0x16, pcs.ToArray()));
                parts.AddRange(Seg(rnd, pts, 0x14, new byte[] { 0, 0 }.Concat(Bytes(rnd, 5 * rnd.Next(0, 20))).ToArray()));
                for (var o = 0; o < objs + rnd.Next(0, 2); o++)
                {
                    int w = rnd.Next(10) == 0 ? rnd.Next(65536) : rnd.Next(1, 300), h = rnd.Next(10) == 0 ? rnd.Next(65536) : rnd.Next(1, 80);
                    var rle = Bytes(rnd, rnd.Next(0, 4000));
                    var ods = new byte[] { 0, (byte)rnd.Next(3), 0, (byte)(rnd.Next(4) == 0 ? rnd.Next(256) : 0xC0), 0, 0, 0, (byte)(w >> 8), (byte)w, (byte)(h >> 8), (byte)h }.Concat(rle).ToArray();
                    if (ods.Length > 65535) ods = ods.Take(65535).ToArray();
                    if (rnd.Next(10) == 0) ods = ods.Take(rnd.Next(ods.Length + 1)).ToArray();   // cut short
                    parts.AddRange(Seg(rnd, pts, 0x15, ods));
                }
                if (rnd.Next(8) != 0) parts.AddRange(Seg(rnd, pts, 0x80, Array.Empty<byte>()));
                if (rnd.Next(15) == 0) parts.AddRange(Bytes(rnd, rnd.Next(1, 50)));   // garbage between segments
                if (rnd.Next(15) == 0) parts.AddRange(Seg(rnd, pts, types[rnd.Next(types.Length)], Bytes(rnd, rnd.Next(0, 300))));
            }
            var sup = parts.ToArray();
            if (rnd.Next(5) == 0) sup = sup.Take(rnd.Next(sup.Length)).ToArray();   // file cut off
            if (rnd.Next(5) == 0) for (var k = 0; k < 10 && sup.Length > 0; k++) sup[rnd.Next(sup.Length)] = (byte)rnd.Next(256);   // bit rot
            var pics = Pgs.Read(sup);
            made += pics.Count;
            foreach (var p in pics)
            {
                Assert.True(p.End > p.Start, $"{p.Start} → {p.End}");
                Assert.Equal(p.Width * p.Height, p.Grey.Length);
                Assert.True((long)p.Width * p.Height <= 4096L * 2160);
                var (bgr, w, h) = Pgs.ForReading(p);
                Assert.Equal(w * h * 3, bgr.Length);
            }
        }
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), sw.Elapsed.ToString());
        Assert.True(made > 150, $"only {made} pictures: the streams don't reach the decoding");
        for (var run = 0; run < 300; run++) Pgs.Read(Bytes(rnd, rnd.Next(0, 20000)));   // plain noise
    }
}
