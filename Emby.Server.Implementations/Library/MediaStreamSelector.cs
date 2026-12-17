#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Model.Entities;

namespace Emby.Server.Implementations.Library
{
    public static class MediaStreamSelector
    {
        public static int? GetDefaultAudioStreamIndex(IReadOnlyList<MediaStream> streams, IReadOnlyList<string> preferredLanguages, bool preferDefaultTrack)
        {
            var sortedStreams = GetSortedStreams(streams, MediaStreamType.Audio, preferredLanguages).ToList();

            if (preferDefaultTrack)
            {
                var defaultStream = sortedStreams.FirstOrDefault(i => i.IsDefault);

                if (defaultStream is not null)
                {
                    return defaultStream.Index;
                }
            }

            if (UsesPriority(preferredLanguages))
            {
                return sortedStreams.OrderByDescending(stream => Priority(stream, preferredLanguages)).FirstOrDefault()?.Index;
            }

            return sortedStreams.FirstOrDefault()?.Index;
        }

        private static bool UsesPriority(IReadOnlyList<string> languages)
            => languages.Count > 1 || (languages.Count == 1 && languages[0] is "es-ES" or "es-419" or "original" or "OriginalLanguage" or "default");

        // Explicit choices outrank inferred regional fallbacks, regardless of file order.
        private static int Priority(MediaStream stream, IReadOnlyList<string> languages)
        {
            var fallback = 0;
            for (var i = 0; i < languages.Count; i++)
            {
                var code = languages[i];
                if (code is "es-ES" or "es-419")
                {
                    var rank = SpanishRank(stream, code == "es-ES");
                    if (rank != 3)
                    {
                        fallback = Math.Max(fallback, rank);
                        continue;
                    }
                }
                else if (code is "original" or "OriginalLanguage")
                {
                    if (!stream.IsOriginal && stream.Title?.Contains("original", StringComparison.OrdinalIgnoreCase) != true)
                    {
                        continue;
                    }
                }
                else if (code == "default")
                {
                    if (!stream.IsDefault)
                    {
                        continue;
                    }
                }
                else if (!string.Equals(stream.Language, code, StringComparison.OrdinalIgnoreCase)
                    && !(code == "spa" && SpanishRank(stream, true) > 0))
                {
                    continue;
                }

                return 10 + languages.Count - i;
            }

            return fallback;
        }

        private static bool Forced(MediaStream stream)
            => stream.IsForced || stream.Title?.Contains("forzad", StringComparison.OrdinalIgnoreCase) == true
                || stream.Title?.Contains("forced", StringComparison.OrdinalIgnoreCase) == true;

        private static IEnumerable<MediaStream> OrderedSubtitles(
            IEnumerable<MediaStream> streams,
            IReadOnlyList<string> languages,
            SubtitlePlaybackMode mode,
            string audioLanguage)
        {
            var ranked = streams.Where(s => s.Type == MediaStreamType.Subtitle)
                .Select(s => (Stream: s, Rank: Priority(s, languages)))
                .OrderByDescending(x => x.Rank)
                .ThenByDescending(x => x.Stream.IsDefault)
                .ThenByDescending(x => x.Stream.IsExternal)
                .ToList();

            if (mode == SubtitlePlaybackMode.Default)
            {
                return ranked.Where(x => x.Stream.IsDefault || x.Stream.IsExternal || Forced(x.Stream)).Select(x => x.Stream);
            }

            var forced = ranked.Where(x => Forced(x.Stream) && (x.Rank > 0 || IsLanguageUndefined(x.Stream.Language)))
                .Select(x => x.Stream);
            var understood = Priority(new MediaStream { Language = audioLanguage }, languages) > 0;
            if (mode == SubtitlePlaybackMode.OnlyForced || (mode == SubtitlePlaybackMode.Smart && understood))
            {
                return forced;
            }

            return ranked.Where(x => x.Rank > 0 && !Forced(x.Stream)).Select(x => x.Stream).Concat(forced);
        }

        private static int SpanishRank(MediaStream stream, bool spain)
        {
            var language = stream.Language?.Replace('_', '-').ToLowerInvariant() ?? string.Empty;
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

            var title = stream.Title?.Replace('_', '-').ToLowerInvariant() ?? string.Empty;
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

        public static int? GetDefaultSubtitleStreamIndex(
            IEnumerable<MediaStream> streams,
            IReadOnlyList<string> preferredLanguages,
            SubtitlePlaybackMode mode,
            string audioTrackLanguage)
        {
            if (mode == SubtitlePlaybackMode.None)
            {
                return null;
            }

            if (UsesPriority(preferredLanguages))
            {
                return OrderedSubtitles(streams, preferredLanguages, mode, audioTrackLanguage).FirstOrDefault()?.Index;
            }

            // Sort in the following order: Default > No tag > Forced
            var sortedStreams = streams
                .Where(i => i.Type == MediaStreamType.Subtitle)
                .OrderByDescending(x => x.IsExternal)
                .ThenByDescending(x => x.IsDefault)
                .ThenByDescending(x => !x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages))
                .ThenByDescending(x => x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages))
                .ThenByDescending(x => x.IsForced && IsLanguageUndefined(x.Language))
                .ThenByDescending(x => x.IsForced)
                .ToList();

            MediaStream? stream = null;

