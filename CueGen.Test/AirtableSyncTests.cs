using CueGen.Workflow;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CueGen.Test
{
    [TestFixture]
    public class AirtableSyncTests
    {
        private const string SpotifyId = "5lFNqg3eMNMuJsnFRKB460";

        [Test]
        public void OptionsLoadTrimsValuesAndKeepsExpectedDefaults()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AirtableSyncOptions.TokenVariable] = " pat-test ",
                [AirtableSyncOptions.BaseIdVariable] = " app123 ",
                [AirtableSyncOptions.TableIdVariable] = " tbl456 ",
                [AirtableSyncOptions.ViewVariable] = " A preparer "
            };

            var options = AirtableSyncOptions.Load(name => values.TryGetValue(name, out var value) ? value : null);

            Assert.That(options.Token, Is.EqualTo("pat-test"));
            Assert.That(options.BaseId, Is.EqualTo("app123"));
            Assert.That(options.TableId, Is.EqualTo("tbl456"));
            Assert.That(options.View, Is.EqualTo("A preparer"));
            Assert.That(options.StatusFieldName, Is.EqualTo("Statut"));
            Assert.That(options.PendingStatus, Is.EqualTo("À préparer dans Rekordbox"));
        }

        [Test]
        public void OptionsLoadRejectsMissingRequiredCredentials()
        {
            var exception = Assert.Throws<InvalidOperationException>(() => AirtableSyncOptions.Load(_ => null));
            Assert.That(exception.Message, Does.Contain(AirtableSyncOptions.TokenVariable));
            Assert.That(exception.Message, Does.Contain(AirtableSyncOptions.BaseIdVariable));
            Assert.That(exception.Message, Does.Contain(AirtableSyncOptions.TableIdVariable));
        }

        [Test]
        public void MatcherUsesExplicitSpotifyCandidateBeforeIsrc()
        {
            var result = new AirtableTrackMatcher().Match(
                new AirtableSourceRecord { SpotifyTrackId = SpotifyId, Isrc = "FR-AAA-12-12345" },
                new[]
                {
                    Candidate("spotify", spotifyId: SpotifyId, isrc: "OTHER"),
                    Candidate("isrc", isrc: "FR-AAA-12-12345")
                });

            Assert.That(result.Success, Is.True);
            Assert.That(result.Candidate.ContentId, Is.EqualTo("spotify"));
            Assert.That(result.Method, Is.EqualTo(AirtableTrackMatcher.SpotifyMethod));
        }

        [Test]
        public void MatcherDoesNotAssumeARekordboxSourceIdIsSpotify()
        {
            var result = new AirtableTrackMatcher().Match(
                new AirtableSourceRecord
                {
                    SpotifyTrackId = SpotifyId,
                    Title = "Open Eye Signal",
                    Artist = "Jon Hopkins"
                },
                new[] { Candidate("content", title: "Open Eye Signal", artist: "Jon Hopkins") });

            Assert.That(result.Success, Is.True);
            Assert.That(result.Method, Is.EqualTo(AirtableTrackMatcher.TitleArtistMethod));
        }

        [Test]
        public void MatcherNeverFallsBackToTitleOnly()
        {
            var result = new AirtableTrackMatcher().Match(
                new AirtableSourceRecord { Title = "Same title" },
                new[] { Candidate("one", title: "Same title", artist: "First") });

            Assert.That(result.Kind, Is.EqualTo(AirtableTrackMatchKind.NotFound));
            Assert.That(result.Diagnostic, Does.Contain("titre + artiste exact"));
        }

        [Test]
        public void MatcherDiagnosesAmbiguityAndMissingLocalFile()
        {
            var matcher = new AirtableTrackMatcher();
            var source = new AirtableSourceRecord { Isrc = "FR-AAA-12-12345", Title = "Track", Artist = "Artist" };
            var ambiguous = matcher.Match(source, new[]
            {
                Candidate("one", isrc: source.Isrc), Candidate("two", isrc: source.Isrc)
            });
            var missing = matcher.Match(source, new[] { Candidate("one", isrc: source.Isrc, fileExists: false) });

            Assert.That(ambiguous.Kind, Is.EqualTo(AirtableTrackMatchKind.Ambiguous));
            Assert.That(ambiguous.Diagnostic, Does.Contain("2 candidats"));
            Assert.That(missing.Kind, Is.EqualTo(AirtableTrackMatchKind.NotFound));
            Assert.That(missing.Diagnostic, Does.Contain("fichier local est absent"));
        }

        [Test]
        public void MapperBuildsWorkflowDocumentThroughPublicApi()
        {
            var mapper = new AirtableWorkflowMapper(WorkflowTaxonomy.LoadDefault());
            var warnings = new List<string>();
            var document = mapper.Map(
                new AirtableSourceRecord
                {
                    Title = "Track title",
                    Artist = "Artist name",
                    Isrc = "FR-AAA-12-12345",
                    RawGenre = "Afro House Remix",
                    Energy = 4,
                    Moods = new List<string> { "Énergique", "Sombre" },
                    Situations = new List<string> { "Festival", "Peak-time", "Unknown" }
                },
                Candidate("content", "Track title", "Artist name", isrc: "FR-AAA-12-12345"),
                warnings);

            Assert.That(document.Status, Is.EqualTo("Hot Cues"));
            Assert.That(document.Track.Isrc, Is.EqualTo("FR-AAA-12-12345"));
            Assert.That(document.Mood.Label, Is.EqualTo("Énergie"));
            Assert.That(document.Energy, Is.EqualTo(4));
            Assert.That(document.MyTags.Genres, Is.EquivalentTo(new[] { "Afro House", "House", "Remix" }));
            Assert.That(document.MyTags.Situations, Is.EquivalentTo(new[] { "Main Floor", "Peak Time" }));
            Assert.That(warnings, Has.Some.Contains("several moods"));
            Assert.That(warnings, Has.Some.Contains("Unknown"));
        }

        [Test]
        public void DryRunNeverPatchesAirtable()
        {
            var airtable = new FakeAirtableClient(new AirtableSourceRecord
            {
                Id = "rec1", Title = "Track", Artist = "Artist"
            });
            var service = new AirtableSyncService(
                new Config { DryRun = true },
                airtable,
                new FakeCatalog(Candidate("content", "Track", "Artist")),
                new AirtableTrackMatcher(),
                new AirtableWorkflowMapper(WorkflowTaxonomy.LoadDefault()),
                new SuccessfulImporter());

            var result = service.Synchronize();

            Assert.That(result.Success, Is.True);
            Assert.That(result.Tracks.Single().RekordbotState, Is.EqualTo(AirtableRekordbotStates.Ready));
            Assert.That(result.Tracks.Single().MatchMethod, Is.EqualTo(AirtableTrackMatcher.TitleArtistMethod));
            Assert.That(airtable.Updates, Is.Empty);
        }

        private static RekordboxTrackCandidate Candidate(
            string id,
            string title = "Track",
            string artist = "Artist",
            string spotifyId = null,
            string isrc = null,
            bool fileExists = true)
        {
            return new RekordboxTrackCandidate
            {
                ContentId = id,
                Title = title,
                Artist = artist,
                SpotifyTrackId = spotifyId,
                Isrc = isrc,
                Path = "/music/" + id + ".mp3",
                FileExists = fileExists
            };
        }

        private sealed class FakeAirtableClient : IAirtableClient
        {
            private readonly IList<AirtableSourceRecord> records;
            public IList<AirtableRecordUpdate> Updates { get; } = new List<AirtableRecordUpdate>();
            public FakeAirtableClient(params AirtableSourceRecord[] records) => this.records = records;
            public IList<AirtableSourceRecord> ListPendingRecords() => records;
            public void UpdateRecord(string recordId, AirtableRecordUpdate update) => Updates.Add(update);
        }

        private sealed class FakeCatalog : IRekordboxTrackCatalog
        {
            private readonly IList<RekordboxTrackCandidate> candidates;
            public FakeCatalog(params RekordboxTrackCandidate[] candidates) => this.candidates = candidates;
            public IList<RekordboxTrackCandidate> Load() => candidates;
        }

        private sealed class SuccessfulImporter : IWorkflowImportRunner
        {
            public WorkflowImportResult Import(WorkflowImportDocument document) => new WorkflowImportResult
            {
                Success = true,
                DryRun = true,
                ContentId = "content"
            };
        }
    }
}
