using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mercurius.Services.Logging
{
    /// <summary>
    /// The log as a table, LogEntries: in Mercurius's own database, or in a SQLite file of its own. The table isn't in the migrations:
    /// it belongs to whichever database the log is pointed at, so the store makes it there when it is missing.
    /// </summary>
    public sealed class DatabaseLogStore : ILogStore
    {
        private sealed class LogDb(DbContextOptions options) : DbContext(options)
        {
            protected override void OnModelCreating(ModelBuilder model) => model.Entity<LogEntry>(entry =>
            {
                entry.ToTable("LogEntries");
                entry.HasIndex(e => e.TimeUtc);
                entry.Property(e => e.Source).HasMaxLength(200);
                entry.Property(e => e.UserName).HasMaxLength(256);
                entry.Property(e => e.Request).HasMaxLength(300);
                entry.Property(e => e.RequestId).HasMaxLength(100);
            });
        }

        private readonly DbContextOptions _options;
        private bool _hasTable;

        public DatabaseLogStore(string place, Action<DbContextOptionsBuilder> connect)
        {
            Place = place;
            var options = new DbContextOptionsBuilder().UseLoggerFactory(NullLoggerFactory.Instance);
            connect(options);
            _options = options.Options;
        }

        public string Place { get; }

        public void Write(IReadOnlyCollection<LogEntry> entries)
        {
            using var db = Open();
            db.AddRange(entries);
            db.SaveChanges();
        }

        public IReadOnlyList<LogEntry> Read(LogQuery query)
        {
            using var db = Open();
            return query.Filter(db.Set<LogEntry>().AsNoTracking()).OrderByDescending(e => e.Id).Skip(query.Skip).Take(query.Take).ToList();
        }

        public void Delete(DateTime? beforeUtc)
        {
            using var db = Open();
            db.Set<LogEntry>().Where(e => beforeUtc == null || e.TimeUtc < beforeUtc).ExecuteDelete();
        }

        private LogDb Open()
        {
            var db = new LogDb(_options);
            if (_hasTable) return db;
            try
            {
                try
                {
                    _ = db.Set<LogEntry>().Any();
                }
                catch (DbException)
                {
                    // Only the table: on a first start the migrations are just making the database, and would fail if it were made here too.
                    db.GetService<IRelationalDatabaseCreator>().CreateTables();
                }
                _hasTable = true;
                return db;
            }
            catch
            {
                db.Dispose();
                throw;
            }
        }
    }
}
