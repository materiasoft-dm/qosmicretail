using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Mercurius.Shared.Customers;
using Mercurius.Shared.Invoices;
using Mercurius.Shared.Suppliers;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// Answers list reads (search, page, sort, date range) from the rows OfflineDataSync downloaded,
    /// when the server can't be reached. Each list mirrors its server endpoint's filter and order
    /// (InvoicesApiController.Get, CustomersApiController.Get, SuppliersApiController.Get), so any
    /// search a person types works offline, not just the addresses already opened.
    /// Invoices only go back <see cref="OfflineDataSync.InvoiceDays"/> days.
    /// </summary>
    public sealed class OfflineListQueries
    {
        public const string Invoices = "invoices";
        public const string Customers = "customers";
        public const string Suppliers = "suppliers";

        private readonly AppDatabase _db;

        public OfflineListQueries(AppDatabase db) => _db = db;

        public static string SyncedKey(string userId, string kind) => $"offline-data:{userId}:{kind}:synced";

        public static string? KindFor(Uri uri) => uri.AbsolutePath.ToLowerInvariant().TrimEnd('/') switch
        {
            "/api/invoice-list" => Invoices,
            "/api/customers" => Customers,
            "/api/suppliers" => Suppliers,
            _ => null
        };

        /// <summary>The answer from the downloaded rows, or null when this list isn't kept or never synced.</summary>
        public async Task<HttpResponseMessage?> TryAnswerAsync(string userId, Uri uri)
        {
            var kind = KindFor(uri);
            if (kind == null) return null;
            var synced = await _db.GetSettingAsync(SyncedKey(userId, kind));
            if (synced == null) return null;

            var q = ParseQuery(uri.Query);
            var search = (Get(q, "search") ?? "").Trim().ToLowerInvariant();
            var page = Math.Max(1, GetInt(q, "page") ?? 1);
            var pageSize = Math.Clamp(GetInt(q, "pageSize") ?? 25, 1, 200);
            var rows = await LoadAsync(userId, kind);

            object result = kind switch
            {
                Invoices => QueryInvoices(rows, q, search, page, pageSize),
                Customers => Page(rows.Select(Read<CustomerListItemDto>)
                    .Where(c => search.Length == 0 || new[] { c.FirstName, c.MiddleName, c.LastName, c.ContactNumber, c.EmailAddress }
                        .Any(f => f != null && f.ToLowerInvariant().Contains(search)))
                    .OrderByDescending(c => c.IsActive).ThenByDescending(c => c.Id), page, pageSize,
                    (items, total) => new CustomerListResultDto { Items = items, Total = total }),
                _ => Page(rows.Select(Read<SupplierListItemDto>)
                    .Where(s => search.Length == 0 || s.Name.ToLowerInvariant().Contains(search))
                    .OrderByDescending(s => s.IsActive).ThenBy(s => s.Name, StringComparer.Ordinal), page, pageSize,
                    (items, total) => new SupplierListResultDto { Items = items, Total = total })
            };

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(result, result.GetType(), OfflineDataSync.Json), Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("X-Mercurius-Offline", synced);
            return response;
        }

        private static InvoiceListResultDto QueryInvoices(List<string> rows, Dictionary<string, string> q, string search, int page, int pageSize)
        {
            var items = rows.Select(Read<InvoiceListItemDto>);
            DateTime? from = GetDate(q, "from"), to = GetDate(q, "to");
            if (from.HasValue && to.HasValue && from > to) (from, to) = (to, from);
            var offset = TimeSpan.FromMinutes(Math.Clamp(GetInt(q, "utcOffsetMinutes") ?? (int)DateTimeOffset.Now.Offset.TotalMinutes, -14 * 60, 14 * 60));
            if (from.HasValue)
            {
                var fromUtc = from.Value.Date - offset;
                items = items.Where(i => i.InvoiceDate >= fromUtc);
            }
            if (to.HasValue)
            {
                var toUtcExclusive = to.Value.Date.AddDays(1) - offset;
                items = items.Where(i => i.InvoiceDate < toUtcExclusive);
            }
            if (search.Length > 0)
            {
                items = items.Where(i => i.InvoiceNumber.ToLowerInvariant().Contains(search) || i.CustomerName.ToLowerInvariant().Contains(search)
                    || i.Lines.Any(l => l.ProductName.ToLowerInvariant().Contains(search)));
            }
            var desc = !string.Equals(Get(q, "desc"), "false", StringComparison.OrdinalIgnoreCase);
            Func<InvoiceListItemDto, object?> key = (Get(q, "sortBy") ?? "date").ToLowerInvariant() switch
            {
                "number" => i => i.InvoiceNumber,
                "due" => i => i.InvoiceDueDate,
                "status" => i => i.StatusId,
                "paid" => i => i.PaidAmount,
                _ => i => i.InvoiceDate
            };
            var ordered = (desc ? items.OrderByDescending(key) : items.OrderBy(key)).ThenByDescending(i => i.Id);
            return Page(ordered, page, pageSize, (list, total) => new InvoiceListResultDto { Items = list, Total = total });
        }

        private static TResult Page<T, TResult>(IEnumerable<T> rows, int page, int pageSize, Func<List<T>, int, TResult> make)
        {
            var all = rows.ToList();
            return make(all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), all.Count);
        }

        private static T Read<T>(string json) where T : new() => JsonSerializer.Deserialize<T>(json, OfflineDataSync.Json) ?? new T();

        private async Task<List<string>> LoadAsync(string userId, string kind)
        {
            var rows = new List<string>();
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM records WHERE user_id = $user AND kind = $kind";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$kind", kind);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                result[Uri.UnescapeDataString(pair[0])] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
            }
            return result;
        }

        private static string? Get(Dictionary<string, string> q, string name) => q.TryGetValue(name, out var v) ? v : null;

        private static int? GetInt(Dictionary<string, string> q, string name) =>
            int.TryParse(Get(q, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

        private static DateTime? GetDate(Dictionary<string, string> q, string name) =>
            DateTime.TryParseExact(Get(q, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var v) ? v : null;
    }
}
