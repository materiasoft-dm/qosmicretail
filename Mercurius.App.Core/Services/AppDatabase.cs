using Microsoft.Data.Sqlite;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// The app's own SQLite database: one file in the app's data folder, which no browser setting,
    /// storage pressure or "clear browsing data" can remove. It holds:
    ///   settings  — the sign-in (token, claims, profile) and small values, by key;
    ///   products  — the till's catalog (replaced on every refresh, decremented by offline sales);
    ///   outbox    — changes made on this device the server hasn't confirmed yet, in order. Never
    ///               cleared by signing out: that would lose sales;
    ///   responses — the last answer the server gave to each read (GET), per user, so every page
    ///               already opened keeps working offline (what the web's service worker does);
    ///   records   — list rows downloaded in the background (OfflineDataSync), per user and kind, so
    ///               lists can be searched and paged offline (OfflineListQueries).
    /// Every call opens its own connection (pooled), in WAL mode, so the UI and the background sync
    /// can use it at the same time.
    /// </summary>
    public sealed class AppDatabase
    {
        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public AppDatabase(AppOptions options)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(options.DatabasePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = options.DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = true,
                DefaultTimeout = 30
            }.ToString();
        }

        public async Task<SqliteConnection> OpenAsync()
        {
            var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            if (!_initialized) await InitializeAsync(connection);
            return connection;
        }

        private async Task InitializeAsync(SqliteConnection connection)
        {
            await _initLock.WaitAsync();
            try
            {
                if (_initialized) return;
                await ExecuteAsync(connection, """
                    PRAGMA journal_mode = WAL;
                    PRAGMA synchronous = FULL;
                    CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS products (id INTEGER PRIMARY KEY, json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS outbox (id TEXT PRIMARY KEY, created_utc TEXT NOT NULL, json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS responses (
                        user_id TEXT NOT NULL, url TEXT NOT NULL, saved_utc TEXT NOT NULL,
                        content_type TEXT, body BLOB NOT NULL, PRIMARY KEY (user_id, url));
                    CREATE TABLE IF NOT EXISTS records (
                        user_id TEXT NOT NULL, kind TEXT NOT NULL, id INTEGER NOT NULL,
                        json TEXT NOT NULL, synced_utc TEXT NOT NULL, PRIMARY KEY (user_id, kind, id));
                    """);
                _initialized = true;
            }
            finally
            {
                _initLock.Release();
            }
        }

        public static async Task ExecuteAsync(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        public async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var connection = await OpenAsync();
            await ExecuteAsync(connection, sql, parameters);
        }

        public async Task<string?> GetSettingAsync(string key)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            return await command.ExecuteScalarAsync() as string;
        }

        public Task SetSettingAsync(string key, string? value) => value == null
            ? ExecuteAsync("DELETE FROM settings WHERE key = $key", ("$key", key))
            : ExecuteAsync("INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                ("$key", key), ("$value", value));
    }
}
