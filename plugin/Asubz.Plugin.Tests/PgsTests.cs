using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

public class PgsTests
{
    private static byte[] Seg(double pts, byte type, params byte[] data)
    {
        var t = (uint)(pts * 90000);
        return new byte[] { 0x50, 0x47, (byte)(t >> 24), (byte)(t >> 16), (byte)(t >> 8), (byte)t, 0, 0, 0, 0, type, (byte)(data.Length >> 8), (byte)data.Length }
            .Concat(data).ToArray();
    }

    private static byte[] Pcs(int objects, byte state = 0x80) =>
        new byte[] { 0x07, 0x80, 0x04, 0x38, 0x10, 0, 1, state, 0, 0, (byte)objects }
            .Concat(objects > 0 ? new byte[] { 0, 0, 0, 0, 0x01, 0x00, 0x03, 0x00 } : Array.Empty<byte>()).ToArray();   // object 0 at (256, 768)

    [Fact]
    public void A_subtitle_is_shown_from_its_composition_until_the_next()
    {
        // 3x2 image: row 1 = colour 1, colour 1, colour 0; row 2 = run of 3 × colour 1
        byte[] rle = { 1, 1, 0, 0x01, 0, 0, 0, 0x83, 1, 0, 0 };
        var ods = new byte[] { 0, 0, 0, 0xC0, 0, 0, (byte)(rle.Length + 4), 0, 3, 0, 2 }.Concat(rle).ToArray();
        var sup = Seg(10, 0x16, Pcs(1)).Concat(Seg(10, 0x14, 0, 0, 1, 235, 128, 128, 255)).Concat(Seg(10, 0x15, ods)).Concat(Seg(10, 0x80))
            .Concat(Seg(12.5, 0x16, Pcs(0, 0))).Concat(Seg(12.5, 0x80)).ToArray();
        var p = Assert.Single(Pgs.Read(sup));
        Assert.Equal(10, p.Start, 3); Assert.Equal(12.5, p.End, 3);
        Assert.Equal((3, 2), (p.Width, p.Height));
        Assert.Equal(new byte[] { 255, 255, 0, 255, 255, 255 }, p.Grey);   // white text, black where transparent
        var (bgr, w, h) = Pgs.ForReading(p, scale: 1, margin: 2);
        Assert.Equal((7, 6), (w, h));
        Assert.Equal(255, bgr[(2 * w + 2) * 3]);
        Assert.Equal(0, bgr[0]);
    }

    [Fact]
    public void Damage_and_a_missing_end_do_not_stop_the_reading()
    {
        byte[] rle = { 1, 0, 0 };
        var ods = new byte[] { 0, 0, 0, 0xC0, 0, 0, (byte)(rle.Length + 4), 0, 1, 0, 1 }.Concat(rle).ToArray();
        var sup = new byte[] { 1, 2, 3 }.Concat(Seg(4, 0x16, Pcs(1))).Concat(Seg(4, 0x14, 0, 0, 1, 235, 128, 128, 255)).Concat(Seg(4, 0x15, ods)).Concat(Seg(4, 0x80)).ToArray();
        var p = Assert.Single(Pgs.Read(sup));
        Assert.Equal(4 + Pgs.LastFor, p.End, 3);
    }

    private static MediaStream Sub(int i, string codec, bool forced = false, string? title = null) => new()
    {
        Index = i, Type = MediaStreamType.Subtitle, Language = "eng", Codec = codec, IsForced = forced, Title = title,
    };

    [Fact]
    public void Image_subtitles_are_used_when_there_is_no_english_text_track()
    {
        var media = @"C:\m\Dune.mkv";
        var onlyImages = new[] { Sub(0, "hdmv_pgs_subtitle", title: "English (SDH)") };
        var e = EnglishText.Pick(onlyImages, media, null)!;
        Assert.True(e.Image); Assert.EndsWith("(images)", e.Label);
        Assert.False(EnglishText.Pick(new[] { Sub(0, "PGSSUB"), Sub(1, "subrip") }, media, null)!.Image);   // text first
        Assert.Null(EnglishText.Pick(new[] { Sub(0, "dvd_subtitle") }, media, null));                       // VobSub: not read
        Assert.True(EnglishText.PickForced(new[] { Sub(0, "PGSSUB", forced: true) }, media, null)!.Image);
    }
}
