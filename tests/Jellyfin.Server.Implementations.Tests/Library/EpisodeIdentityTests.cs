using Jellyfin.Netfluis;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class EpisodeIdentityTests
{
    [Theory]
    [InlineData("Show_1979_129_Title.avi", 1, 129)]
    [InlineData("Show_1995_11_17_1375_El_pin.avi", 1, 1375)]
    [InlineData("Show 1983-07-22 [720] Title.avi", 1, 720)]
    [InlineData("SAO 2/Show II - 17 - Title.mp4", 2, 17)]
    [InlineData("Road To 2002   (35).mp4", 1, 35)]
    [InlineData("Season 2/Show II - 01 - Title.mp4", 2, 1)]
    [InlineData("Temporada 3/Series 01 Adventure - 02 Title.mp4", 3, 2)]
    public void SeparatesYearAndTitleNumbers(string path, int season, int episode)
        => Assert.Equal((season, episode), EpisodeIdentity.Parse(path));

    [Theory]
    [InlineData("Show S02E03 - 05 - Title.mkv")]
    [InlineData("Show 1x05 - 22 - Title.mkv")]
    [InlineData("Specials/Show - 01 - Opening.mkv")]
    [InlineData("Show_1995_11_17_Title.avi")]
    [InlineData("Opening 01.mp4")]
    [InlineData("Movie (2020).mp4")]
    [InlineData("Show - 01-02.mkv")]
    public void LeavesOtherFormatsToJellyfin(string path)
        => Assert.Null(EpisodeIdentity.Parse(path));
}
