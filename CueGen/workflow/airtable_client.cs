using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;

namespace CueGen.Workflow
{
    public interface IAirtableClient
    {
        IList<AirtableSourceRecord> ListPendingRecords();
        void UpdateRecord(string recordId, AirtableRecordUpdate update);
    }

    public sealed class AirtableApiClient : IAirtableClient
    {
        private readonly AirtableSyncOptions options;
        private readonly HttpClient httpClient;

        public AirtableApiClient(AirtableSyncOptions options, HttpClient httpClient = null)
        {
            this.options = options ?? throw new ArgumentNullException(nameof(options));
            this.httpClient = httpClient ?? new HttpClient();
            if (this.httpClient.DefaultRequestHeaders.Authorization == null)
                this.httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        }

        public IList<AirtableSourceRecord> ListPendingRecords()
        {
            var records = new List<AirtableSourceRecord>();
            string offset = null;
            do
            {
                var query = new List<string>
                {
                    "pageSize=100",
                    "filterByFormula=" + Uri.EscapeDataString(BuildStatusFormula())
                };
                if (!string.IsNullOrWhiteSpace(options.View))
                    query.Add("view=" + Uri.EscapeDataString(options.View));
                if (!string.IsNullOrWhiteSpace(offset))
                    query.Add("offset=" + Uri.EscapeDataString(offset));

                using var response = httpClient.GetAsync(BuildTableUrl() + "?" + string.Join("&", query))
                    .GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                EnsureSuccess(response, body);
                var page = JObject.Parse(body);
                records.AddRange((page["records"] as JArray ?? new JArray()).OfType<JObject>().Select(ParseRecord));
                offset = page.Value<string>("offset");
                if (!string.IsNullOrWhiteSpace(offset))
                    Thread.Sleep(220);
            }
            while (!string.IsNullOrWhiteSpace(offset));

            return records;
        }

        public void UpdateRecord(string recordId, AirtableRecordUpdate update)
        {
            if (string.IsNullOrWhiteSpace(recordId))
                throw new ArgumentException("An Airtable record ID is required", nameof(recordId));
            if (update == null)
                throw new ArgumentNullException(nameof(update));

            var fields = new JObject
            {
                ["État RekordBot"] = update.RekordbotState,
                ["Erreur RekordBot"] = update.Error ?? string.Empty,
                ["Méthode de matching"] = update.MatchMethod ?? string.Empty,
                ["Dernière synchro"] = update.SynchronizedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)
            };
            var payload = new JObject { ["fields"] = fields, ["typecast"] = true };
            using var request = new HttpRequestMessage(
                new HttpMethod("PATCH"),
                BuildTableUrl() + "/" + Uri.EscapeDataString(recordId))
            {
                Content = new StringContent(payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json")
            };
            using var response = httpClient.SendAsync(request).GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            EnsureSuccess(response, body);
        }

        private AirtableSourceRecord ParseRecord(JObject record)
        {
            var fields = record["fields"] as JObject ?? new JObject();
            var spotifyUrl = ReadString(fields, "Lien Spotify");
            return new AirtableSourceRecord
            {
                Id = record.Value<string>("id"),
                Title = ReadString(fields, "Titre"),
                Artist = ReadString(fields, "Artiste"),
                SpotifyTrackId = ReadString(fields, "Spotify Track ID") ?? AirtableTrackMatcher.ExtractSpotifyTrackId(spotifyUrl),
                Isrc = ReadString(fields, "ISRC"),
                RawGenre = ReadString(fields, "Genre brut"),
                Energy = ReadInteger(fields, "Énergie"),
                Moods = ReadStringList(fields, "Mood"),
                Situations = ReadStringList(fields, "Situation"),
                SpotifyUrl = spotifyUrl,
                Comment = ReadString(fields, "Commentaire")
            };
        }

        private string BuildStatusFormula()
        {
            var field = options.StatusFieldName.Replace("}", "\\}");
            var status = options.PendingStatus.Replace("'", "\\'");
            return "{" + field + "}='" + status + "'";
        }

        private string BuildTableUrl()
        {
            return "https://api.airtable.com/v0/" +
                Uri.EscapeDataString(options.BaseId) + "/" + Uri.EscapeDataString(options.TableId);
        }

        private static string ReadString(JObject fields, string fieldName)
        {
            var token = fields.GetValue(fieldName, StringComparison.OrdinalIgnoreCase);
            return token?.Type == JTokenType.String ? token.Value<string>()?.Trim() : null;
        }

        private static int? ReadInteger(JObject fields, string fieldName)
        {
            var token = fields.GetValue(fieldName, StringComparison.OrdinalIgnoreCase);
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type == JTokenType.Integer)
                return token.Value<int>();
            if (token.Type == JTokenType.Float)
                return Convert.ToInt32(token.Value<double>(), CultureInfo.InvariantCulture);
            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }

        private static IList<string> ReadStringList(JObject fields, string fieldName)
        {
            var token = fields.GetValue(fieldName, StringComparison.OrdinalIgnoreCase);
            if (token is JArray array)
                return array.Values<string>().Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();
            if (token?.Type == JTokenType.String && !string.IsNullOrWhiteSpace(token.Value<string>()))
                return new List<string> { token.Value<string>().Trim() };
            return new List<string>();
        }

        private static void EnsureSuccess(HttpResponseMessage response, string body)
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Airtable API returned {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
        }
    }

    public sealed class AirtableSourceRecord
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string SpotifyTrackId { get; set; }
        public string Isrc { get; set; }
        public string RawGenre { get; set; }
        public int? Energy { get; set; }
        public IList<string> Moods { get; set; } = new List<string>();
        public IList<string> Situations { get; set; } = new List<string>();
        public string SpotifyUrl { get; set; }
        public string Comment { get; set; }
    }

    public sealed class AirtableRecordUpdate
    {
        public string RekordbotState { get; set; }
        public string Error { get; set; }
        public string MatchMethod { get; set; }
        public DateTime SynchronizedAtUtc { get; set; }
    }
}
