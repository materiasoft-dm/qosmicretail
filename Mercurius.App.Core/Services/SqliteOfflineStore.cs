using System.Globalization;
using System.Text.Json;
using Mercurius.Client.Services;
using Mercurius.Shared.Products;
using Mercurius.Shared.Sales;

namespace Mercurius.App.Core.Services
{
    // The web's OfflineStoreService keeps the till's catalog and the outbox in the browser's
    // IndexedDB; the app keeps them in its own SQLite file (AppDatabase), where nothing but the app
    // itself can remove them. Same methods, same behaviour.
    public sealed class SqliteOfflineStore : OfflineStoreService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly AppDatabase _db;

        public SqliteOfflineStore(AppDatabase db) => _db = db;

        public override async Task ReplaceProductsAsync(List<OfflineProductDto> products)
        {
            await using var connection = await _db.OpenAsync();
            await using var transaction = connection.BeginTransaction();
            await using (var clear = connection.CreateCommand())
            {
                clear.CommandText = "DELETE FROM products";
                await clear.ExecuteNonQueryAsync();
            }
            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = "INSERT OR REPLACE INTO products (id, json) VALUES ($id, $json)";
                var id = insert.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
                var json = insert.Parameters.Add("$json", Microsoft.Data.Sqlite.SqliteType.Text);
                foreach (var product in products)
                {
                    id.Value = product.Id;
                    json.Value = JsonSerializer.Serialize(product, Json);
                    await insert.ExecuteNonQueryAsync();
                }
            }
            await transaction.CommitAsync();
        }

        public override Task<string?> GetCatalogOwnerAsync() => _db.GetSettingAsync(CatalogOwnerKey);

        public override Task SetCatalogOwnerAsync(string owner) => _db.SetSettingAsync(CatalogOwnerKey, owner);

        public override Task<string?> GetTicketAsync(string userId) => _db.GetSettingAsync(TicketKey(userId));

        public override Task SaveTicketAsync(string userId, string ticket) => _db.SetSettingAsync(TicketKey(userId), ticket);

        public override async Task<List<OfflineProductDto>> GetAllProductsAsync()
        {
            var products = new List<OfflineProductDto>();
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM products";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var product = JsonSerializer.Deserialize<OfflineProductDto>(reader.GetString(0), Json);
                if (product != null) products.Add(product);
            }
            return products;
        }

        public override async Task<List<OfflineProductDto>> FindProductsByCodeAsync(string code) =>
            ScannedCode.Find(await GetAllProductsAsync(), code, p => p.Barcode, p => p.ProductCode);

        public override Task SetProductBarcodeAsync(int productId, string barcode) => ChangeProductAsync(productId, p => p.Barcode = barcode);

        public override Task DecrementProductStockAsync(int productId, int quantity) => ChangeProductAsync(productId, p => p.Stock -= quantity);

        private async Task ChangeProductAsync(int productId, Action<OfflineProductDto> change)
        {
            await using var connection = await _db.OpenAsync();
            await using var transaction = connection.BeginTransaction();
            string? json;
            await using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT json FROM products WHERE id = $id";
                read.Parameters.AddWithValue("$id", productId);
                json = await read.ExecuteScalarAsync() as string;
            }
            var product = json == null ? null : JsonSerializer.Deserialize<OfflineProductDto>(json, Json);
            if (product != null)
            {
                change(product);
                await using var write = connection.CreateCommand();
                write.CommandText = "UPDATE products SET json = $json WHERE id = $id";
                write.Parameters.AddWithValue("$id", productId);
                write.Parameters.AddWithValue("$json", JsonSerializer.Serialize(product, Json));
                await write.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }

        public override Task PutOutboxEntryAsync(OutboxEntry entry) =>
            _db.ExecuteAsync(
                "INSERT INTO outbox (id, created_utc, json) VALUES ($id, $created, $json) " +
                "ON CONFLICT(id) DO UPDATE SET json = excluded.json",
                ("$id", entry.Id),
                ("$created", entry.CreatedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)),
                ("$json", JsonSerializer.Serialize(entry, Json)));

        public override async Task<List<OutboxEntry>> GetOutboxAsync()
        {
            var entries = new List<OutboxEntry>();
            await using var connection = await _db.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM outbox ORDER BY created_utc, rowid";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var entry = JsonSerializer.Deserialize<OutboxEntry>(reader.GetString(0), Json);
                if (entry != null) entries.Add(entry);
            }
            return entries;
        }

        public override Task RemoveOutboxEntryAsync(string id) =>
            _db.ExecuteAsync("DELETE FROM outbox WHERE id = $id", ("$id", id));

        // The web's pre-outbox queue never existed in the app.
        public override Task<List<OfflineSaleRequest>> GetLegacyPendingSalesAsync() => Task.FromResult(new List<OfflineSaleRequest>());

        public override Task RemoveLegacyPendingSaleAsync(Guid syncId) => Task.CompletedTask;
    }
}
