using System.Text;
using Asubz.Plugin.Local;
using Xunit;

/// <summary>Deep-dive run 1: built-in speech path (junk filter, WAV reader, native loader).</summary>
public class DeepDive1Tests
{
    [Theory]
    [InlineData("Thanks for watching!", true)]
    [InlineData(" Subtitles by the Amara.org community", true)]
    [InlineData("thanks for watching. Bye.", true)]
    [InlineData("Thanks for watching the kids last night, I owe you one.", false)]
    [InlineData("I read the subtitles by myself because the dub was awful.", false)]
    [InlineData("We should go home now.", false)]
    public void Junk_filter_drops_credit_lines_but_not_dialogue_that_contains_the_phrase(string text, bool junk) =>
        Assert.Equal(junk, LocalTranscriber.IsJunkChunk(text));

    private static string WriteWav(Action<BinaryWriter> chunks)
    {
        var path = Path.Combine(Path.GetTempPath(), $"asubz-dd1-{Guid.NewGuid():N}.wav");
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(0); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        chunks(bw);
        return path;
    }

    private static void Fmt(BinaryWriter bw)
    {
        bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16);
        bw.Write((short)1); bw.Write((short)1); bw.Write(16000); bw.Write(32000); bw.Write((short)2); bw.Write((short)16);
    }

    private static void Data(BinaryWriter bw, params short[] s)
    {
        bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(s.Length * 2);
        foreach (var x in s) bw.Write(x);
    }

    [Fact]
    public void Wav_reader_skips_a_chunk_whose_id_is_not_valid_UTF8()
    {
        var path = WriteWav(bw =>
        {
            Fmt(bw);
            bw.Write(new byte[] { 0xC3, 0xFF, 0xE2, 0x80 }); bw.Write(6); bw.Write(new byte[6]);   // binary chunk id
            Data(bw, 1, -2, 3);
        });
        try { Assert.Equal(new short[] { 1, -2, 3 }, Wav.ReadMono16k(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Wav_reader_rejects_data_before_format()
    {
        var path = WriteWav(bw => { Data(bw, 1, 2); Fmt(bw); });
        try { Assert.Throws<InvalidDataException>(() => Wav.ReadMono16k(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Native_loader_can_be_entered_from_many_threads()
    {
        Parallel.For(0, 16, _ => NativeLoader.Ensure());
        using var vad = new SileroVad(EmbeddedVad());   // ONNX Runtime still loads after concurrent Ensure calls
        Assert.Single(vad.Probabilities(new short[100], CancellationToken.None));
    }

    private static byte[] EmbeddedVad()
    {
        var asm = typeof(LocalTranscriber).Assembly;
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith(".silero_vad_v6.onnx", StringComparison.Ordinal));
        using var st = asm.GetManifestResourceStream(name)!;
        using var ms = new MemoryStream();
        st.CopyTo(ms);
        return ms.ToArray();
    }
}
