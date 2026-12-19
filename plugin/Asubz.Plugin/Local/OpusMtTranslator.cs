namespace Asubz.Plugin.Local;

/// <summary>Batch helpers around <see cref="OpusMt"/>.</summary>
public static class OpusMtTranslator
{
    /// <summary>Translates all texts, batching texts of similar length together (less padding, faster).</summary>
    public static string[] TranslateAll(OpusMt mt, IReadOnlyList<string> texts, int batch, CancellationToken ct, IProgress<double>? progress = null)
    {
        var res = new string[texts.Count];
        var order = Enumerable.Range(0, texts.Count).OrderBy(i => texts[i].Length).ToArray();
        for (var k = 0; k < order.Length; k += batch)
        {
            var idx = order.Skip(k).Take(batch).ToArray();
            var outp = mt.Translate(idx.Select(i => texts[i]).ToArray(), ct);
            for (var j = 0; j < idx.Length; j++) res[idx[j]] = outp[j];
            progress?.Report(Math.Min(1.0, (k + idx.Length) / (double)order.Length));
        }
        return res;
    }
}
