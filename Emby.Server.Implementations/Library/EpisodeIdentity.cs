#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Jellyfin.Netfluis;

/// <summary>Conservative overrides for absolute numbering confused with a title or release year.</summary>
internal static partial class EpisodeIdentity
{
    [GeneratedRegex(@"(?:^|[\s._-])(?:s\d{1,3}[\s._-]*e\d+|\d{1,2}x\d+)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitNumber();

    [GeneratedRegex(@"^(?:.+?_(?:19|20)\d{2}_(?:(?:0[1-9]|1[0-2])_(?:0[1-9]|[12]\d|3[01])_(?<n>\d{1,4})(?!\d)|(?<n>\d{3,4})_)|.+?\s(?:19|20)\d{2}-\d{2}-\d{2}\s+\[(?<n>\d{1,4})\]|.+?\s(?:19|20)\d{2}\s+\((?<n>\d{1,3})\)$|.+?\s+-\s+(?<n>\d{2,3})(?:\s+-\s+|\s+\p{L}|$))", RegexOptions.CultureInvariant)]
    private static partial Regex AbsoluteNumber();

    [GeneratedRegex(@"^(?:(?:season|temporada|s)[ _.-]*|[A-Z]{2,6} )(?<s>\d{1,3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFolder();

    internal static (int Season, int Number)? Parse(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (ExplicitNumber().IsMatch(name))
        {
            return null;
        }

        var match = AbsoluteNumber().Match(name);
        if (!match.Success || !int.TryParse(match.Groups["n"].Value, CultureInfo.InvariantCulture, out var number) || number == 0)
        {
            return null;
        }

        var folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
        var season = SeasonFolder().Match(folder);
        if (folder.Contains("special", StringComparison.OrdinalIgnoreCase) || folder.Contains("extra", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return (season.Success ? int.Parse(season.Groups["s"].Value, CultureInfo.InvariantCulture) : 1, number);
    }
}
