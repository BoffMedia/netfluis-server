#nullable enable

using System;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Netfluis;

/// <summary>
/// Short-form series, marked with the <c>formato-corto</c> tag (Chiikawa): every regular episode ends
/// with an ending of fixed length that runs to the end of the audio track. Measured on all 382
/// Chiikawa episodes in December 2026: 31 s, across four ending songs.
/// </summary>
internal static class ShortFormSeries
{
    /// <summary>The series tag that turns the short-form rules on.</summary>
    internal const string Tag = "formato-corto";

    /// <summary>Length of the ending, counted back from the end of the audio track.</summary>
    internal static readonly TimeSpan EndingLength = TimeSpan.FromSeconds(31);

    /// <summary>Shortest audio track that still gets an ending; anything shorter breaks the format.</summary>
    internal static readonly TimeSpan MinAudioLength = TimeSpan.FromSeconds(75);

    /// <summary>Longest audio track that still gets an ending; specials and compilations go past it.</summary>
    internal static readonly TimeSpan MaxAudioLength = TimeSpan.FromSeconds(130);

    /// <summary>Whether the item is a regular episode (not a special) of a short-form series.</summary>
    /// <param name="item">The item.</param>
    /// <returns><c>true</c> for an episode of a series tagged <see cref="Tag"/>, outside season 0.</returns>
    internal static bool IsShortFormEpisode(BaseItem? item)
        => item is Episode episode
            && episode.ParentIndexNumber != 0
            && episode.Series?.Tags?.Contains(Tag, StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>The ending of an episode whose audio track lasts <paramref name="audioLength"/>.</summary>
    /// <param name="audioLength">Length of the first audio track.</param>
    /// <returns>Start and end in ticks, or <c>null</c> when the length is outside the expected window.</returns>
    internal static (long Start, long End)? EndingFor(TimeSpan audioLength)
    {
        if (audioLength < MinAudioLength || audioLength > MaxAudioLength)
        {
            return null;
        }

        return ((audioLength - EndingLength).Ticks, audioLength.Ticks);
    }

    /// <summary>
    /// Reads the audio length from <c>ffprobe -show_entries stream=duration:stream_tags=DURATION
    /// -of default=noprint_wrappers=1</c>. MP4 reports <c>duration=90.093000</c>; Matroska reports
    /// <c>duration=N/A</c> and a <c>TAG:DURATION=00:01:30.093000000</c> written by the muxer.
    /// </summary>
    /// <param name="output">The ffprobe output.</param>
    /// <returns>The length, or <c>null</c> when neither value is present.</returns>
    internal static TimeSpan? ParseAudioLength(string output)
    {
        TimeSpan? tagged = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals];
            var value = line[(equals + 1)..];
            if (key.Equals("duration", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                && seconds > 0)
            {
                return TimeSpan.FromSeconds(seconds);
            }

            if (tagged is null && key.StartsWith("TAG:DURATION", StringComparison.OrdinalIgnoreCase))
            {
                tagged = ParseClock(value);
            }
        }

        return tagged;
    }

    private static TimeSpan? ParseClock(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        var total = (hours * 3600) + (minutes * 60) + seconds;
        return total > 0 ? TimeSpan.FromSeconds(total) : null;
    }
}
