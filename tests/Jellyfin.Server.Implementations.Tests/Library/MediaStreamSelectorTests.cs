using System;
using System.Linq;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class MediaStreamSelectorTests
{
    [Theory]
    [InlineData("es-ES,original,es-419,eng", 3)]
    [InlineData("es-ES,eng,es-419", 2)]
    [InlineData("es-ES,es-419,eng", 1)]
    [InlineData("es-ES,default,original", 2)]
    public void FallbackAudio(string order, int expected)
    {
        MediaStream[] streams =
        [
            new() { Type = MediaStreamType.Audio, Index = 1, Language = "spa", Title = "Latino" },
            new() { Type = MediaStreamType.Audio, Index = 2, Language = "eng", IsDefault = true },
            new() { Type = MediaStreamType.Audio, Index = 3, Language = "jpn", Title = "Original" }
        ];
        Assert.Equal(expected, MediaStreamSelector.GetDefaultAudioStreamIndex(streams, order.Split(','), false));
    }

    [Theory]
    [InlineData(SubtitlePlaybackMode.Always, "spa", "es-ES,eng", 8)]
    [InlineData(SubtitlePlaybackMode.Always, "spa", "es-419,eng", 6)]
    [InlineData(SubtitlePlaybackMode.Always, "spa", "fra,eng,es-ES", 10)]
    [InlineData(SubtitlePlaybackMode.OnlyForced, "jpn", "es-ES", 7)]
    [InlineData(SubtitlePlaybackMode.Smart, "spa", "es-ES", 7)]
    [InlineData(SubtitlePlaybackMode.Smart, "jpn", "es-ES", 8)]
    [InlineData(SubtitlePlaybackMode.Default, "jpn", "es-ES", 7)]
    [InlineData(SubtitlePlaybackMode.None, "jpn", "es-ES", null)]
    public void RegionalSubtitles(SubtitlePlaybackMode mode, string audio, string order, int? expected)
    {
        MediaStream[] streams =
        [
            new() { Type = MediaStreamType.Subtitle, Index = 6, Language = "es-419", IsDefault = true },
            new() { Type = MediaStreamType.Subtitle, Index = 7, Language = "spa", Title = "Castellano [Forzados]" },
            new() { Type = MediaStreamType.Subtitle, Index = 8, Language = "spa", Title = "Castellano" },
            new() { Type = MediaStreamType.Subtitle, Index = 10, Language = "eng" }
        ];
        var languages = order.Split(',');
        Assert.Equal(expected, MediaStreamSelector.GetDefaultSubtitleStreamIndex(streams, languages, mode, audio));
        MediaStreamSelector.SetSubtitleStreamScores(streams, languages, mode, audio);
        Assert.Equal(expected, streams.Where(s => s.Score.HasValue).MaxBy(s => s.Score)?.Index);
    }

    [Theory]
    [InlineData("es-ES", "spa", "Latino", "spa", "Castellano AC3", false, 2)]
    [InlineData("es-419", "spa", "Castellano", "spa", "Latinoamericano", false, 2)]
    [InlineData("es-ES", "es-MX", "Spain", "es-ES", "", false, 2)]
    [InlineData("es-419", "es-ES", "", "es-419", "", false, 2)]
    [InlineData("es-ES", "eng", "", "spa", "Latino", false, 2)]
    [InlineData("es-ES", "spa", "Latino", "spa", "Stereo", false, 2)]
    [InlineData("es-ES", "spa", "Latino", "spa", "Castellano", true, 1)]
    [InlineData("spa", "spa", "Latino", "spa", "Castellano", false, 1)]
    [InlineData("es-ES", "spa", "México", "spa", "España", false, 2)]
    public void SpanishAudio(string preference, string first, string title, string second, string otherTitle, bool preferDefault, int expected)
    {
        MediaStream[] streams =
        [
            new() { Type = MediaStreamType.Audio, Index = 1, Language = first, Title = title, IsDefault = true },
            new() { Type = MediaStreamType.Audio, Index = 2, Language = second, Title = otherTitle }
        ];
        Assert.Equal(expected, MediaStreamSelector.GetDefaultAudioStreamIndex(streams, [preference], preferDefault));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetDefaultAudioStreamIndex_EmptyStreams_Null(bool preferDefaultTrack)
    {
        Assert.Null(MediaStreamSelector.GetDefaultAudioStreamIndex(Array.Empty<MediaStream>(), Array.Empty<string>(), preferDefaultTrack));
    }

    [Theory]
    [InlineData(new string[0], false, 1)]
    [InlineData(new string[0], true, 1)]
    [InlineData(new[] { "eng" }, false, 2)]
    [InlineData(new[] { "eng" }, true, 1)]
    [InlineData(new[] { "eng", "fre" }, false, 2)]
    [InlineData(new[] { "fre", "eng" }, false, 1)]
    [InlineData(new[] { "eng", "fre" }, true, 1)]
    public void GetDefaultAudioStreamIndex_PreferredLanguage_SelectsCorrect(string[] preferredLanguages, bool preferDefaultTrack, int expectedIndex)
    {
        var streams = new MediaStream[]
        {
            new()
            {
                Index = 0,
                Type = MediaStreamType.Video,
                IsDefault = true
            },
            new()
            {
                Index = 1,
                Type = MediaStreamType.Audio,
                Language = "fre",
                IsDefault = true
            },
            new()
            {
                Index = 2,
                Type = MediaStreamType.Audio,
                Language = "eng",
                IsDefault = false
            }
        };

        Assert.Equal(expectedIndex, MediaStreamSelector.GetDefaultAudioStreamIndex(streams, preferredLanguages, preferDefaultTrack));
    }

    public static TheoryData<MediaStream, int> GetStreamScore_MediaStream_TestData()
    {
        var data = new TheoryData<MediaStream, int>();

        data.Add(new MediaStream(), 111111);
        data.Add(
            new MediaStream()
            {
                Language = "eng"
            },
            10111111);
        data.Add(
            new MediaStream()
            {
                Language = "fre"
            },
            10011111);
        data.Add(
            new MediaStream()
            {
                IsForced = true
            },
            121111);
        data.Add(
            new MediaStream()
            {
                IsDefault = true
            },
            112111);
        data.Add(
            new MediaStream()
            {
                SupportsExternalStream = true
            },
            111211);
        data.Add(
            new MediaStream()
            {
                IsExternal = true
            },
            111112);
        data.Add(
            new MediaStream()
            {
                Language = "eng",
                IsForced = true,
                IsDefault = true,
                SupportsExternalStream = true,
                IsExternal = true
            },
            10122212);

        return data;
    }

    [Theory]
    [MemberData(nameof(GetStreamScore_MediaStream_TestData))]
    public void GetStreamScore_MediaStream_CorrectScore(MediaStream stream, int expectedScore)
    {
        var languagePref = new[] { "eng", "fre" };

        Assert.Equal(expectedScore, MediaStreamSelector.GetStreamScore(stream, languagePref));
    }
}
