using Asubz.Plugin.Local;
using Microsoft.ML.OnnxRuntime;
using Xunit;

/// <summary>Run 48: a model file that is the right size but damaged failed to load on every video, and each failure
/// counted against that video. Now the run stops; damaged files are found by their SHA-256 and removed.</summary>
public class DamagedModelTests
{
    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    [Fact]
    public void Damaged_files_are_found_by_hash_and_removed_intact_ones_stay()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-damaged").FullName;
        byte[] good = { 1, 2, 3, 4 }, bad = { 1, 2, 3, 5 };
        File.WriteAllBytes(Path.Combine(dir, "a.onnx"), good);
        File.WriteAllBytes(Path.Combine(dir, "b.onnx"), bad);   // same size, other bytes
        var set = new ModelStore.ModelSet("t", "test model", "https://example.invalid/",
            new[] { new ModelStore.ModelFile("a.onnx", 4, Sha(good)), new ModelStore.ModelFile("b.onnx", 4, Sha(good)), new ModelStore.ModelFile("c.onnx", 4, Sha(good)) });

        Assert.Equal(new[] { "b.onnx" }, ModelStore.RemoveDamaged(dir, set));
        Assert.True(File.Exists(Path.Combine(dir, "a.onnx")));
        Assert.False(File.Exists(Path.Combine(dir, "b.onnx")));
        Assert.Empty(ModelStore.RemoveDamaged(dir, set));   // c.onnx missing: nothing to do
    }

    [Fact]
    public void A_damaged_model_fails_with_the_runtime_error_the_loader_catches()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("asubz-damaged-onnx").FullName, "x.onnx");
        File.WriteAllBytes(path, Enumerable.Range(0, 4096).Select(i => (byte)(i * 37)).ToArray());
        Assert.Throws<OnnxRuntimeException>(() => new InferenceSession(path));
    }
}
