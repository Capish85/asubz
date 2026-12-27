using System.Globalization;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 214: on the Swedish server the log read "best +0,08 s, fit 0.73".</summary>
public class SyncNoteTests
{
    [Fact]
    public void The_timing_note_reads_the_same_in_any_server_language()
    {
        var was = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.Equal("timing kept (best +0.08 s, fit 0.73 → 0.73, 6 of 6 samples agree)",
                SubtitleSync.Note(new SubtitleSync.Result(0.08, 1, 0.73, 0.73, 1, 6), corrected: false));
            Assert.Equal("timing corrected by speed ×1.0010, -1.50 s (fit 0.40 → 0.70, 5 of 6 samples agree)",
                SubtitleSync.Note(new SubtitleSync.Result(-1.5, 1.001, 0.70, 0.40, 5 / 6.0, 6), corrected: true));
        }
        finally { CultureInfo.CurrentCulture = was; }
    }
}
