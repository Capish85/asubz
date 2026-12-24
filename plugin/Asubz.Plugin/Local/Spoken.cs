namespace Asubz.Plugin.Local;

/// <summary>Languages besides English the built-in engine can transcribe (run 119): Parakeet v3 hears them, and an
/// Opus-MT model turns the transcript into English, from which the other subtitles are translated as usual.</summary>
public static class Spoken
{
    public sealed record Language(string Code, string Name, ModelStore.ModelSet ToEnglish, string[] Aliases);

    public static readonly Language[] All =
    {
        new("sv", "Swedish", ModelStore.OpusSvEn, new[] { "swe", "sve", "swedish", "svenska" }),
        new("da", "Danish", ModelStore.OpusDaEn, new[] { "dan", "danish", "dansk" }),
        new("fi", "Finnish", ModelStore.OpusFiEn, new[] { "fin", "finnish", "suomi" }),
        new("de", "German", ModelStore.OpusDeEn, new[] { "ger", "deu", "german", "deutsch" }),
        new("fr", "French", ModelStore.OpusFrEn, new[] { "fre", "fra", "french", "français", "francais" }),
        new("es", "Spanish", ModelStore.OpusEsEn, new[] { "spa", "esp", "spanish", "español", "espanol", "castellano" }),
        new("it", "Italian", ModelStore.OpusItEn, new[] { "ita", "italian", "italiano" }),
        new("nl", "Dutch", ModelStore.OpusNlEn, new[] { "dut", "nld", "dutch", "nederlands", "flemish" }),
        new("pl", "Polish", ModelStore.OpusPlEn, new[] { "pol", "polish", "polski" }),
        new("ru", "Russian", ModelStore.OpusRuEn, new[] { "rus", "russian", "русский" }),
        new("uk", "Ukrainian", ModelStore.OpusUkEn, new[] { "ukr", "ukrainian", "українська" }),
        new("cs", "Czech", ModelStore.OpusCsEn, new[] { "cze", "ces", "czech", "čeština", "cestina" }),
        new("hu", "Hungarian", ModelStore.OpusHuEn, new[] { "hun", "hungarian", "magyar" }),
        new("et", "Estonian", ModelStore.OpusEtEn, new[] { "est", "estonian", "eesti" }),
    };

    /// <summary>"swe", "sv-SE", "Swedish" → Swedish; null for English, an unknown tag or a language not in the list.</summary>
    public static Language? Find(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim();
        var cut = t.IndexOfAny(new[] { '-', '_', ' ', '(' });
        foreach (var x in cut > 0 ? new[] { t, t[..cut] } : new[] { t })
            if (All.FirstOrDefault(l => l.Code.Equals(x, StringComparison.OrdinalIgnoreCase)
                                        || l.Aliases.Any(a => a.Equals(x, StringComparison.OrdinalIgnoreCase))) is { } hit)
                return hit;
        return null;
    }
}