            if (mode == SubtitlePlaybackMode.Default)
            {
                // Load subtitles according to external, default and forced flags.
                stream = sortedStreams.FirstOrDefault(x => x.IsExternal || x.IsDefault || x.IsForced);
            }
            else if (mode == SubtitlePlaybackMode.Smart)
            {
                // Only attempt to load subtitles if the audio language is not one of the user's preferred subtitle languages.
                // If no subtitles of preferred language available, use none.
                // If the audio language is one of the user's preferred subtitle languages behave like OnlyForced.
                if (!preferredLanguages.Contains(audioTrackLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    stream = sortedStreams.FirstOrDefault(x => MatchesPreferredLanguage(x.Language, preferredLanguages));
                }
                else
                {
                    stream = BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
                }
            }
            else if (mode == SubtitlePlaybackMode.Always)
            {
                // Always load (full/non-forced) subtitles of the user's preferred subtitle language if possible, otherwise OnlyForced behaviour.
                stream = sortedStreams.FirstOrDefault(x => !x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages)) ??
                    BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
            }
            else if (mode == SubtitlePlaybackMode.OnlyForced)
            {
                // Load subtitles that are flagged forced of the user's preferred subtitle language or with an undefined language
                stream = BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
            }

            return stream?.Index;
        }

        private static IEnumerable<MediaStream> GetSortedStreams(IEnumerable<MediaStream> streams, MediaStreamType type, IReadOnlyList<string> languagePreferences)
        {
            // Give some preference to external text subs for better performance
            return streams
                .Where(i => i.Type == type)
                .OrderByDescending(i => GetStreamScore(i, languagePreferences));
        }

        public static void SetSubtitleStreamScores(
            IReadOnlyList<MediaStream> streams,
            IReadOnlyList<string> preferredLanguages,
            SubtitlePlaybackMode mode,
            string audioTrackLanguage)
        {
            if (mode == SubtitlePlaybackMode.None)
            {
                return;
            }

            if (UsesPriority(preferredLanguages))
            {
                var score = streams.Count;
                foreach (var candidate in OrderedSubtitles(streams, preferredLanguages, mode, audioTrackLanguage))
                {
                    candidate.Score = score--;
                }

                return;
            }

            var sortedStreams = GetSortedStreams(streams, MediaStreamType.Subtitle, preferredLanguages).ToList();

            List<MediaStream>? filteredStreams = null;

            if (mode == SubtitlePlaybackMode.Default)
            {
                // Prefer embedded metadata over smart logic
                // Load subtitles according to external, default, and forced flags.
                filteredStreams = sortedStreams.Where(s => s.IsExternal || s.IsDefault || s.IsForced)
                    .ToList();
            }
            else if (mode == SubtitlePlaybackMode.Smart)
            {
                // Prefer smart logic over embedded metadata
                // Only attempt to load subtitles if the audio language is not one of the user's preferred subtitle languages, otherwise OnlyForced behavior.
                if (!preferredLanguages.Contains(audioTrackLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    filteredStreams = sortedStreams.Where(s => MatchesPreferredLanguage(s.Language, preferredLanguages))
                        .ToList();
                }
                else
                {
                    filteredStreams = BehaviorOnlyForced(sortedStreams, preferredLanguages);
                }
            }
            else if (mode == SubtitlePlaybackMode.Always)
            {
                // Always load (full/non-forced) subtitles of the user's preferred subtitle language if possible, otherwise OnlyForced behavior.
                filteredStreams = sortedStreams.Where(s => !s.IsForced && MatchesPreferredLanguage(s.Language, preferredLanguages))
                    .ToList() ?? BehaviorOnlyForced(sortedStreams, preferredLanguages);
            }
            else if (mode == SubtitlePlaybackMode.OnlyForced)
            {
                // Load subtitles that are flagged forced of the user's preferred subtitle language or with an undefined language
                filteredStreams = BehaviorOnlyForced(sortedStreams, preferredLanguages);
            }

            // If filteredStreams is null, initialize it as an empty list to avoid null reference errors
            filteredStreams ??= new List<MediaStream>();

            foreach (var stream in filteredStreams)
            {
                stream.Score = GetStreamScore(stream, preferredLanguages);
            }
        }

        private static bool MatchesPreferredLanguage(string language, IReadOnlyList<string> preferredLanguages)
        {
            // If preferredLanguages is empty, treat it as "any language" (wildcard)
            return preferredLanguages.Count == 0 ||
                preferredLanguages.Contains(language, StringComparison.OrdinalIgnoreCase);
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

        private static List<MediaStream> BehaviorOnlyForced(IEnumerable<MediaStream> sortedStreams, IReadOnlyList<string> preferredLanguages)
        {
            return sortedStreams
                .Where(s => s.IsForced && (MatchesPreferredLanguage(s.Language, preferredLanguages) || IsLanguageUndefined(s.Language)))
                .OrderByDescending(s => MatchesPreferredLanguage(s.Language, preferredLanguages))
                .ThenByDescending(s => IsLanguageUndefined(s.Language))
                .ToList();
        }

        internal static int GetStreamScore(MediaStream stream, IReadOnlyList<string> languagePreferences)
        {
            var index = languagePreferences.FindIndex(x => string.Equals(x, stream.Language, StringComparison.OrdinalIgnoreCase));
            var score = index == -1 ? 1 : 101 - index;
            score = (score * 10) + (stream.IsForced ? 2 : 1);
            score = (score * 10) + (stream.IsDefault ? 2 : 1);
            score = (score * 10) + (stream.SupportsExternalStream ? 2 : 1);
            score = (score * 10) + (stream.IsTextSubtitleStream ? 2 : 1);
            score = (score * 10) + (stream.IsExternal ? 2 : 1);
            return score;
        }
    }
}
