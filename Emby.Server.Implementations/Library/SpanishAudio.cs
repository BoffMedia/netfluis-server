#nullable enable

using System;

namespace Jellyfin.Netfluis
{
    internal static class SpanishAudio
    {
        internal static int Rank(string? code, string? label, bool spain)
        {
            var language = code?.Replace('_', '-').ToLowerInvariant() ?? string.Empty;
            if (language is "es-es" or "spa-es")
            {
                return spain ? 3 : 1;
            }

            if (language is "es-419" or "spa-419" or "es-mx" or "es-ar" or "es-cl" or "es-co" or "es-pe"
                or "es-uy" or "es-ve" or "es-bo" or "es-cr" or "es-cu" or "es-do" or "es-ec" or "es-gt"
                or "es-hn" or "es-ni" or "es-pa" or "es-pr" or "es-py" or "es-sv" or "es-us")
            {
                return spain ? 1 : 3;
            }

            if (language is not ("spa" or "es" or "esp") && !IsLanguageUndefined(language))
            {
                return 0;
            }

            var title = label?.Replace('_', '-').ToLowerInvariant() ?? string.Empty;
            if (title.Contains("latin", StringComparison.Ordinal) || title.Contains("méxico", StringComparison.Ordinal)
                || title.Contains("mexic", StringComparison.Ordinal) || title.Contains("es-419", StringComparison.Ordinal)
                || title.Contains("es-mx", StringComparison.Ordinal))
            {
                return spain ? 1 : 3;
            }

            if (title.Contains("castell", StringComparison.Ordinal) || title.Contains("castilian", StringComparison.Ordinal)
                || title.Contains("españa", StringComparison.Ordinal) || title.Contains("spain", StringComparison.Ordinal)
                || title.Contains("es-es", StringComparison.Ordinal) || title.Contains("spanish (european)", StringComparison.Ordinal))
            {
                return spain ? 3 : 1;
            }

            return IsLanguageUndefined(language) ? 0 : 2;
        }

        private static bool IsLanguageUndefined(string language)
        {
            // Check for null, empty, or known placeholders
            return string.IsNullOrEmpty(language) ||
                language.Equals("und", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("undetermined", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("mul", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("zxx", StringComparison.OrdinalIgnoreCase);
        }
    }
}
