using System.Text;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 289: UTF-16 without a byte-order mark read as UTF-8 (a null after every letter), UTF-32 read as UTF-16.</summary>
public class WideEncodingTests
{
    private const string File1 = "1\r\n00:00:01,000 --> 00:00:02,500\r\nCafé, “quoted” – fine…\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nDean? Sam!\r\n";

    public static IEnumerable<object[]> Encodings() => new[]
    {
        new object[] { "utf16le-bom", new UnicodeEncoding(false, true) },
        new object[] { "utf16be-bom", new UnicodeEncoding(true, true) },
        new object[] { "utf16le", new UnicodeEncoding(false, false) },
        new object[] { "utf16be", new UnicodeEncoding(true, false) },
        new object[] { "utf32le-bom", new UTF32Encoding(false, true) },
        new object[] { "utf32be-bom", new UTF32Encoding(true, true) },
    };

    private static byte[] Bytes(Encoding e) => e.GetPreamble().Concat(e.GetBytes(File1)).ToArray();

    [Theory, MemberData(nameof(Encodings))]
    public void Wide_files_are_read(string name, Encoding e)
    {
        var cues = Srt.Read(Srt.Decode(Bytes(e)), sort: false);
        Assert.True(cues.Count == 2, name);
        Assert.Equal("Café, “quoted” – fine…", cues[0].Text);
        Assert.True(Srt.IsUnicode(Bytes(e)), name);
    }

    [Theory, MemberData(nameof(Encodings))]
    public void Wide_files_are_retimed_in_their_own_encoding(string name, Encoding e)
    {
        var before = Bytes(e);
        var after = SubtitleSync.Retime(before, new SubtitleSync.Result(1.5, 1, 0.6, 0.4, 1, 6));
        Assert.True(after.Length == before.Length, name);   // same encoding, mark kept
        var cues = Srt.Read(Srt.Decode(after), sort: false);
        Assert.Equal(2.5, cues[0].Start, 3);
        Assert.Equal("Dean? Sam!", cues[1].Text);
    }

    [Fact]
    public void Ordinary_files_are_not_taken_for_wide_ones()
    {
        Assert.Null(Srt.Wide(Encoding.UTF8.GetBytes(File1)));
        Assert.Null(Srt.Wide(Encoding.Latin1.GetBytes(File1.Replace("“", "\"").Replace("”", "\"").Replace("–", "-").Replace("…", "..."))));
        Assert.Null(Srt.Wide(new byte[] { 0xFF, 0xFE, 0x31 }.Take(1).ToArray()));
        var cues = Srt.Read(Srt.Decode(Encoding.UTF8.GetBytes(File1)), sort: false);
        Assert.Equal(2, cues.Count);
    }
}
