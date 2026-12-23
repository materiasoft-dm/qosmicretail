using Microsoft.Data.SqlClient;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// The database one test run uses: made for the run and gone after it, with everything the tests saved. A SQLite
/// file by default. With E2E_SQLSERVER set, a database on a SQL Server instead, like live: "1" for this computer's
/// (Windows sign-in), or a connection string (its database name is ignored). Runs that were stopped halfway leave
/// theirs behind; the next run deletes those once they are a day old.
/// </summary>
public sealed class TestDatabase
{
    private const string SqlitePrefix = "e2e_";
    private const string SqlServerPrefix = "MercuriusE2E_";
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);

    private readonly string _folder;
    private readonly string? _server;

    public TestDatabase(string mercuriusDir)
    {
        _folder = mercuriusDir;
        var setting = Environment.GetEnvironmentVariable("E2E_SQLSERVER");
        _server = string.IsNullOrWhiteSpace(setting) ? null
            : setting.Trim() is "1" or "true" ? "Server=localhost;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connection Timeout=10"
            : setting;
        Name = (_server == null ? SqlitePrefix : SqlServerPrefix) + Guid.NewGuid().ToString("N");
    }

    public string Name { get; }
    public bool OnSqlServer => _server != null;

    /// <summary>Points the app at this database, whatever the developer's own settings say.</summary>
    public void Configure(IDictionary<string, string?> environment)
    {
        environment.Remove("ConnectionStrings__DefaultConnection");
        environment.Remove("ConnectionStrings__SqlServer");
        environment["MERCURIUS_DB"] = Name;
        environment["DatabaseProvider"] = _server == null ? "Sqlite" : "SqlServer";
        // The app makes the database itself when it applies its migrations at startup.
        if (_server != null) environment["ConnectionStrings__SqlServer"] = new SqlConnectionStringBuilder(_server) { InitialCatalog = Name }.ConnectionString;
    }

    /// <summary>Deletes this run's database (the app must have stopped).</summary>
    public async Task DeleteAsync()
    {
        if (_server == null) DeleteFiles(Name);
        else await DropAsync("name = @name", ("@name", Name));
    }

    public async Task DeleteLeftoversAsync()
    {
        var before = DateTime.UtcNow - LeftoverAge;
        foreach (var file in Directory.EnumerateFiles(_folder, SqlitePrefix + "*.sqlite").Where(f => File.GetLastWriteTimeUtc(f) < before).ToList())
        {
            DeleteFiles(Path.GetFileNameWithoutExtension(file));
        }
        if (_server != null)
        {
            // Compared on the server's own clock, which is what create_date is in.
            await DropAsync("name LIKE @prefix AND create_date < DATEADD(minute, @minutes, GETDATE())",
                ("@prefix", SqlServerPrefix.Replace("_", "[_]") + "%"), ("@minutes", -(int)LeftoverAge.TotalMinutes));
        }
    }

    private void DeleteFiles(string name)
    {
        foreach (var ending in new[] { ".sqlite", ".sqlite-shm", ".sqlite-wal" })
        {
            try { File.Delete(Path.Combine(_folder, name + ending)); } catch (IOException) { /* still in use: the next run tries again */ }
        }
    }

    private async Task DropAsync(string which, params (string Name, object Value)[] values)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(_server) { InitialCatalog = "master", Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        var names = new List<string>();
        await using (var find = new SqlCommand($"SELECT name FROM sys.databases WHERE {which}", connection))
        {
            foreach (var (name, value) in values) find.Parameters.AddWithValue(name, value);
            await using var reader = await find.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        }
        // Only ever this suite's own databases.
        foreach (var name in names.Where(n => n.StartsWith(SqlServerPrefix, StringComparison.Ordinal)))
        {
            await using var drop = new SqlCommand($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
