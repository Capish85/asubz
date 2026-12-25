using Asubz.Plugin.Local;
using Xunit;

namespace Asubz.Plugin.Tests;

/// <summary>The parts of the Cohere Transcribe 2 recogniser ported from the transformers processor, checked against
/// values the Python code gives for the same inputs (engine/export, transformers 5.27.1).</summary>
public class CohereAsrTests
{
    [Fact]
    public void Word_boundaries_are_placed_as_the_processor_places_them()
    {
        double[] s = { -0.669779, -0.050805, -1.936834, -0.052716, -1.165292, -0.859612, -0.189101, -0.893553, -0.598576, -3.591422, -0.283009, -0.61963, -1.109476, -0.237713, -1.19338, -0.790765, -2.009604, -0.908538, -1.592309, -1.338216, -0.287196, -1.271507, -0.723213, -0.019451, -0.039097, -0.321873, -0.613917, -1.284131, -1.828515, -0.030536, -0.661516, -2.155324, -0.472423, -0.252723, -0.489385, -0.086323, -3.229106, -0.637544, -0.777974, -2.774998, -0.444214, -0.159426, -0.52266, -1.346699, -0.174494, -0.674334, -0.671603, -0.28365, -1.91107, -0.198906, -0.38084, -0.239404, -1.652261, -0.220193, -1.653787, -2.506507, -0.156388, -0.149332, -0.131776, -0.750968 };
        double[] e = { -1.294451, -4.948812, -0.437388, -0.32863, -0.179642, -1.266282, -1.536103, -0.447332, -0.216845, -0.037005, -1.893627, -0.729371, -0.111249, -0.861053, -0.528477, -3.709463, -0.395327, -0.084373, -0.190162, -0.12158, -0.414977, -1.404245, -0.263293, -1.552704, -0.184795, -2.769108, -0.191781, -1.804801, -0.980437, -1.14968, -0.369128, -1.722764, -0.925694, -5.145666, -1.337524, -0.864674, -2.24506, -0.457032, -0.966468, -0.321178, -0.424853, -0.841121, -0.142347, -0.458652, -0.210382, -1.073545, -0.609414, -1.628127, -0.003866, -1.413808, -1.359195, -2.614695, -1.355559, -0.270329, -0.359689, -2.050479, -0.977532, -0.865309, -0.407992, -0.785418 };
        var got = CohereAsr.PlaceBoundaries(s, e, new() { (5, 12), (14, 25), (30, 41), (45, 52) }, 6, 0.05, 3);
        Assert.Equal(new List<(int, int)> { (3, 12), (13, 24), (29, 42), (44, 48) }, got);
    }

    [Fact]
    public void Boundaries_that_cannot_fit_give_null()
    {
        var s = new double[20]; var e = new double[20];
        // three words of at least 8 frames each, all anchored in the first 10 frames with a window of 2
        Assert.Null(CohereAsr.PlaceBoundaries(s, e, new() { (0, 3), (3, 6), (6, 9) }, 2, 0.05, 8));
    }

    [Fact]
    public void Forced_alignment_matches_torchaudio()
    {
        double[][] lp =
        {
            new[] { -1.4965381622314453, -0.6384900808334351, -3.6871137619018555, -4.62865686416626, -1.5455487966537476 },
            new[] { -0.20369602739810944, -3.752518653869629, -4.002289772033691, -2.1626248359680176, -3.592315435409546 },
            new[] { -2.1151325702667236, -1.9572246074676514, -1.0771050453186035, -2.0144095420837402, -1.3312243223190308 },
            new[] { -1.3965568542480469, -2.06469464302063, -1.539849877357483, -2.1704232692718506, -1.2135086059570312 },
            new[] { -3.0479533672332764, -3.016981363296509, -0.46712514758110046, -1.977271318435669, -1.9779890775680542 },
            new[] { -1.2762454748153687, -2.208638906478882, -2.016317367553711, -1.362633228302002, -1.5053660869598389 },
            new[] { -2.526149272918701, -0.5335099697113037, -1.9572875499725342, -2.422931432723999, -2.2673277854919434 },
            new[] { -2.3875515460968018, -0.36970582604408264, -3.172542095184326, -1.8369301557540894, -4.134830474853516 },
            new[] { -1.7999157905578613, -0.8987824320793152, -2.0350122451782227, -2.427703857421875, -1.5668377876281738 },
            new[] { -1.8594002723693848, -1.8958944082260132, -0.5870780944824219, -2.350384473800659, -3.1519620418548584 },
            new[] { -1.7526681423187256, -1.6991875171661377, -1.5179516077041626, -1.6567168235778809, -1.4527230262756348 },
            new[] { -3.3281283378601074, -0.8276492357254028, -2.2320175170898438, -2.8304367065429688, -1.0195269584655762 },
        };
        var path = Ctc.ForcedAlign(lp, new[] { 1, 2, 2, 3 }, 0);
        Assert.Equal(new[] { 1, 0, 2, 2, 2, 0, 0, 0, 0, 2, 2, 3 }, path);
        Assert.Equal(new List<(int, int, int)> { (1, 0, 1), (2, 2, 5), (2, 9, 11), (3, 11, 12) }, Ctc.Spans(path!, 0));
    }

