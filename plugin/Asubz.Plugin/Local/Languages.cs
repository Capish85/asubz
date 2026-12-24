namespace Asubz.Plugin.Local;

/// <summary>The subtitle languages Asubz can make: English (from speech) and the translations. Swedish and Spanish have
/// their own settings; the rest are picked under "More languages" (run 117).</summary>
public static class Languages
{
    public sealed record Language(string Code, string Name, string Nllb, string[] Aliases);

    public static readonly Language[] All =
    {
        new("en", "English", "eng_Latn", new[] { "eng", "english" }),
        new("sv", "Swedish", "swe_Latn", new[] { "swe", "sve", "swedish", "svenska" }),
        new("es", "Spanish", "spa_Latn", new[] { "spa", "esp", "spanish", "español", "espanol", "castellano" }),
        new("no", "Norwegian", "nob_Latn", new[] { "nor", "nob", "nb", "nno", "nn", "norwegian", "norsk", "bokmål", "bokmal" }),
        new("da", "Danish", "dan_Latn", new[] { "dan", "danish", "dansk" }),
        new("fi", "Finnish", "fin_Latn", new[] { "fin", "finnish", "suomi" }),
        new("de", "German", "deu_Latn", new[] { "ger", "deu", "german", "deutsch" }),
        new("fr", "French", "fra_Latn", new[] { "fre", "fra", "french", "français", "francais" }),
        new("nl", "Dutch", "nld_Latn", new[] { "dut", "nld", "dutch", "nederlands", "flemish", "vlaams" }),
        new("it", "Italian", "ita_Latn", new[] { "ita", "italian", "italiano" }),
    };

    /// <summary>The ones picked under "More languages" (all but English, Swedish and Spanish).</summary>
    public static IEnumerable<Language> More => All.Skip(3);

    public static Language? Find(string? code) => All.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    public static string Name(string code) => Find(code)?.Name ?? code;
}
