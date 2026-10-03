using CueGen.Analysis;
using CueGen.Workflow;
using Newtonsoft.Json;
using NUnit.Framework;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CueGen.Test
{
    [TestFixture]
    public class WorkflowHotCueRuleEngineTests
    {
        [Test]
        public void GeneratesCanonicalSlotsFromPhraseRolesAndExactBeatgridTimes()
        {
            var timeline = Timeline(
                161,
                (PhraseGroup.Intro, 0, 16),
                (PhraseGroup.Up, 16, 64),
                (PhraseGroup.Chorus, 64, 96),
                (PhraseGroup.Down, 96, 128),
                (PhraseGroup.Outro, 128, 160));
            timeline.Beats[32].TimeMs = 17123;
            timeline.Beats[144].TimeMs = 77999;
            SetVocalRange(timeline, 16, 20, 4);

            var proposal = Generate(timeline);

            Assert.That(proposal.Complete, Is.True);
            Assert.That(proposal.HotCues.Select(cue => cue.Slot), Is.EqualTo(new[] { "A", "B", "C", "D", "E", "H" }));
            Assert.That(proposal.HotCues.Select(cue => cue.Name), Is.EqualTo(new[]
            {
                "INTRO", "VOCAL", "DROP -32", "DROP 1", "BREAKDOWN", "LOOP"
            }));
            Assert.That(proposal.HotCues.Select(cue => cue.Color), Is.EqualTo(new[]
            {
                "Yellow", "Pink", "Green", "Red", "Purple", "Orange"
            }));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "C").PositionMs, Is.EqualTo(17123));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(16 * 500));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").VocalSectionVerified, Is.True);
            var loop = proposal.HotCues.Single(cue => cue.Slot == "H");
            Assert.That(loop.LoopBeats, Is.EqualTo(16));
            Assert.That(loop.LoopEndMs, Is.EqualTo(77999));
        }

        [Test]
        public void KeepsMinus32WhenItCoincidesWithTheVocalCue()
        {
            var timeline = Timeline(
                129,
                (PhraseGroup.Intro, 0, 32),
                (PhraseGroup.Up, 32, 64),
                (PhraseGroup.Chorus, 64, 96),
                (PhraseGroup.Down, 96, 112),
                (PhraseGroup.Outro, 112, 129));
            SetVocalRange(timeline, 32, 36, 4);

            var proposal = Generate(timeline);

            var cue = proposal.HotCues.Single(item => item.Slot == "C");
            Assert.That(cue.Name, Is.EqualTo("DROP -32"));
            Assert.That(cue.PositionMs, Is.EqualTo(32 * 500));
            Assert.That(cue.DropOffsetBeats, Is.EqualTo(32));
            Assert.That(cue.PhraseStartVerified, Is.True);
            Assert.That(proposal.Evidence.Single(item => item.Slot == "C").Rule, Is.EqualTo("drop_minus_32"));
        }

        [Test]
        public void UsesEarlyVocalForBAndLaterStrongVocalForFAndBridgeFallback()
        {
            var timeline = Timeline(
                105,
                (PhraseGroup.Intro, 0, 16),
                (PhraseGroup.Verse, 16, 48),
                (PhraseGroup.Chorus, 48, 80),
                (PhraseGroup.Bridge, 80, 96),
                (PhraseGroup.Outro, 96, 105));
            SetVocalRange(timeline, 20, 23, 3);
            SetVocalRange(timeline, 32, 42, 4);

            var proposal = Generate(timeline);

            Assert.That(proposal.Complete, Is.True);
            Assert.That(proposal.HotCues.Single(item => item.Slot == "B").PositionMs, Is.EqualTo(20 * 500));
            Assert.That(proposal.Evidence.Single(item => item.Slot == "B").Rule, Is.EqualTo("first_vocal_appearance_nearest_bar"));
            Assert.That(proposal.HotCues.Single(item => item.Slot == "F").PositionMs, Is.EqualTo(32 * 500));
            Assert.That(proposal.Evidence.Single(item => item.Slot == "E").Rule, Is.EqualTo("first_bridge_after_drop"));
            Assert.That(proposal.HotCues.Single(item => item.Slot == "H").LoopBeats, Is.EqualTo(8));
        }

        [Test]
        public void UsesFirstDownBeforeDropWhenNoBreakdownFollowsDrop()
        {
            var timeline = Timeline(129,
                (PhraseGroup.Intro, 0, 16), (PhraseGroup.Down, 16, 32),
                (PhraseGroup.Down, 32, 48), (PhraseGroup.Up, 48, 64),
                (PhraseGroup.Chorus, 64, 112), (PhraseGroup.Outro, 112, 129));

            var proposal = Generate(timeline);

            var breakdown = proposal.HotCues.Single(cue => cue.Slot == "E");
            Assert.That(breakdown.PositionMs, Is.EqualTo(8000));
            Assert.That(breakdown.PhraseStartVerified, Is.True);
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "E").Rule,
                Is.EqualTo("first_down_when_no_breakdown_after_drop"));
            Assert.That(proposal.Warnings, Has.None.Contains("E missing"));
        }

        [TestCase(PhraseGroup.Down, "first_down_after_drop")]
        [TestCase(PhraseGroup.Bridge, "first_bridge_after_drop")]
        public void KeepsBreakdownAfterDropAheadOfEarlierDown(PhraseGroup laterGroup, string rule)
        {
            var timeline = Timeline(129,
                (PhraseGroup.Intro, 0, 16), (PhraseGroup.Down, 16, 32),
                (PhraseGroup.Up, 32, 64), (PhraseGroup.Chorus, 64, 96),
                (laterGroup, 96, 112), (PhraseGroup.Outro, 112, 129));

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "E").PositionMs, Is.EqualTo(48000));
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "E").Rule, Is.EqualTo(rule));
        }

        [Test]
        public void OmitsEWhenOnlyABridgeBeforeDropExists()
        {
            var proposal = Generate(Timeline(129,
                (PhraseGroup.Intro, 0, 16), (PhraseGroup.Bridge, 16, 32),
                (PhraseGroup.Up, 32, 64), (PhraseGroup.Chorus, 64, 112),
                (PhraseGroup.Outro, 112, 129)));

            Assert.That(proposal.HotCues.Any(cue => cue.Slot == "E"), Is.False);
            Assert.That(proposal.Warnings, Has.Some.Contains("E missing"));
        }

        [Test]
        public void RealShowMeLoveUsesDownAtOneMinuteBeforeItsDrop()
        {
            var timeline = JsonConvert.DeserializeObject<WorkflowPhraseTimeline>(File.ReadAllText(
                Path.Combine(TestContext.CurrentContext.TestDirectory, "json", "show_me_love_timeline.json")));

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "D").PositionMs, Is.EqualTo(135000));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "E").PositionMs, Is.EqualTo(60000));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "F").PositionMs, Is.EqualTo(60000));
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "E").Rule,
                Is.EqualTo("first_down_when_no_breakdown_after_drop"));
        }

        [Test]
        public void KeepsShortVocalOnBWithoutInventingMainVocalCue()
        {
            var timeline = Timeline(
                129,
                (PhraseGroup.Intro, 0, 16),
                (PhraseGroup.Up, 16, 64),
                (PhraseGroup.Chorus, 64, 96),
                (PhraseGroup.Down, 96, 112),
                (PhraseGroup.Outro, 112, 129));
            SetVocalRange(timeline, 8, 11, 4);

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(4000));
            Assert.That(proposal.HotCues.Any(cue => cue.Slot == "F"), Is.False);
            Assert.That(proposal.Complete, Is.True);
        }

        [Test]
        public void IncludesTheFinalBeatInAnEndOfTrackVocalSection()
        {
            var timeline = Timeline(
                65,
                (PhraseGroup.Intro, 0, 8),
                (PhraseGroup.Up, 8, 32),
                (PhraseGroup.Chorus, 32, 48),
                (PhraseGroup.Down, 48, 56),
                (PhraseGroup.Outro, 56, 65));
            SetVocalRange(timeline, 61, 65, 2);

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(60 * 500));
        }

        [Test]
        public void TreatsTheVocalMeanThresholdAsInclusive()
        {
            var atThreshold = Timeline(
                65,
                (PhraseGroup.Intro, 0, 8),
                (PhraseGroup.Up, 8, 32),
                (PhraseGroup.Chorus, 32, 48),
                (PhraseGroup.Down, 48, 56),
                (PhraseGroup.Outro, 56, 65));
            SetVocalRange(atThreshold, 8, 12, 2);

            var belowThreshold = Timeline(
                65,
                (PhraseGroup.Intro, 0, 8),
                (PhraseGroup.Up, 8, 32),
                (PhraseGroup.Chorus, 32, 48),
                (PhraseGroup.Down, 48, 56),
                (PhraseGroup.Outro, 56, 65));
            SetVocalRange(belowThreshold, 8, 12, 1);

            Assert.That(Generate(atThreshold).HotCues.Select(cue => cue.Slot), Does.Contain("B"));
            Assert.That(Generate(belowThreshold).HotCues.Select(cue => cue.Slot), Does.Not.Contain("B"));
        }

        [Test]
        public void OmitsPreDropCueWhenDropHasFewerThan32PrecedingBeats()
        {
            var timeline = Timeline(
                57,
                (PhraseGroup.Intro, 0, 8),
                (PhraseGroup.Up, 8, 24),
                (PhraseGroup.Chorus, 24, 40),
                (PhraseGroup.Down, 40, 48),
                (PhraseGroup.Outro, 48, 57));
            SetVocalRange(timeline, 8, 12, 2);

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Select(cue => cue.Slot), Does.Not.Contain("C"));
            Assert.That(proposal.Warnings, Has.Some.Contains("fewer than 32 preceding beats"));
        }

        [Test]
        public void LeavesMissingRolesUnassignedInsteadOfInventingCues()
        {
            var proposal = Generate(Timeline(
                49,
                (PhraseGroup.Intro, 0, 16),
                (PhraseGroup.Verse, 16, 32),
                (PhraseGroup.Bridge, 32, 49)));

            Assert.That(proposal.Complete, Is.False);
            Assert.That(proposal.HotCues.Select(cue => cue.Slot), Is.EqualTo(new[] { "A", "H" }));
            Assert.That(proposal.Warnings, Has.Some.Contains("D missing"));
        }

        [TestCase(120, 8)]
        [TestCase(300, 8)]
        [TestCase(1000, 8)]
        [TestCase(1300, 12)]
        public void SnapsTheDetectedVocalOnsetToTheNearestBarStart(int offsetMs, int expectedBeat)
        {
            var timeline = Timeline(65,
                (PhraseGroup.Intro, 0, 16), (PhraseGroup.Chorus, 16, 48),
                (PhraseGroup.Outro, 48, 65));
            SetVocalRange(timeline, 8, 17, 8);
            var onset = (4000 + offsetMs) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            for (var index = 4000 * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000; index < onset; index++)
                timeline.VocalWaveformHeights[index] = 0;

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Single(c => c.Slot == "B").PositionMs,
                Is.EqualTo(timeline.GetTimeMs(expectedBeat)));
            Assert.That(proposal.Evidence.Single(e => e.Slot == "B").SourcePositionMs,
                Is.EqualTo(4000 + offsetMs));
        }

        [TestCase(0)]
        [TestCase(2000)]
        public void RealItsAKillaAnalysisUsesTheGeneralVocalRuleRegardlessOfAbsoluteTime(int shiftMs)
        {
            // Captured beatgrid and vocal PWV3 heights, without audio, title or content ID.
            var timeline = JsonConvert.DeserializeObject<WorkflowPhraseTimeline>(File.ReadAllText(
                Path.Combine(TestContext.CurrentContext.TestDirectory, "json", "its_a_killa_timeline.json")));
            foreach (var beat in timeline.Beats)
                beat.TimeMs += shiftMs;
            timeline.VocalWaveformHeights = Enumerable.Repeat((byte)0,
                shiftMs * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000)
                .Concat(timeline.VocalWaveformHeights).ToList();

            timeline.WaveformHeights = Enumerable.Repeat((byte)0,
                shiftMs * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000)
                .Concat(timeline.WaveformHeights).ToList();
            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Where(c => c.Slot != "B").Select(c => c.PositionMs),
                Is.EqualTo(new[] { 18, 22695, 37813, 151199 }.Select(ms => (int?)(ms + shiftMs))));
            Assert.That(proposal.HotCues.Any(c => c.Slot == "H"), Is.False);
            Assert.That(proposal.Evidence.Single(e => e.Slot == "B").SourcePositionMs,
                Is.EqualTo(7127 + shiftMs));
            Assert.That(proposal.HotCues.Single(c => c.Slot == "B").PositionMs,
                Is.EqualTo(7577 + shiftMs));
            var memories = new WorkflowMemoryCueRuleEngine().Generate(timeline,
                new List<WorkflowMemoryCueState>());
            Assert.That(memories.MemoryCues.Select(c => c.PositionMs),
                Is.EqualTo(new[] { 18, 45372, 60491, 75609, 90727, 105845, 120963, 136081, 166317 }
                    .Select(ms => ms + shiftMs)));
        }

        [Test]
        public void OmitsVocalCueWhenTheBeatgridHasNoBarStartMarkers()
        {
            var timeline = Timeline(65, (PhraseGroup.Intro, 0, 64));
            SetVocalRange(timeline, 8, 12, 8);
            foreach (var beat in timeline.Beats)
                beat.BeatNumber = 0;

            var proposal = Generate(timeline);

            Assert.That(proposal.HotCues.Any(c => c.Slot == "B"), Is.False);
            Assert.That(proposal.Warnings, Has.Some.Contains("no bar-start marker"));
        }

        [Test]
        public void SkipsTheMelodicBeginningOfOutroAndUsesARepeatingDownbeatLoop()
        {
            var timeline = Timeline(97, (PhraseGroup.Intro, 0, 32),
                (PhraseGroup.Chorus, 32, 64), (PhraseGroup.Outro, 64, 96));
            var first = timeline.GetTimeMs(64) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var end = timeline.GetTimeMs(68) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            for (var i = first; i < end; i++) timeline.WaveformHeights[i] = 15;

            var proposal = Generate(timeline);
            var h = proposal.HotCues.Single(c => c.Slot == "H");

            Assert.That(h.PositionMs, Is.GreaterThan(timeline.GetTimeMs(64)));
            Assert.That(timeline.Beats[proposal.Evidence.Single(e => e.Slot == "H").BeatIndex].BeatNumber,
                Is.EqualTo(1));
            Assert.That(h.LoopStartVerified, Is.True);
            Assert.That(h.PhraseStartVerified, Is.False);
            Assert.That(h.LoopBeats, Is.EqualTo(16));
            Assert.That(new WorkflowImportValidator(WorkflowTaxonomy.LoadDefault()).Validate(
                new WorkflowImportDocument {
                    SchemaVersion = "2.0", Status = "Mood",
                    Track = new WorkflowTrackIdentity { Path = "track.mp3", Title = "track" },
                    HotCues = proposal.HotCues
                }), Is.Empty);
        }

        [Test]
        public void OmitsAnOutroLoopWithMatchingEdgesButAnIrregularInterior()
        {
            var timeline = Timeline(81, (PhraseGroup.Chorus, 0, 64),
                (PhraseGroup.Outro, 64, 80));
            for (var beat = 64; beat < 80; beat++) {
                var start = timeline.GetTimeMs(beat) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
                var end = timeline.GetTimeMs(beat + 1) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
                var height = (byte)(beat < 72 ? 3 : 13);
                for (var i = start; i < end; i++) timeline.WaveformHeights[i] = height;
            }
            // Keep matching seam windows; the full motif comparison must still reject the loops.
            foreach (var beat in new[] {64, 68, 72, 76, 80}) {
                var center = timeline.GetTimeMs(beat) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
                for (var i = center - 15; i <= center + 15; i++) timeline.WaveformHeights[i] = 8;
            }

            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(c => c.Slot == "H").PositionMs, Is.LessThan(timeline.GetTimeMs(64)));
            Assert.That(proposal.Evidence.Single(c => c.Slot == "H").Rule, Does.Contain("body"));
        }

        [Test]
        public void OmitsOutroLoopsWithoutWaveformEvidenceOrWithOnlySilence()
        {
            var timeline = Timeline(81, (PhraseGroup.Chorus, 0, 64), (PhraseGroup.Outro, 64, 80));
            timeline.WaveformHeights.Clear();
            Assert.That(Generate(timeline).HotCues.Any(c => c.Slot == "H"), Is.False);
            timeline.WaveformHeights = Enumerable.Repeat((byte)0, 6200).ToList();
            Assert.That(Generate(timeline).HotCues.Any(c => c.Slot == "H"), Is.False);
        }

        [TestCase("brighter_days", 60976, 76214, 373357, 16)]
        [TestCase("yamore", 27998, 83998, 229998, 16)]
        [TestCase("lady", 8159, -1, 479, 8)]
        [TestCase("blue_berries", 30199, 75199, 2074, 8)]
        [TestCase("show_me_love", 13125, 60000, 236250, 16)]
        [TestCase("lately", 334, 107000, 334, 16)]
        [TestCase("technologic", 599, -1, 252937, 8)]
        public void RealLibraryExamplesUseEarlyBOptionalMainFAndPreferOutroLoops(
            string fixture, int expectedB, int expectedF, int expectedH, int length)
        {
            var timeline = JsonConvert.DeserializeObject<WorkflowPhraseTimeline>(File.ReadAllText(
                Path.Combine(TestContext.CurrentContext.TestDirectory, "json", fixture + "_timeline.json")));
            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(expectedB));
            if (expectedF < 0)
                Assert.That(proposal.HotCues.Any(cue => cue.Slot == "F"), Is.False);
            else
            {
                var main = proposal.HotCues.Single(cue => cue.Slot == "F");
                Assert.That(main.PositionMs, Is.EqualTo(expectedF));
                Assert.That(main.VocalSectionVerified, Is.True);
                Assert.That(main.Name, Is.EqualTo("VOCAL PRINCIPAL"));
            }
            var loop = proposal.HotCues.Single(cue => cue.Slot == "H");
            Assert.That(loop.PositionMs, Is.EqualTo(expectedH));
            Assert.That(loop.LoopBeats, Is.EqualTo(length));
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "H").Rule,
                Does.Contain(new[] { "lady", "blue_berries", "lately" }.Contains(fixture) ? "intro" : "outro"));
            Assert.That(new WorkflowImportValidator(WorkflowTaxonomy.LoadDefault()).Validate(
                new WorkflowImportDocument {
                    SchemaVersion = "2.0", Status = "Mood",
                    Track = new WorkflowTrackIdentity { Path = "track.mp3", Title = "track" },
                    HotCues = proposal.HotCues
                }), Is.Empty);
        }

        [Test]
        public void RejectsIsolatedStemLeakageButAcceptsAQuietFragmentedPhrase()
        {
            var timeline = Timeline(65, (PhraseGroup.Intro, 0, 64));
            SetVocalRange(timeline, 0, 1, 8);
            // The first fragment is only 200 ms, despite its high level.
            for (var i = 30; i < 75; i++) timeline.VocalWaveformHeights[i] = 0;
            SetVocalRange(timeline, 8, 10, 2);
            // Brief 100 ms pauses between quiet words must not exclude B.
            for (var i = 630; i < 645; i++) timeline.VocalWaveformHeights[i] = 0;
            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(4000));
            Assert.That(proposal.HotCues.Any(cue => cue.Slot == "F"), Is.False);
        }

        [Test]
        public void DoesNotDuplicateMainVocalsWhenTheFirstPhraseStartsQuietly()
        {
            var timeline = Timeline(65, (PhraseGroup.Intro, 0, 64));
            SetVocalRange(timeline, 8, 9, 2);
            SetVocalRange(timeline, 9, 16, 8);
            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(4000));
            Assert.That(proposal.HotCues.Any(cue => cue.Slot == "F"), Is.False);
        }

        [TestCase(0)]
        [TestCase(2000)]
        public void LongMainVocalPhraseEntryAllowsOneQuietBeatAndUsesStructuralSnapping(int shiftMs)
        {
            var timeline = Timeline(81, (PhraseGroup.Intro, 0, 32),
                (PhraseGroup.Up, 32, 48), (PhraseGroup.Chorus, 48, 80));
            SetVocalRange(timeline, 8, 10, 2);
            // A quieter first beat at a new phrase, followed by three strong beats.
            SetVocalRange(timeline, 32, 33, 1);
            SetVocalRange(timeline, 33, 44, 4);
            // An unrelated, short strong phrase in the middle of the intro is not main.
            SetVocalRange(timeline, 20, 23, 4);
            foreach (var beat in timeline.Beats) beat.TimeMs += shiftMs;
            timeline.VocalWaveformHeights = Enumerable.Repeat((byte)0, shiftMs * 150 / 1000)
                .Concat(timeline.VocalWaveformHeights).ToList();
            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "B").PositionMs, Is.EqualTo(4000 + shiftMs));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "F").PositionMs, Is.EqualTo(16000 + shiftMs));
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "F").Rule,
                Is.EqualTo("main_vocal_over_8_beats_nearest_phrase_or_4_bars"));
        }

        [Test]
        public void IntroFallbackRejectsIrregularCyclesAndVocals()
        {
            var timeline = Timeline(17, (PhraseGroup.Intro, 0, 16));
            SetVocalRange(timeline, 0, 16, 8);
            Assert.That(Generate(timeline).HotCues.Any(cue => cue.Slot == "H"), Is.False);
            timeline.VocalWaveformHeights.Clear();
            for (var i = 0; i < 600; i++) timeline.WaveformHeights[i] = 3;
            for (var i = 600; i < 1200; i++) timeline.WaveformHeights[i] = 13;
            Assert.That(Generate(timeline).HotCues.Any(cue => cue.Slot == "H"), Is.False);
        }

        [TestCase(8, false)]
        [TestCase(9, true)]
        public void MainVocalMustLastMoreThanTwoMeasures(int beats, bool expectedF)
        {
            var timeline = Timeline(81, (PhraseGroup.Intro, 0, 16),
                (PhraseGroup.Up, 16, 64), (PhraseGroup.Outro, 64, 80));
            SetVocalRange(timeline, 8, 10, 4);
            SetVocalRange(timeline, 32, 32 + beats, 4);
            Assert.That(Generate(timeline).HotCues.Any(cue => cue.Slot == "F"), Is.EqualTo(expectedF));
        }

        [TestCase(13500, 24)]
        [TestCase(17250, 32)]
        [TestCase(18000, 32)]
        public void StructuralSnapUsesPhraseChangesAndSixteenBeatBlocks(int onsetMs, int expectedBeat)
        {
            var timeline = Timeline(81, (PhraseGroup.Intro, 0, 24),
                (PhraseGroup.Up, 24, 32), (PhraseGroup.Chorus, 32, 80));
            Assert.That(timeline.FindNearestPhraseOrFourBarIndex(onsetMs), Is.EqualTo(expectedBeat));
        }

        [Test]
        public void SixteenBeatLoopWinsEvenWhenEightHasALowerSeamScore()
        {
            var timeline = Timeline(65, (PhraseGroup.Outro, 32, 64));
            // Both lengths are safe; the longer loop must win regardless of score.
            var center = timeline.GetTimeMs(48) * 150 / 1000;
            for (var i = center - 15; i <= center + 15; i++) timeline.WaveformHeights[i] = 9;
            var loop = Generate(timeline).HotCues.Single(cue => cue.Slot == "H");
            Assert.That(loop.LoopBeats, Is.EqualTo(16));
        }

        [Test]
        public void BodyFallbackFindsARegularLoopWhenIntroAndOutroAreSilent()
        {
            var timeline = Timeline(97, (PhraseGroup.Intro, 0, 32),
                (PhraseGroup.Down, 32, 64), (PhraseGroup.Outro, 64, 96));
            timeline.WaveformHeights = Enumerable.Repeat((byte)0, timeline.WaveformHeights.Count).ToList();
            for (var i = 2400; i < 4800; i++) timeline.WaveformHeights[i] = 8;
            var proposal = Generate(timeline);
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "H").LoopBeats, Is.EqualTo(16));
            Assert.That(proposal.Evidence.Single(cue => cue.Slot == "H").Rule, Does.Contain("body"));
            Assert.That(proposal.HotCues.Single(cue => cue.Slot == "H").PositionMs, Is.InRange(16000, 23000));
        }

        private static WorkflowHotCueProposal Generate(WorkflowPhraseTimeline timeline)
        {
            return new WorkflowHotCueRuleEngine().Generate(timeline, WorkflowTaxonomy.LoadDefault());
        }

        private static WorkflowPhraseTimeline Timeline(
            int beatCount,
            params (PhraseGroup Group, int Start, int End)[] phrases)
        {
            return new WorkflowPhraseTimeline
            {
                Beats = Enumerable.Range(0, beatCount)
                    .Select(index => new WorkflowBeatPoint
                    {
                        Index = index,
                        TimeMs = index * 500,
                        BeatNumber = index % 4 + 1
                    })
                    .ToList(),
                Phrases = phrases.Select((phrase, index) => new WorkflowPhraseSpan
                {
                    PhraseNumber = index + 1,
                    Group = phrase.Group,
                    StartBeatIndex = phrase.Start,
                    EndBeatIndexExclusive = phrase.End
                }).ToList(),
                WaveformHeights = Enumerable.Repeat(
                    (byte)8,
                    (beatCount * 500 + 500) * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000)
                    .ToList(),
                VocalWaveformHeights = Enumerable.Repeat(
                    (byte)0,
                    beatCount * 500 * WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000)
                    .ToList()
            };
        }

        private static void SetVocalRange(
            WorkflowPhraseTimeline timeline,
            int startBeatIndex,
            int endBeatIndexExclusive,
            byte height)
        {
            var start = timeline.GetTimeMs(startBeatIndex) *
                WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000;
            var end = endBeatIndexExclusive < timeline.Beats.Count
                ? timeline.GetTimeMs(endBeatIndexExclusive) *
                    WorkflowPhraseTimeline.WaveformPointsPerSecond / 1000
                : timeline.VocalWaveformHeights.Count;
            for (var index = start; index < end; index++)
                timeline.VocalWaveformHeights[index] = height;
        }
    }
}
