using System;

namespace CueGen.Workflow
{
    internal static class WorkflowLoopAnalysis
    {
        internal static double? CalculateRepetitionScore(
            WorkflowPhraseTimeline timeline, int startBeatIndex, int comparedBeatIndex, int beats)
        {
            if (startBeatIndex < 0 || comparedBeatIndex < 0 ||
                startBeatIndex + beats >= timeline.Beats.Count ||
                comparedBeatIndex + beats >= timeline.Beats.Count)
                return null;

            const int samplesPerBeat = 16;
            long difference = 0;
            for (var beat = 0; beat < beats; beat++)
            {
                for (var sample = 0; sample < samplesPerBeat; sample++)
                {
                    var first = WaveformIndex(timeline, startBeatIndex + beat, sample, samplesPerBeat);
                    var second = WaveformIndex(timeline, comparedBeatIndex + beat, sample, samplesPerBeat);
                    if (first < 0 || second < 0 || first >= timeline.WaveformHeights.Count ||
                        second >= timeline.WaveformHeights.Count)
                        return null;
                    difference += Math.Abs(timeline.WaveformHeights[first] - timeline.WaveformHeights[second]);
                }
            }
            return difference / (double)(beats * samplesPerBeat);
        }

        internal static double? CalculateBeatMeanRepetitionScore(
            WorkflowPhraseTimeline timeline, int start, int compared, int beats)
        {
            double difference = 0;
            for (var beat = 0; beat < beats; beat++)
            {
                var first = CalculateMeanHeight(timeline, start + beat, start + beat + 1);
                var second = CalculateMeanHeight(timeline, compared + beat, compared + beat + 1);
                if (!first.HasValue || !second.HasValue)
                    return null;
                difference += Math.Abs(first.Value - second.Value);
            }
            return difference / beats;
        }

        internal static double? CalculateForwardSeamScore(
            WorkflowPhraseTimeline timeline, int startBeat, int endBeat)
        {
            // For an intro at the beginning of the audio, pre-roll is silence/fade-in.
            // Compare the attack after each boundary, rather than that unrelated pre-roll.
            var start = timeline.GetTimeMs(startBeat) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var end = timeline.GetTimeMs(endBeat) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var window = WorkflowMemoryCueRuleEngine.SeamWindowMilliseconds * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            if (start < 0 || end + window >= timeline.WaveformHeights.Count)
                return null;
            long difference = 0;
            for (var offset = 0; offset <= window; offset++)
                difference += Math.Abs(timeline.WaveformHeights[start + offset] - timeline.WaveformHeights[end + offset]);
            return difference / (double)(window + 1);
        }

        private static int WaveformIndex(WorkflowPhraseTimeline timeline, int beat, int sample, int samplesPerBeat)
        {
            var time = timeline.GetTimeMs(beat) +
                (timeline.GetTimeMs(beat + 1) - timeline.GetTimeMs(beat)) * sample / (double)samplesPerBeat;
            return (int)(time * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000);
        }

        internal static double? CalculateMeanHeight(
            WorkflowPhraseTimeline timeline,
            int startBeatIndex,
            int endBeatIndex)
        {
            var start = timeline.GetTimeMs(startBeatIndex) *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var end = timeline.GetTimeMs(endBeatIndex) *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            if (start < 0 || end <= start || end > timeline.WaveformHeights.Count)
                return null;

            long height = 0;
            for (var index = start; index < end; index++)
                height += timeline.WaveformHeights[index];
            return height / (double)(end - start);
        }

        internal static double? CalculateSeamScore(
            WorkflowPhraseTimeline timeline,
            int startBeatIndex,
            int endBeatIndex)
        {
            var startCenter = timeline.GetTimeMs(startBeatIndex) *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var endCenter = timeline.GetTimeMs(endBeatIndex) *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var radius = WorkflowMemoryCueRuleEngine.SeamWindowMilliseconds *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            if (startCenter - radius < 0 ||
                endCenter + radius >= timeline.WaveformHeights.Count)
            {
                return null;
            }

            long difference = 0;
            for (var offset = -radius; offset <= radius; offset++)
            {
                difference += Math.Abs(
                    timeline.WaveformHeights[startCenter + offset] -
                    timeline.WaveformHeights[endCenter + offset]);
            }

            return difference / (double)(radius * 2 + 1);
        }

    }
}
