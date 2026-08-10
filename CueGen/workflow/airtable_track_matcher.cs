using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CueGen.Workflow
{
    public enum AirtableTrackMatchKind { Matched, NotFound, Ambiguous }

    public sealed class AirtableTrackMatchResult
    {
        public bool Success => Kind == AirtableTrackMatchKind.Matched;
        public AirtableTrackMatchKind Kind { get; set; }
        public RekordboxTrackCandidate Candidate { get; set; }
        public string Method { get; set; }
        public string Diagnostic { get; set; }
    }

    public sealed class AirtableTrackMatcher
    {
        public const string SpotifyMethod = "Spotify Track ID";
        public const string IsrcMethod = "ISRC";
        public const string TitleArtistMethod = "Titre + artiste";

        public AirtableTrackMatchResult Match(AirtableSourceRecord source, IEnumerable<RekordboxTrackCandidate> candidates)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            var all = candidates.ToList();

            var spotifyId = NormalizeSpotifyId(source.SpotifyTrackId) ?? ExtractSpotifyTrackId(source.SpotifyUrl);
            if (!string.IsNullOrWhiteSpace(spotifyId))
            {
                // Spotify IDs are only considered when a local catalog source explicitly
                // populated SpotifyTrackId. Rekordbox SrcID has no assumed semantics here.
                var spotifyMatches = all.Where(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.SpotifyTrackId) &&
                    string.Equals(NormalizeSpotifyId(candidate.SpotifyTrackId), spotifyId, StringComparison.Ordinal))
                    .ToList();
                var result = ResolveCandidates(spotifyMatches, SpotifyMethod, source);
                if (result != null) return result;
            }

            var isrc = NormalizeIsrc(source.Isrc);
            if (!string.IsNullOrWhiteSpace(isrc))
            {
                var isrcMatches = all.Where(candidate =>
                    string.Equals(NormalizeIsrc(candidate.Isrc), isrc, StringComparison.Ordinal)).ToList();
                var result = ResolveCandidates(isrcMatches, IsrcMethod, source);
                if (result != null) return result;
            }

            if (!string.IsNullOrWhiteSpace(source.Title) && !string.IsNullOrWhiteSpace(source.Artist))
            {
                var title = NormalizeText(source.Title);
                var artist = NormalizeText(source.Artist);
                var exactMatches = all.Where(candidate =>
                    NormalizeText(candidate.Title) == title && NormalizeText(candidate.Artist) == artist).ToList();
                var result = ResolveCandidates(exactMatches, TitleArtistMethod, source);
                if (result != null) return result;
            }

            return new AirtableTrackMatchResult
            {
                Kind = AirtableTrackMatchKind.NotFound,
                Diagnostic = $"Aucun fichier Rekordbox ne correspond à '{source.Artist} - {source.Title}' par Spotify ID, ISRC ou titre + artiste exact"
            };
        }

        public static string ExtractSpotifyTrackId(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            if (trimmed.StartsWith("spotify:track:", StringComparison.OrdinalIgnoreCase))
                return NormalizeSpotifyId(trimmed.Substring("spotify:track:".Length));
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                !uri.Host.EndsWith("spotify.com", StringComparison.OrdinalIgnoreCase))
                return null;
            var segments = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var trackIndex = Array.FindIndex(segments, segment => string.Equals(segment, "track", StringComparison.OrdinalIgnoreCase));
            return trackIndex >= 0 && trackIndex + 1 < segments.Length ? NormalizeSpotifyId(segments[trackIndex + 1]) : null;
        }

        private static AirtableTrackMatchResult ResolveCandidates(
            IList<RekordboxTrackCandidate> matches,
            string method,
            AirtableSourceRecord source)
        {
            if (matches.Count == 0) return null;
            if (matches.Count > 1)
            {
                return new AirtableTrackMatchResult
                {
                    Kind = AirtableTrackMatchKind.Ambiguous,
                    Method = method,
                    Diagnostic = $"Match ambigu par {method} pour '{source.Artist} - {source.Title}' ({matches.Count} candidats)"
                };
            }

            var candidate = matches[0];
            if (!candidate.FileExists)
            {
                return new AirtableTrackMatchResult
                {
                    Kind = AirtableTrackMatchKind.NotFound,
                    Method = method,
                    Diagnostic = $"Le morceau correspond par {method}, mais le fichier local est absent : '{candidate.Path}'"
                };
            }

            return new AirtableTrackMatchResult
            {
                Kind = AirtableTrackMatchKind.Matched,
                Candidate = candidate,
                Method = method
            };
        }

        private static string NormalizeSpotifyId(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var cleaned = new string(value.Trim().TakeWhile(char.IsLetterOrDigit).ToArray());
            return cleaned.Length == 22 ? cleaned : null;
        }

        private static string NormalizeIsrc(string value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? string.Empty
                : new string(value.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        private static string NormalizeText(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var normalized = value.Trim().Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(normalized.Length);
            foreach (var character in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
            }
            return builder.ToString();
        }
    }
}
