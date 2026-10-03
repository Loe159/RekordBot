using CueGen.Analysis;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CueGen.Workflow
{
    public sealed class WorkflowBeatPoint
    {
        public int Index { get; set; }
        public int TimeMs { get; set; }
        public int BeatNumber { get; set; }
    }

    public sealed class WorkflowPhraseSpan
    {
        public int PhraseNumber { get; set; }
        public PhraseGroup Group { get; set; }
        public int StartBeatIndex { get; set; }
        public int EndBeatIndexExclusive { get; set; }
    }

    public sealed class WorkflowPhraseTimeline
    {
        public const int WaveformPointsPerSecond = 150;

        public IList<WorkflowBeatPoint> Beats { get; set; } = new List<WorkflowBeatPoint>();
        public IList<WorkflowPhraseSpan> Phrases { get; set; } = new List<WorkflowPhraseSpan>();
        public IList<byte> WaveformHeights { get; set; } = new List<byte>();
        public IList<byte> VocalWaveformHeights { get; set; } = new List<byte>();

        public int GetTimeMs(int beatIndex)
        {
            if (beatIndex < 0 || beatIndex >= Beats.Count)
                throw new ArgumentOutOfRangeException(nameof(beatIndex));
            return Beats[beatIndex].TimeMs;
        }

        public int FindNearestBeatIndex(int positionMs)
        {
            return OrderByDistance(Enumerable.Range(0, Beats.Count), positionMs).First();
        }

        public int? FindNearestDownbeatIndex(int positionMs)
        {
            return OrderByDistance(Enumerable.Range(0, Beats.Count)
                .Where(index => Beats[index].BeatNumber == 1), positionMs)
                .Select(index => (int?)index).FirstOrDefault();
        }

        public int? FindNearestPhraseOrFourBarIndex(int positionMs)
        {
            var indices = Phrases.SelectMany(phrase => Enumerable.Range(0,
                (phrase.EndBeatIndexExclusive - phrase.StartBeatIndex + 15) / 16)
                .Select(block => phrase.StartBeatIndex + block * 16))
                .Where(index => index >= 0 && index < Beats.Count).Distinct();
            return OrderByDistance(indices, positionMs).Select(index => (int?)index).FirstOrDefault();
        }

        private IEnumerable<int> OrderByDistance(IEnumerable<int> indices, int positionMs)
        {
            return indices
                .OrderBy(index => Math.Abs((long)Beats[index].TimeMs - positionMs))
                .ThenBy(index => index);
        }
    }
}
