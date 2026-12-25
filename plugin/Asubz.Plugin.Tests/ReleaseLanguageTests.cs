using Asubz.Plugin.Services;
using Xunit;

/// <summary>Untagged audio is taken as English; the release name can say it isn't (the server has Springfloden, Swedish,
/// with its audio tagged "und").</summary>
public class ReleaseLanguageTests
{
    [Theory]
    [InlineData("/tv/Springfloden/Springfloden.S01.SWEDISH.WEB-DL.720p.x264.AAC2.0-P2P/Springfloden S01E01.mp4", "Swedish")]
    [InlineData("/movies/Sune's Summer (1993)/Sunes.sommar.1993.SWEDISH.1080p.NF.WEB-DL.DDP5.1.x264-PAAI.mkv", "Swedish")]
    [InlineData("/movies/Das Boot (1981)/Das.Boot.1981.GERMAN.DC.1080p.BluRay.x264.mkv", "German")]
    public void A_language_in_the_release_name_is_found(string path, string lang) => Assert.Equal(lang, StreamPicker.ReleaseLanguage(path));

    [Theory]
    [InlineData("/tv/Brickleberry/Season 1/Brickleberry.S01E04.NORDiC.1080p.WEB-DL.DDP5.1.H.264-BANDOLEROS.mkv")]   // English, Nordic subtitles
    [InlineData("/tv/Swedish Dicks/Season 1/Swedish Dicks - S01E01 - Pilot.mkv")]                                    // a title, not a tag
    [InlineData("/movies/Film (2020)/Film.2020.SWEDISH.SUBS.1080p.WEB.mkv")]                                         // subtitles only
    [InlineData("/tv/Futurama/Season 01/Futurama - S01E02 - The Series Has Landed WEBDL-1080p.mkv")]
    [InlineData("/tv/DTF St. Louis/Season 1/DTF.St.Louis.S01E04.MULTI.1080p.WEB.X264-HiggsBoson.mkv")]
    [InlineData("/movies/Film (2020)/Film.2020.GERMAN.DL.1080p.BluRay.x264-GRP.mkv")]                                 // German and English audio
    [InlineData("/movies/Film (2020)/Film.2020.MULTi.FRENCH.1080p.WEB.H264-GRP.mkv")]
    [InlineData("/movies/Film (2020)/Film.2020.SWEDISH.DUAL.1080p.WEB-DL.mkv")]
    public void English_releases_give_nothing(string path) => Assert.Null(StreamPicker.ReleaseLanguage(path));
}
