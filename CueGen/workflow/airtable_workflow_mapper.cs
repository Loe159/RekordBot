using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CueGen.Workflow
{
    public sealed class AirtableWorkflowMapper
    {
        private readonly WorkflowTaxonomy taxonomy;

        public AirtableWorkflowMapper(WorkflowTaxonomy taxonomy)
        {
            this.taxonomy = taxonomy ?? throw new ArgumentNullException(nameof(taxonomy));
        }

        public WorkflowImportDocument Map(
            AirtableSourceRecord record,
            RekordboxTrackCandidate match,
            IList<string> warnings = null)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (match == null) throw new ArgumentNullException(nameof(match));
            warnings ??= new List<string>();
            var mood = MapMood(record.Moods, warnings);
            var genres = MapGenres(record.RawGenre, warnings);
            var situations = MapSituations(record.Situations, warnings);
            var document = new WorkflowImportDocument
            {
                SchemaVersion = "2.0",
                Track = new WorkflowTrackIdentity
                {
                    Path = match.Path,
                    Title = match.Title,
                    Artist = match.Artist,
                    Isrc = string.IsNullOrWhiteSpace(record.Isrc) ? match.Isrc : record.Isrc
                },
                Status = mood == null ? "Mood" : !record.Energy.HasValue ? "Energy" : genres.Count == 0 ? "Tags" : "Hot Cues",
                Mood = mood,
                Energy = record.Energy,
                MyTags = new WorkflowMyTags
                {
                    Genres = genres,
                    YearOrigin = new List<string>(),
                    Situations = situations
                },
                BeatgridVerified = null,
                QuantizeVerified = null,
                HotCues = null
            };
            document.DesiredPlaylists = WorkflowPlaylistPlan.BuildExpectedPaths(document, taxonomy);
            return document;
        }

        public WorkflowMood MapMood(IList<string> sourceMoods, IList<string> warnings = null)
        {
            if (sourceMoods == null || sourceMoods.Count == 0) return null;
            warnings ??= new List<string>();
            if (sourceMoods.Count > 1)
                warnings.Add("Airtable contains several moods; the first one is used as the dominant Rekordbox mood");
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Énergique"] = "Énergie", ["Joyeux"] = "Joie", ["Mystérieux"] = "Mystère"
            };
            var source = sourceMoods[0];
            var label = aliases.TryGetValue(source, out var alias) ? alias : source;
            var mapping = taxonomy.Moods.FirstOrDefault(candidate =>
                string.Equals(candidate.Label, label, StringComparison.OrdinalIgnoreCase));
            if (mapping == null)
            {
                warnings.Add($"Airtable mood '{source}' is not present in the workflow taxonomy");
                return null;
            }
            return new WorkflowMood { Color = mapping.Color, Label = mapping.Label };
        }

        public IList<string> MapGenres(string rawGenre, IList<string> warnings = null)
        {
            var mapped = new List<string>();
            if (string.IsNullOrWhiteSpace(rawGenre)) return mapped;
            warnings ??= new List<string>();
            void AddAllowed(string value)
            {
                var allowed = taxonomy.Genres.FirstOrDefault(genre => string.Equals(genre, value, StringComparison.OrdinalIgnoreCase));
                if (allowed != null && !mapped.Contains(allowed, StringComparer.Ordinal)) mapped.Add(allowed);
            }
            AddAllowed(rawGenre.Trim());
            var normalized = NormalizeIdentity(rawGenre);
            if (normalized.Contains("afrohouse")) AddAllowed("Afro House");
            if (normalized.Contains("organichouse")) AddAllowed("Organic House");
            if (normalized.Contains("melodichouse")) AddAllowed("Melodic House");
            if (normalized.Contains("electrohouse") || normalized == "electro") AddAllowed("Electro House");
            if (normalized.Contains("house")) AddAllowed("House");
            if (normalized.Contains("melodictechno")) AddAllowed("Melodic Techno");
            if (normalized.Contains("techno")) AddAllowed("Techno");
            if (normalized.Contains("hardgroove")) AddAllowed("Hardgroove");
            if (normalized.Contains("rap")) AddAllowed("Rap");
            if (normalized.Contains("pop")) AddAllowed("Pop");
            if (normalized.Contains("remix")) AddAllowed("Remix");
            if (normalized.Contains("mashup")) AddAllowed("Mashup");
            if (normalized == "edit" || normalized.EndsWith("edit", StringComparison.Ordinal)) AddAllowed("Edit");
            if (mapped.Count == 0)
                warnings.Add($"Airtable genre '{rawGenre}' is not mapped by the workflow taxonomy; the track remains at status Tags");
            else if (!mapped.Any(value => string.Equals(value, rawGenre.Trim(), StringComparison.OrdinalIgnoreCase)))
                warnings.Add($"Airtable genre '{rawGenre}' mapped to workflow tag(s): {string.Join(", ", mapped)}");
            return mapped;
        }

        public IList<string> MapSituations(IList<string> sourceSituations, IList<string> warnings = null)
        {
            var mapped = new List<string>();
            if (sourceSituations == null) return mapped;
            warnings ??= new List<string>();
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Peak-time"] = "Peak Time", ["Montée"] = "Build-up", ["Warm-up"] = "Lounge",
                ["Club"] = "Main Floor", ["Festival"] = "Main Floor", ["Sunset"] = "Lounge",
                ["Apéro"] = "Lounge", ["After"] = "Morning"
            };
            foreach (var source in sourceSituations.Where(value => !string.IsNullOrWhiteSpace(value)))
            {
                var candidate = aliases.TryGetValue(source, out var alias) ? alias : source;
                var allowed = taxonomy.Situations.FirstOrDefault(value => string.Equals(value, candidate, StringComparison.OrdinalIgnoreCase));
                if (allowed == null)
                {
                    warnings.Add($"Airtable situation '{source}' is not represented in the workflow taxonomy and was ignored");
                    continue;
                }
                if (!mapped.Contains(allowed, StringComparer.Ordinal)) mapped.Add(allowed);
            }
            return mapped;
        }

        private static string NormalizeIdentity(string value)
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
