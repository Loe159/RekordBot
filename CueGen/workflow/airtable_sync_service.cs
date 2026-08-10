using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CueGen.Workflow
{
    public sealed class AirtableSyncOptions
    {
        public const string TokenVariable = "AIRTABLE_TOKEN";
        public const string BaseIdVariable = "AIRTABLE_BASE_ID";
        public const string TableIdVariable = "AIRTABLE_TABLE_ID";
        public const string ViewVariable = "AIRTABLE_VIEW";
        public const string PendingStatusVariable = "AIRTABLE_PENDING_STATUS";
        public const string StatusFieldVariable = "AIRTABLE_STATUS_FIELD";

        public string Token { get; set; }
        public string BaseId { get; set; }
        public string TableId { get; set; }
        public string View { get; set; }
        public string PendingStatus { get; set; } = "À préparer dans Rekordbox";
        public string StatusFieldName { get; set; } = "Statut";

        public static AirtableSyncOptions Load(Func<string, string> readEnvironment)
        {
            if (readEnvironment == null)
                throw new ArgumentNullException(nameof(readEnvironment));

            var options = new AirtableSyncOptions
            {
                Token = Clean(readEnvironment(TokenVariable)),
                BaseId = Clean(readEnvironment(BaseIdVariable)),
                TableId = Clean(readEnvironment(TableIdVariable)),
                View = Clean(readEnvironment(ViewVariable))
            };

            var pending = Clean(readEnvironment(PendingStatusVariable));
            if (!string.IsNullOrWhiteSpace(pending))
                options.PendingStatus = pending;
            var statusField = Clean(readEnvironment(StatusFieldVariable));
            if (!string.IsNullOrWhiteSpace(statusField))
                options.StatusFieldName = statusField;

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(options.Token)) missing.Add(TokenVariable);
            if (string.IsNullOrWhiteSpace(options.BaseId)) missing.Add(BaseIdVariable);
            if (string.IsNullOrWhiteSpace(options.TableId)) missing.Add(TableIdVariable);
            if (missing.Count > 0)
                throw new InvalidOperationException("Missing Airtable configuration: " + string.Join(", ", missing));

            return options;
        }

        private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static class AirtableRekordbotStates
    {
        public const string Pending = "À traiter";
        public const string FileFound = "Fichier trouvé";
        public const string FileMissing = "Fichier absent";
        public const string Ready = "Prêt pour Rekordbox";
        public const string Error = "Erreur";
    }

    public sealed class AirtableSyncService
    {
        private readonly Config config;
        private readonly IAirtableClient airtable;
        private readonly IRekordboxTrackCatalog catalog;
        private readonly AirtableTrackMatcher matcher;
        private readonly AirtableWorkflowMapper mapper;
        private readonly IWorkflowImportRunner importer;

        public AirtableSyncService(Config config, WorkflowTaxonomy taxonomy, AirtableSyncOptions options)
            : this(
                config,
                new AirtableApiClient(options),
                new RekordboxTrackCatalog(config),
                new AirtableTrackMatcher(),
                new AirtableWorkflowMapper(taxonomy),
                new WorkflowImportRunner(config, taxonomy))
        {
        }

        public AirtableSyncService(
            Config config,
            IAirtableClient airtable,
            IRekordboxTrackCatalog catalog,
            AirtableTrackMatcher matcher,
            AirtableWorkflowMapper mapper,
            IWorkflowImportRunner importer)
        {
            this.config = config ?? throw new ArgumentNullException(nameof(config));
            this.airtable = airtable ?? throw new ArgumentNullException(nameof(airtable));
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
            this.mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
            this.importer = importer ?? throw new ArgumentNullException(nameof(importer));
        }

        public AirtableSyncBatchResult Synchronize()
        {
            var batch = new AirtableSyncBatchResult { DryRun = config.DryRun };
            try
            {
                var records = airtable.ListPendingRecords();
                batch.SelectedCount = records.Count;
                var candidates = catalog.Load();
                foreach (var record in records)
                    SynchronizeRecord(record, candidates, batch);
            }
            catch (Exception exception)
            {
                batch.Errors.Add(exception.Message);
            }

            batch.Success = batch.Errors.Count == 0 && batch.Tracks.All(track => track.Errors.Count == 0);
            return batch;
        }

        private void SynchronizeRecord(
            AirtableSourceRecord record,
            IList<RekordboxTrackCandidate> candidates,
            AirtableSyncBatchResult batch)
        {
            var result = new AirtableSyncTrackResult
            {
                RecordId = record.Id,
                Title = record.Title,
                Artist = record.Artist,
                RekordbotState = AirtableRekordbotStates.Pending
            };
            batch.Tracks.Add(result);

            try
            {
                var match = matcher.Match(record, candidates);
                result.MatchMethod = match.Method;
                if (!match.Success)
                {
                    result.RekordbotState = match.Kind == AirtableTrackMatchKind.NotFound
                        ? AirtableRekordbotStates.FileMissing
                        : AirtableRekordbotStates.Error;
                    result.Errors.Add(match.Diagnostic);
                    return;
                }

                result.RekordbotState = AirtableRekordbotStates.FileFound;
                result.Path = match.Candidate.Path;
                var document = mapper.Map(record, match.Candidate, result.Warnings);
                var importResult = importer.Import(document);
                result.Import = importResult;
                if (!importResult.Success)
                {
                    result.RekordbotState = AirtableRekordbotStates.Error;
                    foreach (var error in importResult.Errors)
                        result.Errors.Add(error);
                    return;
                }

                result.RekordbotState = AirtableRekordbotStates.Ready;
            }
            catch (Exception exception)
            {
                result.RekordbotState = AirtableRekordbotStates.Error;
                result.Errors.Add(exception.Message);
            }
            finally
            {
                if (!config.DryRun)
                {
                    try
                    {
                        airtable.UpdateRecord(record.Id, new AirtableRecordUpdate
                        {
                            RekordbotState = result.RekordbotState,
                            Error = string.Join(" | ", result.Errors),
                            MatchMethod = result.MatchMethod,
                            SynchronizedAtUtc = DateTime.UtcNow
                        });
                        result.AirtableStatusUpdated = true;
                    }
                    catch (Exception exception)
                    {
                        result.Errors.Add("Airtable result update failed: " + exception.Message);
                    }
                }
            }
        }
    }

    public interface IWorkflowImportRunner
    {
        WorkflowImportResult Import(WorkflowImportDocument document);
    }

    public sealed class WorkflowImportRunner : IWorkflowImportRunner
    {
        private readonly WorkflowImportService service;

        public WorkflowImportRunner(Config config, WorkflowTaxonomy taxonomy)
        {
            service = new WorkflowImportService(config, taxonomy);
        }

        public WorkflowImportResult Import(WorkflowImportDocument document)
        {
            return service.ImportJson(JsonConvert.SerializeObject(document));
        }
    }

    public sealed class AirtableSyncBatchResult
    {
        public bool Success { get; set; }
        public bool DryRun { get; set; }
        public int SelectedCount { get; set; }
        public IList<AirtableSyncTrackResult> Tracks { get; set; } = new List<AirtableSyncTrackResult>();
        public IList<string> Errors { get; set; } = new List<string>();
    }

    public sealed class AirtableSyncTrackResult
    {
        public string RecordId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Path { get; set; }
        public string RekordbotState { get; set; }
        public string MatchMethod { get; set; }
        public WorkflowImportResult Import { get; set; }
        public bool AirtableStatusUpdated { get; set; }
        public IList<string> Warnings { get; set; } = new List<string>();
        public IList<string> Errors { get; set; } = new List<string>();
    }
}