    [Fact]
    public void Labels_that_cannot_fit_the_frames_give_null()
    {
        var lp = new[] { new[] { -0.1, -2.0 }, new[] { -0.1, -2.0 } };
        Assert.Null(Ctc.ForcedAlign(lp, new[] { 1, 1, 1 }, 0));   // 1 _ 1 _ 1 needs five frames
    }

    [EnvFact("ASUBZ_COHERE_ALIGN_TOKENIZER")]
    public void Alignment_labels_match_the_processor()
    {
        var path = Environment.GetEnvironmentVariable("ASUBZ_COHERE_ALIGN_TOKENIZER");
        if (path is null) return;   // set to the model's alignment_tokenizer/tokenizer.json to run
        var bpe = Bpe.Load(path);
        var cases = new (string Word, int[] Labels)[]
        {
            ("Hello,", new[] { 278, 1826 }), ("don't", new[] { 7085 }), ("3.5", new[] { 6263, 4511 }), ("naïve", new[] { 690, 13177, 322 }),
            ("U.S.", new[] { 559 }), ("—", System.Array.Empty<int>()), ("Ståhl", new[] { 350, 196, 166, 3412 }),
            ("café!", new[] { 1260, 12487, 12502 }), ("42nd", new[] { 1130, 4101, 286 }),
        };
        foreach (var (word, labels) in cases) Assert.True(labels.SequenceEqual(bpe.Labels(word)), $"{word}: {string.Join(',', bpe.Labels(word))}");
    }

