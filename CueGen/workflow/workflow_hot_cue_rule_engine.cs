using CueGen.Analysis;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CueGen.Workflow
{
    public sealed class WorkflowHotCueRuleEngine
    {
        public const double MinimumVocalMeanWaveformHeight = 2.0;
        public const int MinimumVocalSectionBeats = 4;
        public const int MinimumMainVocalDurationBeats = 8;
        public const int MaximumMainVocalGapBeats = 2;
        public const double MaximumOutroRepetitionMeanDifference = 1.0;
        public WorkflowHotCueProposal Generate(
            WorkflowPhraseTimeline timeline,
            WorkflowTaxonomy taxonomy)
        {
            if (timeline == null)
                throw new ArgumentNullException(nameof(timeline));
            if (taxonomy == null)
                throw new ArgumentNullException(nameof(taxonomy));
            if (timeline.Beats == null || timeline.Beats.Count == 0)
                throw new InvalidOperationException("A beatgrid is required to generate Hot Cues");
            if (timeline.Phrases == null || timeline.Phrases.Count == 0)
                throw new InvalidOperationException("Phrase analysis is required to generate Hot Cues");

            var phrases = timeline.Phrases
                .OrderBy(phrase => phrase.StartBeatIndex)
                .ThenBy(phrase => phrase.PhraseNumber)
                .ToList();
            ValidateTimeline(timeline, phrases);

            var proposal = new WorkflowHotCueProposal();
            AddPhraseCue(proposal, taxonomy, timeline, "A", phrases[0], "first_phrase");
            AddFirstVocalCue(proposal, taxonomy, timeline);

            var dropIndex = FindDropIndex(phrases);
            if (dropIndex < 0)
            {
                proposal.Warnings.Add("D missing: no Chorus phrase was found");
                proposal.Warnings.Add("C missing: no primary drop was found");
                proposal.Warnings.Add("E missing: no primary drop was found");
            }
            else
            {
                var drop = phrases[dropIndex];
                AddPhraseCue(proposal, taxonomy, timeline, "D", drop, "first_up_chorus_or_first_chorus");
                AddPreDropCue(proposal, taxonomy, timeline, drop);

                var breakdown = phrases
                    .Skip(dropIndex + 1)
                    .FirstOrDefault(phrase => phrase.Group == PhraseGroup.Down) ??
                    phrases
                        .Skip(dropIndex + 1)
                        .FirstOrDefault(phrase => phrase.Group == PhraseGroup.Bridge);
                var usedFirstDownFallback = breakdown == null;
                if (usedFirstDownFallback)
                    breakdown = phrases.FirstOrDefault(phrase => phrase.Group == PhraseGroup.Down);
                if (breakdown == null)
                    proposal.Warnings.Add("E missing: no Down phrase or Bridge after the drop was found");
                else
                    AddPhraseCue(
                        proposal,
                        taxonomy,
                        timeline,
                        "E",
                        breakdown,
                        usedFirstDownFallback ? "first_down_when_no_breakdown_after_drop" :
                        breakdown.Group == PhraseGroup.Down ? "first_down_after_drop" : "first_bridge_after_drop");
            }

            AddOutroLoop(proposal, taxonomy, timeline, phrases);

            proposal.HotCues = proposal.HotCues
                .OrderBy(cue => cue.Slot, StringComparer.Ordinal)
                .ToList();
            var present = new HashSet<string>(proposal.HotCues.Select(cue => cue.Slot), StringComparer.Ordinal);
            proposal.Complete = taxonomy.HotCues
                .Where(pair => pair.Value.Required)
                .All(pair => present.Contains(pair.Key));
            return proposal;
        }

        private static void ValidateTimeline(
            WorkflowPhraseTimeline timeline,
            IList<WorkflowPhraseSpan> phrases)
        {
            var previousStart = -1;
            foreach (var phrase in phrases)
            {
                if (phrase.StartBeatIndex <= previousStart ||
                    phrase.StartBeatIndex < 0 ||
                    phrase.EndBeatIndexExclusive <= phrase.StartBeatIndex ||
                    phrase.EndBeatIndexExclusive > timeline.Beats.Count)
                {
                    throw new InvalidOperationException("The phrase timeline is invalid or non-monotone");
                }
                previousStart = phrase.StartBeatIndex;
            }
        }

        private static int FindDropIndex(IList<WorkflowPhraseSpan> phrases)
        {
            for (var index = 1; index < phrases.Count; index++)
            {
                if (phrases[index].Group == PhraseGroup.Chorus &&
                    phrases[index - 1].Group == PhraseGroup.Up)
                {
                    return index;
                }
            }
            for (var index = 0; index < phrases.Count; index++)
            {
                if (phrases[index].Group == PhraseGroup.Chorus)
                    return index;
            }
            return -1;
        }

        private static void AddPreDropCue(
            WorkflowHotCueProposal proposal,
            WorkflowTaxonomy taxonomy,
            WorkflowPhraseTimeline timeline,
            WorkflowPhraseSpan drop)
        {
            var beatIndex = drop.StartBeatIndex - 32;
            if (beatIndex < 0)
            {
                proposal.Warnings.Add("C missing: the primary drop has fewer than 32 preceding beats");
                return;
            }

            var mapping = GetMapping(taxonomy, "C");
            proposal.HotCues.Add(new WorkflowHotCue
            {
                Slot = "C",
                Name = mapping.Name,
                Color = mapping.Color,
                PositionMs = timeline.GetTimeMs(beatIndex),
                PhraseStartVerified = timeline.Phrases.Any(phrase => phrase.StartBeatIndex == beatIndex),
                DropOffsetBeats = 32
            });
            proposal.Evidence.Add(new WorkflowHotCueEvidence
            {
                Slot = "C",
                BeatIndex = beatIndex,
                PhraseNumber = null,
                Rule = "drop_minus_32"
            });
        }

        // PWV3 heights are quantized envelopes, not speech probabilities. Reject isolated
        // stem leakage while allowing short words separated by brief pauses.
        public const int MinimumFirstVocalActiveMilliseconds = 400;
        public const int MinimumFirstVocalSpanMilliseconds = 500;
        public const int MaximumFirstVocalGapMilliseconds = 200;

        private static void AddFirstVocalCue(
            WorkflowHotCueProposal proposal,
            WorkflowTaxonomy taxonomy,
            WorkflowPhraseTimeline timeline)
        {
            var first = FindFirstVocalAppearance(timeline);
            if (!first.HasValue)
            {
                var reason = timeline.VocalWaveformHeights == null || timeline.VocalWaveformHeights.Count == 0
                    ? "no vocal stem waveform analysis was provided"
                    : "no vocal appearance passes the short-phrase noise filter";
                proposal.Warnings.Add($"B missing: {reason}");
                return;
            }
            AddVocalCue(proposal, taxonomy, timeline, "B", first.Value.StartMs,
                "first_vocal_appearance_nearest_bar");

            var main = FindFirstLongMainVocalSection(timeline);
            if (!main.HasValue)
                return;
            if (main.Value.StartMs <= first.Value.EndMs)
                return; // The first appearance already belongs to the main section.
            var anchor = timeline.FindNearestPhraseOrFourBarIndex(main.Value.StartMs);
            if (!anchor.HasValue || proposal.HotCues.Any(cue =>
                cue.Slot == "B" && cue.PositionMs == timeline.GetTimeMs(anchor.Value)))
                return;
            AddVocalCue(proposal, taxonomy, timeline, "F", main.Value.StartMs,
                "main_vocal_over_8_beats_nearest_phrase_or_4_bars");
        }

        private static (int StartMs, int EndMs)? FindFirstLongMainVocalSection(WorkflowPhraseTimeline timeline)
        {
            var waveform = timeline.VocalWaveformHeights;
            if (waveform == null || waveform.Count == 0 || timeline.Beats.Count < 9)
                return null;
            var groups = new List<(int StartMs, int EndMs)>();
            var start = -1;
            var last = -1;
            var beatAtLastSample = 0;
            for (var index = 0; index < waveform.Count; index++)
            {
                if (waveform[index] < MinimumVocalMeanWaveformHeight)
                    continue;
                if (last >= 0)
                {
                    var lastMs = (int)Math.Round(last * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond);
                    var gapStart = Math.Min(beatAtLastSample, timeline.Beats.Count - 1 - MaximumMainVocalGapBeats);
                    var gapMs = timeline.GetTimeMs(gapStart + MaximumMainVocalGapBeats) - timeline.GetTimeMs(gapStart);
                    var currentMs = (int)Math.Round(index * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond);
                    if (currentMs - lastMs > gapMs)
                    {
                        groups.Add(((int)Math.Round(start * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond), lastMs));
                        start = -1;
                    }
                }
                if (start < 0)
                    start = index;
                last = index;
                var sampleMs = (int)Math.Round(index * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond);
                while (beatAtLastSample + 1 < timeline.Beats.Count && timeline.GetTimeMs(beatAtLastSample + 1) <= sampleMs)
                    beatAtLastSample++;
            }
            if (start >= 0)
                groups.Add(((int)Math.Round(start * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond),
                    (int)Math.Round(last * 1000.0 / WorkflowPhraseTimeline.WaveformPointsPerSecond)));

            var means = Enumerable.Range(0, timeline.Beats.Count)
                .Select(beat => GetVocalMeanHeight(timeline, beat)).ToArray();
            foreach (var group in groups)
            {
                var firstBeat = FindContainingBeat(timeline, group.StartMs);
                if (firstBeat + MinimumMainVocalDurationBeats >= timeline.Beats.Count ||
                    group.EndMs - group.StartMs <= timeline.GetTimeMs(firstBeat + MinimumMainVocalDurationBeats) - timeline.GetTimeMs(firstBeat))
                    continue;
                // Keep prominence evidence as well as duration. Short strong entries
                // no longer hide a later sung section, and quiet lead-ins can precede it.
                var lastBeat = FindContainingBeat(timeline, group.EndMs);
                var verified = Enumerable.Range(firstBeat, Math.Max(0, lastBeat - firstBeat - 2))
                    .Any(beat => means.Skip(beat).Take(4).All(mean => mean >= MinimumVocalMeanWaveformHeight) ||
                        (timeline.Phrases.Any(phrase => beat >= phrase.StartBeatIndex && beat < phrase.StartBeatIndex + 4) &&
                         means[beat] >= MinimumVocalMeanWaveformHeight / 2 &&
                         means.Skip(beat).Take(4).Count(mean => mean >= MinimumVocalMeanWaveformHeight) >= 3 &&
                         means.Skip(beat).Take(4).Average() >= MinimumVocalMeanWaveformHeight));
                if (!verified)
                    continue;
                var onset = group.StartMs;
                var phraseAtVoice = timeline.Phrases.LastOrDefault(phrase => phrase.StartBeatIndex <= firstBeat);
                var previous = groups.LastOrDefault(candidate => candidate.EndMs < group.StartMs);
                if (previous.EndMs > 0 && phraseAtVoice != null &&
                    previous.StartMs >= timeline.GetTimeMs(phraseAtVoice.StartBeatIndex) &&
                    firstBeat + 4 < timeline.Beats.Count &&
                    group.StartMs - previous.EndMs <= timeline.GetTimeMs(firstBeat + 4) - timeline.GetTimeMs(firstBeat) &&
                    previous.EndMs - previous.StartMs > timeline.GetTimeMs(firstBeat + 8) - timeline.GetTimeMs(firstBeat))
                    onset = previous.StartMs;
                return (onset, group.EndMs);
            }
            return null;
        }

        private static int FindContainingBeat(WorkflowPhraseTimeline timeline, int positionMs)
        {
            var low = 0;
            var high = timeline.Beats.Count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (timeline.GetTimeMs(middle) <= positionMs) low = middle;
                else high = middle - 1;
            }
            return low;
        }

        private static (int StartMs, int EndMs)? FindFirstVocalAppearance(WorkflowPhraseTimeline timeline)
        {
            var waveform = timeline.VocalWaveformHeights;
            if (waveform == null || waveform.Count == 0)
                return null;
            var points = WorkflowPhraseTimeline.WaveformPointsPerSecond;
            var maximumGap = MaximumFirstVocalGapMilliseconds * points / 1000;
            var minimumActive = MinimumFirstVocalActiveMilliseconds * points / 1000;
            var minimumSpan = MinimumFirstVocalSpanMilliseconds * points / 1000;
            var start = -1;
            var last = -1;
            var active = 0;
            (int StartMs, int EndMs)? accepted = null;
            for (var index = 0; index < waveform.Count; index++)
            {
                if (waveform[index] < MinimumVocalMeanWaveformHeight)
                    continue;
                if (start < 0 || index - last - 1 > maximumGap)
                {
                    if (accepted.HasValue)
                        return accepted;
                    start = index;
                    active = 0;
                }
                last = index;
                active++;
                if (active >= minimumActive && last - start >= minimumSpan)
                    accepted = ((int)Math.Round(start * 1000.0 / points),
                        (int)Math.Round((last + 1) * 1000.0 / points));
            }
            return accepted;
        }

        private static void AddVocalCue(
            WorkflowHotCueProposal proposal, WorkflowTaxonomy taxonomy,
            WorkflowPhraseTimeline timeline, string slot, int onsetMs, string rule)
        {
            var beatIndex = slot == "F"
                ? timeline.FindNearestPhraseOrFourBarIndex(onsetMs)
                : timeline.FindNearestDownbeatIndex(onsetMs);
            if (!beatIndex.HasValue)
            {
                proposal.Warnings.Add($"{slot} missing: the beatgrid has no bar-start marker");
                return;
            }
            var mapping = GetMapping(taxonomy, slot);
            proposal.HotCues.Add(new WorkflowHotCue
            {
                Slot = slot,
                Name = mapping.Name,
                Color = mapping.Color,
                PositionMs = timeline.GetTimeMs(beatIndex.Value),
                PhraseStartVerified = timeline.Phrases.Any(phrase => phrase.StartBeatIndex == beatIndex.Value),
                VocalSectionVerified = true
            });
            proposal.Evidence.Add(new WorkflowHotCueEvidence
            {
                Slot = slot,
                BeatIndex = beatIndex.Value,
                PhraseNumber = timeline.Phrases.FirstOrDefault(phrase =>
                    phrase.StartBeatIndex <= beatIndex.Value &&
                    phrase.EndBeatIndexExclusive > beatIndex.Value)?.PhraseNumber,
                Rule = rule,
                SourcePositionMs = onsetMs
            });
        }

        private static double GetVocalMeanHeight(WorkflowPhraseTimeline timeline, int beatIndex)
        {
            if (timeline.VocalWaveformHeights == null || timeline.VocalWaveformHeights.Count == 0)
                return 0;
            var start = (long)timeline.GetTimeMs(beatIndex) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var end = beatIndex + 1 < timeline.Beats.Count
                ? (long)timeline.GetTimeMs(beatIndex + 1) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000
                : timeline.VocalWaveformHeights.Count;
            start = Math.Max(0, Math.Min(start, timeline.VocalWaveformHeights.Count));
            end = Math.Max(start, Math.Min(end, timeline.VocalWaveformHeights.Count));
            if (end == start)
                return 0;

            long total = 0;
            for (var index = (int)start; index < (int)end; index++)
                total += timeline.VocalWaveformHeights[index];
            return total / (double)(end - start);
        }

        private static void AddOutroLoop(
            WorkflowHotCueProposal proposal, WorkflowTaxonomy taxonomy,
            WorkflowPhraseTimeline timeline, IList<WorkflowPhraseSpan> phrases)
        {
            var outro = phrases.LastOrDefault(phrase => phrase.Group == PhraseGroup.Outro);
            var intro = phrases.FirstOrDefault(phrase => phrase.Group == PhraseGroup.Intro);
            var regions = new List<(WorkflowPhraseSpan Phrase, string Rule)>();
            if (outro != null) regions.Add((outro, "outro"));
            if (intro != null) regions.Add((intro, "intro"));
            foreach (var region in regions)
            {
                var loop = FindLoop(timeline, new[] { region.Phrase }, region.Rule == "intro");
                if (loop.HasValue)
                {
                    AddLoopCue(proposal, taxonomy, timeline, loop.Value.Start, loop.Value.Length,
                        region.Phrase.PhraseNumber, region.Rule);
                    return;
                }
            }
            var body = phrases.Where(phrase => phrase != outro && phrase != intro).ToList();
            var bodyLoop = FindLoop(timeline, body, false);
            if (bodyLoop.HasValue)
            {
                var phrase = body.Single(span => bodyLoop.Value.Start >= span.StartBeatIndex &&
                    bodyLoop.Value.Start < span.EndBeatIndexExclusive);
                AddLoopCue(proposal, taxonomy, timeline, bodyLoop.Value.Start, bodyLoop.Value.Length,
                    phrase.PhraseNumber, "body");
                return;
            }
            proposal.Warnings.Add("H missing: no suitable repeating 16- or 8-beat loop was found in Outro, Intro or the rest of the track");
        }

        private static (int Start, int Length, double Score)? FindLoop(
            WorkflowPhraseTimeline timeline, IEnumerable<WorkflowPhraseSpan> regions, bool intro)
        {
            foreach (var length in new[] { 16, 8 })
            {
                var candidates = new List<(int Start, int Length, double Score)>();
                foreach (var region in regions)
                {
                    for (var start = region.StartBeatIndex;
                        start + length <= region.EndBeatIndexExclusive && start + length < timeline.Beats.Count;
                        start++)
                    {
                        var end = start + length;
                        if (timeline.Beats[start].BeatNumber != 1 || timeline.Beats[end].BeatNumber != 1)
                            continue;
                        var mean = WorkflowLoopAnalysis.CalculateMeanHeight(timeline, start, end);
                        var seam = intro
                            ? WorkflowLoopAnalysis.CalculateForwardSeamScore(timeline, start, end)
                            : WorkflowLoopAnalysis.CalculateSeamScore(timeline, start, end);
                        if (!mean.HasValue || mean < WorkflowMemoryCueRuleEngine.MinimumLoopMeanWaveformHeight ||
                            !seam.HasValue || seam > WorkflowMemoryCueRuleEngine.MaximumSeamMeanAbsoluteDifference)
                            continue;
                        var compared = end + length <= region.EndBeatIndexExclusive && end + length < timeline.Beats.Count
                            ? end : start - length >= region.StartBeatIndex ? start - length : start + length / 2;
                        var comparedLength = compared == start + length / 2 ? length / 2 : length;
                        var repeat = WorkflowLoopAnalysis.CalculateRepetitionScore(timeline, start, compared, comparedLength);
                        if (!repeat.HasValue || repeat > (intro ? 2.0 : MaximumOutroRepetitionMeanDifference))
                            continue;
                        if (intro)
                        {
                            if (comparedLength != length || Enumerable.Range(start, length)
                                .Any(beat => GetVocalMeanHeight(timeline, beat) >= MinimumVocalMeanWaveformHeight))
                                continue;
                            var beatMeans = WorkflowLoopAnalysis.CalculateBeatMeanRepetitionScore(timeline, start, compared, length);
                            if (!beatMeans.HasValue || beatMeans > 1.0)
                                continue;
                        }
                        candidates.Add((start, length, seam.Value + repeat.Value));
                    }
                }
                if (candidates.Count > 0)
                    return intro
                        ? candidates.OrderBy(candidate => candidate.Start).ThenBy(candidate => candidate.Score).First()
                        : candidates.OrderBy(candidate => candidate.Score).ThenBy(candidate => candidate.Start).First();
            }
            return null;
        }

        private static void AddLoopCue(
            WorkflowHotCueProposal proposal, WorkflowTaxonomy taxonomy, WorkflowPhraseTimeline timeline,
            int start, int length, int phraseNumber, string region)
        {
            var mapping = GetMapping(taxonomy, "H");
            proposal.HotCues.Add(new WorkflowHotCue {
                Slot = "H", Name = mapping.Name, Color = mapping.Color,
                PositionMs = timeline.GetTimeMs(start),
                PhraseStartVerified = timeline.Phrases.Any(phrase => phrase.StartBeatIndex == start),
                LoopStartVerified = true, LoopBeats = length,
                LoopEndMs = timeline.GetTimeMs(start + length)
            });
            proposal.Evidence.Add(new WorkflowHotCueEvidence {
                Slot = "H", BeatIndex = start, PhraseNumber = phraseNumber,
                Rule = $"clean_repeating_{region}_loop_{length}"
            });
        }

        private static void AddPhraseCue(
            WorkflowHotCueProposal proposal,
            WorkflowTaxonomy taxonomy,
            WorkflowPhraseTimeline timeline,
            string slot,
            WorkflowPhraseSpan phrase,
            string rule)
        {
            var mapping = GetMapping(taxonomy, slot);
            proposal.HotCues.Add(new WorkflowHotCue
            {
                Slot = slot,
                Name = mapping.Name,
                Color = mapping.Color,
                PositionMs = timeline.GetTimeMs(phrase.StartBeatIndex),
                PhraseStartVerified = true
            });
            proposal.Evidence.Add(new WorkflowHotCueEvidence
            {
                Slot = slot,
                BeatIndex = phrase.StartBeatIndex,
                PhraseNumber = phrase.PhraseNumber,
                Rule = rule
            });
        }

        private static WorkflowHotCueMapping GetMapping(WorkflowTaxonomy taxonomy, string slot)
        {
            if (!taxonomy.HotCues.TryGetValue(slot, out var mapping))
                throw new InvalidOperationException($"The workflow taxonomy does not define Hot Cue {slot}");
            return mapping;
        }
    }
}
