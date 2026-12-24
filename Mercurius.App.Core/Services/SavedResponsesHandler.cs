using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// What the web's service worker does for API reads, in the app's own database: every answer
    /// the server gives to a read (GET) is saved, per user; when the server can't be reached (no
    /// connection, or no answer within <see cref="AppOptions.ReadTimeout"/>), the page gets the last
    /// saved answer for that exact address, marked with an X-Mercurius-Offline header (when it was
    /// saved) so the top bar says it's showing saved data (OfflineDataHandler).
    /// Same exceptions as the worker: admin, security, sync and download endpoints are never saved,
    /// and a request marked "X-Mercurius-Offline-Fallback: none" (SyncService's own, the till's
    /// product search) never gets a saved answer.
    /// </summary>
    public sealed class SavedResponsesHandler : DelegatingHandler
    {
        // Kept in step with UNSAVED_API_PREFIXES in Mercurius.Client/wwwroot/service-worker.js.
        public static readonly string[] UnsavedPrefixes =
        {
            "/api/admin/", "/api/platform/", "/api/logs", "/api/audit-trail", "/api/downloads",
            "/api/products/import", "/api/auth/", "/api/sync/", "/api/roles", "/api/users", "/api/notifications"
        };

        private readonly AppDatabase _db;
        private readonly AppSession _session;
        private readonly AppOptions _options;
        private readonly OfflineListQueries _lists;

        public SavedResponsesHandler(AppDatabase db, AppSession session, AppOptions options)
        {
            _db = db;
            _lists = new OfflineListQueries(db);
            _session = session;
            _options = options;
        }

        public static bool IsSaved(Uri uri)
        {
            var path = uri.AbsolutePath.ToLowerInvariant();
            if (path.StartsWith("/productimages/")) return true;
            return path.StartsWith("/api/") && !UnsavedPrefixes.Any(p => path.StartsWith(p));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri == null || !IsSaved(request.RequestUri))
            {
                return await base.SendAsync(request, cancellationToken);
            }

            var userId = _session.UserId ?? "";
            var key = request.RequestUri.PathAndQuery;
            var wantsFallback = !(request.Headers.TryGetValues("X-Mercurius-Offline-Fallback", out var values) && values.Contains("none"));

            var network = SendAndSaveAsync(request, userId, key, cancellationToken);
            if (!wantsFallback) return await network;

            // A slow connection is treated like none, if there's something saved to show instead.
            var finished = await Task.WhenAny(network, Task.Delay(_options.ReadTimeout, cancellationToken));
            if (finished == network && network.Status == TaskStatus.RanToCompletion) return network.Result;

            cancellationToken.ThrowIfCancellationRequested();
            // A list the app downloads in the background (invoices, customers, suppliers) is answered
            // from those rows, so any search or page works offline; anything else from its saved copy.
            var saved = await _lists.TryAnswerAsync(userId, request.RequestUri) ?? await LoadAsync(userId, key);
            if (saved != null)
            {
                // Let a late answer still be saved for next time; nobody waits for it.
                _ = network.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); }, TaskScheduler.Default);
                return saved;
            }
            return await network;   // nothing saved: wait for the server (or its error) after all
        }

        private async Task<HttpResponseMessage> SendAndSaveAsync(HttpRequestMessage request, string userId, string key, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (response.StatusCode == HttpStatusCode.OK && (type.Contains("json") || type.StartsWith("image/")))
            {
                var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                try
                {
                    await _db.ExecuteAsync(
                        "INSERT INTO responses (user_id, url, saved_utc, content_type, body) VALUES ($user, $url, $saved, $type, $body) " +
                        "ON CONFLICT(user_id, url) DO UPDATE SET saved_utc = excluded.saved_utc, content_type = excluded.content_type, body = excluded.body",
                        ("$user", userId), ("$url", key), ("$saved", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)),
                        ("$type", response.Content.Headers.ContentType?.ToString()), ("$body", body));
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                {
                    // Saving is best effort: the page still gets its answer.
                }
                var replaced = new ByteArrayContent(body);
                foreach (var header in response.Content.Headers) replaced.Headers.TryAddWithoutValidation(header.Key, header.Value);
                response.Content = replaced;
            }
            return response;
        }

        private async Task<HttpResponseMessage?> LoadAsync(string userId, string key)
        {
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT saved_utc, content_type, body FROM responses WHERE user_id = $user AND url = $url";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$url", key);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return null;
            var content = new ByteArrayContent((byte[])reader["body"]);
            if (!reader.IsDBNull(1) && MediaTypeHeaderValue.TryParse(reader.GetString(1), out var contentType))
            {
                content.Headers.ContentType = contentType;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.TryAddWithoutValidation("X-Mercurius-Offline", reader.GetString(0));
            return response;
        }
    }
}
