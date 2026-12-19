using System;
using Jellyfin.Netfluis;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class ShortFormSeriesTests
{
    [Theory]
    [InlineData("duration=N/A\nTAG:DURATION=00:01:30.093000000\n", 90.093)] // Matroska (Chiikawa 100)
    [InlineData("duration=90.093000\n", 90.093)] // MP4
    [InlineData("duration=N/A\r\nTAG:DURATION-eng=00:01:25.078000000\r\n", 85.078)]
    [InlineData("TAG:DURATION=00:01:43.520000000\nduration=90.093000\n", 90.093)] // a real duration wins
    public void ReadsTheAudioLength(string output, double seconds)
    {
        var length = ShortFormSeries.ParseAudioLength(output);

        Assert.NotNull(length);
        Assert.Equal(seconds, length.Value.TotalSeconds, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("duration=N/A\n")]
    [InlineData("duration=N/A\nTAG:DURATION=garbage\n")]
    public void ReportsAMissingAudioLength(string output)
        => Assert.Null(ShortFormSeries.ParseAudioLength(output));

    [Fact]
    public void EndingIsTheLast31SecondsOfTheAudio()
    {
        // Chiikawa 146: container 103.52 s because of a long subtitle track, audio 90.093 s.
        var ending = ShortFormSeries.EndingFor(TimeSpan.FromSeconds(90.093));

        Assert.NotNull(ending);
        Assert.Equal(59.093, TimeSpan.FromTicks(ending.Value.Start).TotalSeconds, 3);
        Assert.Equal(90.093, TimeSpan.FromTicks(ending.Value.End).TotalSeconds, 3);
    }

    [Theory]
    [InlineData(74.9)] // too short to be a regular episode
    [InlineData(130.1)] // special, double episode or compilation
    [InlineData(1440)]
    public void LeavesEpisodesOutsideTheFormatWhole(double seconds)
        => Assert.Null(ShortFormSeries.EndingFor(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(75)]
    [InlineData(130)]
    public void AcceptsTheWindowEdges(double seconds)
        => Assert.NotNull(ShortFormSeries.EndingFor(TimeSpan.FromSeconds(seconds)));
}
