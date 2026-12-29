using System.Text;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 249: correcting a user's English file in place, on random files: only the times change.</summary>
public class RetimePropertyTests
{
    private static readonly string[] Texts = { "Hello.", "Café, señor?", "<i>Wait</i>", "1984", "It's 10:30 now.", "- Who?\n- Me.", "Arrow --> here", "١٢:٣٤:٥٦,٧٨٩ --> nothing", "٠:٠٢:٠٣,٠٠٤ --> ٠:٠٢:٠٥,٠٠٠" };

    [Fact]
    public void Only_the_times_move()
    {
        var rnd = new Random(249);
        for (var run = 0; run < 2000; run++)
        {
            var nl = rnd.Next(2) == 0 ? "\n" : "\r\n";
            var sb = new StringBuilder();
            var t = 0.0;
            var n = rnd.Next(1, 25);
            for (var i = 0; i < n; i++)
            {
                t += rnd.NextDouble() * 4;
                sb.Append(i + 1).Append(nl).Append(Srt.Timestamp(t)).Append(" --> ").Append(Srt.Timestamp(t + 1.5)).Append(nl)
                  .Append(Texts[rnd.Next(Texts.Length)].Replace("\n", nl)).Append(nl).Append(nl);
            }
            var text = sb.ToString();
            var kind = run % 3;
            var bytes = kind switch
            {
                0 => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(),
                1 => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray(),
                _ => Encoding.Latin1.GetBytes(text.Replace("١٢:٣٤:٥٦,٧٨٩", "12:34").Replace("٠:٠٢:٠٣,٠٠٤ --> ٠:٠٢:٠٥,٠٠٠", "x")),
            };
            var r = new SubtitleSync.Result(Math.Round(rnd.NextDouble() * 4 - 2, 2), 1, 0.6, 0.5, 1, 6);
            var outBytes = SubtitleSync.Retime(bytes, r);
            Assert.Equal(bytes.Take(2), outBytes.Take(2));   // the byte-order mark stays
            var before = Srt.Read(Srt.Decode(bytes), sort: false);
            var after = Srt.Read(Srt.Decode(outBytes), sort: false);
            Assert.Equal(before.Select(c => c.Text), after.Select(c => c.Text));
            for (var i = 0; i < before.Count; i++)
                Assert.Equal(Math.Round(Math.Max(0, before[i].Start + r.Shift), 3), after[i].Start, 3);
            // nothing but the time lines differs
            string[] L(byte[] b) => Srt.Decode(b).Split('\n');
            var a = L(bytes); var z = L(outBytes);
            Assert.Equal(a.Length, z.Length);
            for (var i = 0; i < a.Length; i++) if (!a[i].Contains(" --> ") || a[i].StartsWith("Arrow", StringComparison.Ordinal) || a[i].StartsWith("١", StringComparison.Ordinal) || a[i].StartsWith("٠", StringComparison.Ordinal)) Assert.Equal(a[i], z[i]);
        }
    }
}