    /// <summary>The first-run path: a folder as <see cref="ModelStore"/> downloads it → weights rebuilt (SHA-256 checked)
    /// → the recogniser loads and hears speech. Set ASUBZ_COHERE_OFFICIAL_DIR to a folder holding the official files
    /// (model.safetensors, tokenizer.json, alignment_tokenizer.json) and ASUBZ_TEST_WAV to a 16 kHz mono WAV.</summary>
    [EnvFact("ASUBZ_COHERE_OFFICIAL_DIR", "ASUBZ_TEST_WAV")]
    public void Weights_rebuilt_from_the_official_file_load_and_transcribe()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_COHERE_OFFICIAL_DIR");
        var wav = Environment.GetEnvironmentVariable("ASUBZ_TEST_WAV");
        if (dir is null || wav is null) return;
        var log = new List<string>();
        CohereModel.Prepare(dir, log.Add);
        Assert.True(CohereModel.IsBuilt(dir));
        CohereModel.Prepare(dir, log.Add);   // nothing left to build
        Assert.True(log.Count <= 2);
        using var tr = new LocalTranscriber(dir, Math.Max(1, Environment.ProcessorCount / 2));
        var pcm = Wav.ReadMono16k(wav);
        var minute = pcm.Length > 16000 * 120 ? pcm[(16000 * 60)..(16000 * 120)] : pcm;   // past a title sequence
        var words = tr.TranscribeWords(minute, null, default);
        Assert.True(words.Count > 20, $"{words.Count} words");
        Assert.All(words, w => Assert.True(w.End >= w.Start && w.Start >= 0));
        Assert.True(words.Zip(words.Skip(1)).All(p => p.First.Start <= p.Second.Start));
    }

    /// <summary>Run 143: chunks decoded in one batch give the same words and times as one at a time (only confidences
    /// may differ in the last digits), including chunks of different lengths that end at different steps.
    /// ASUBZ_COHERE_OFFICIAL_DIR: a prepared Cohere folder; ASUBZ_TEST_WAV: a 16 kHz mono WAV of a minute or more.</summary>
    [EnvFact("ASUBZ_COHERE_OFFICIAL_DIR", "ASUBZ_TEST_WAV")]
    public void Chunks_decoded_together_match_one_at_a_time()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_COHERE_OFFICIAL_DIR")!;
        CohereModel.Prepare(dir);
        var pcm = Wav.ReadMono16k(Environment.GetEnvironmentVariable("ASUBZ_TEST_WAV")!);
        float[] Cut(double a, double b) => pcm.Skip((int)(a * 16000)).Take((int)((b - a) * 16000)).Select(x => x / 32768f).ToArray();
        var end = Math.Min(60, pcm.Length / 16000.0);   // three chunks of different lengths within the audio
        var chunks = new[] { Cut(0, end * 0.45), Cut(end * 0.45, end * 0.6), Cut(end * 0.6, end), Array.Empty<float>() };
        using var asr = new CohereAsr(dir, Assets_Read("nemo128.onnx"), 4);
        var batch = asr.RecognizeBatch(chunks);
        for (var i = 0; i < chunks.Length; i++)
        {
            var one = asr.Recognize(chunks[i]);
            Assert.Equal(one.Text, batch[i].Text);
            Assert.Equal(one.Words.Select(w => (w.Text, w.Start, w.End)), batch[i].Words.Select(w => (w.Text, w.Start, w.End)));
            Assert.All(one.TokenProbs.Zip(batch[i].TokenProbs), p => Assert.InRange(Math.Abs(p.First - p.Second), 0, 1e-4));
        }
        Assert.Contains(batch, b => b.Words.Count > 5);
        Assert.Empty(batch[3].Words);   // no audio: nothing, as alone (not another chunk's words)
        Assert.Equal("", batch[3].Text);
    }

    private static byte[] Assets_Read(string name)
    {
        var asm = typeof(CohereAsr).Assembly;
        using var st = asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(n => n.EndsWith("." + name)))!;
        using var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray();
    }

    [Fact]
    public void A_damaged_rebuilt_weight_file_is_removed_and_a_missing_one_ignored()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-cohere-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "encoder.weights"), new byte[] { 1, 2, 3 });
            Assert.Equal(new[] { "encoder.weights" }, CohereModel.RemoveDamagedBuilt(dir));
            Assert.False(File.Exists(Path.Combine(dir, "encoder.weights")));
            Assert.Empty(CohereModel.RemoveDamagedBuilt(dir));
            Assert.False(CohereModel.IsBuilt(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_disk_is_checked_for_the_download_and_the_rebuilt_weights_before_anything_is_fetched()
    {
        var root = Directory.CreateTempSubdirectory("asubz-models-").FullName;
        try
        {
            var store = new ModelStore(root, new HttpClient(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            var need = CohereModel.Files.TotalBytes + CohereModel.BuiltBytes;
            // room for the 910 MB download but not the 1.8 GB built from it: refused up front
            var why = Services.SubtitleGenerator.CohereDiskShortfall(store, _ => CohereModel.Files.TotalBytes + ModelStore.DiskMargin + 1);
            Assert.Contains("not enough disk space", why);
            Assert.Contains($"{need / 1048576 + 1} MB", why);
            Assert.Null(Services.SubtitleGenerator.CohereDiskShortfall(store, _ => need + ModelStore.DiskMargin));
            Assert.Null(Services.SubtitleGenerator.CohereDiskShortfall(store, _ => null));   // can't tell: let the download's own check decide
            Assert.Equal(CohereModel.BuiltBytes, CohereModel.MissingBuiltBytes(store.DirOf(CohereModel.Files)));
            Assert.Equal(CohereModel.Files.TotalBytes, store.MissingBytes(CohereModel.Files));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_failed_build_leaves_no_temporary_file()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-cohere-").FullName;
        try
        {
            // a "model.safetensors" with an empty header: the build fails at the first weight
            var header = System.Text.Encoding.UTF8.GetBytes("{}");
            File.WriteAllBytes(Path.Combine(dir, "model.safetensors"), BitConverter.GetBytes((long)header.Length).Concat(header).ToArray());
            Assert.Throws<InvalidDataException>(() => CohereModel.Prepare(dir));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.False(CohereModel.IsBuilt(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_word_held_through_music_is_cut_to_a_spoken_length()
    {
        Assert.Equal(64.0 + 1.5, CohereAsr.CapLength(new Word(64.0, 78.6, "Yahoo!")).End, 6);   // 5 letters
        Assert.Equal(1.1, CohereAsr.CapLength(new Word(0, 2.8, "Mmm.")).End, 6);
        Assert.Equal(1.0, CohereAsr.CapLength(new Word(0, 2.8, "Oh.")).End, 6);                   // at least 1 s
        Assert.Equal(1.42, CohereAsr.CapLength(new Word(0, 1.42, "2999.")).End, 6);              // numbers take longer to say
        Assert.Equal(3.0, CohereAsr.CapLength(new Word(0, 9, "internationalisation")).End, 6);  // at most 3 s
        var ok = new Word(1, 1.3, "fine", 1, 0.9);
        Assert.Equal(ok, CohereAsr.CapLength(ok));
    }
}
