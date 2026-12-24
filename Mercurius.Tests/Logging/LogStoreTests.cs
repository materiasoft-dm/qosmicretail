using System;
using System.IO;
using System.Linq;
using System.Threading;
using Mercurius.Services.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Mercurius.Tests.Logging
{
    /// <summary>Files, the database and SQLite keep and find the same entries, and nothing is lost when a store can't be reached.</summary>
    public sealed class LogStoreTests : IDisposable
    {
        private static readonly DateTime Now = new(2026, 12, 24, 9, 30, 0, DateTimeKind.Utc);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "mercurius-log-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        public static TheoryData<string> Stores => new(LogStores.All);

        // "Database" is any database Mercurius runs on: here a SQLite one that already has tables, like Mercurius's own.
        private ILogStore Create(string store)
        {
            Directory.CreateDirectory(_folder);
            var database = $"Data Source={Path.Combine(_folder, "mercurius.sqlite")}";
            using (var connection = new SqliteConnection(database))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE IF NOT EXISTS Products (Id INTEGER)";
                command.ExecuteNonQuery();
            }
            return LogStores.Create(store, _folder, options => options.UseSqlite(database));
        }

        private static LogEntry Entry(string message, LogLevel level = LogLevel.Information, double hoursAgo = 0) => new()
        {
            TimeUtc = Now.AddHours(-hoursAgo), Level = level, Source = "SalesApiController", Message = message
        };

        [Theory, MemberData(nameof(Stores))]
        public void WhatIsWritten_IsReadBack_NewestFirst(string name)
        {
            var store = Create(name);
            Assert.Empty(store.Read(new LogQuery()));

            var full = Entry("Two\nlines, \"quotes\" and ₱", LogLevel.Error);
            full.Details = "System.Exception: no\n   at Somewhere";
            full.UserName = "shop\\ana";
            full.TenantId = 7;
            full.Request = "POST /api/sales/checkout";
            full.RequestId = "0HN1:00000001";
            store.Write(new[] { Entry("Yesterday", hoursAgo: 20), Entry("Earlier", hoursAgo: 1) });
            store.Write(new[] { full });

            Assert.Equal(new[] { full.Message, "Earlier", "Yesterday" }, store.Read(new LogQuery()).Select(e => e.Message));
            var read = store.Read(new LogQuery())[0];
            Assert.Equal((full.TimeUtc, full.Level, full.Source, full.Details, full.UserName, full.TenantId, full.Request, full.RequestId),
                (read.TimeUtc, read.Level, read.Source, read.Details, read.UserName, read.TenantId, read.Request, read.RequestId));
            Assert.Equal(new[] { "Earlier" }, store.Read(new LogQuery(Skip: 1, Take: 1)).Select(e => e.Message));
        }

        [Theory, MemberData(nameof(Stores))]
        public void Entries_AreFoundByLevelTextAndTime(string name)
        {
            var store = Create(name);
            var refused = Entry("Refused", LogLevel.Warning, hoursAgo: 2);
            refused.UserName = "Ana@shop.ph";
            refused.RequestId = "0HN1:00000002";
            store.Write(new[] { Entry("Old", LogLevel.Critical, hoursAgo: 50), refused, Entry("Sold", hoursAgo: 1), Entry("Broke", LogLevel.Error) });

            string[] Find(LogQuery query) => store.Read(query).Select(e => e.Message).ToArray();
            Assert.Equal(new[] { "Broke", "Refused", "Old" }, Find(new LogQuery(LogLevel.Warning)));
            Assert.Equal(new[] { "Refused" }, Find(new LogQuery(Search: " ana@SHOP ")));
            Assert.Equal(new[] { "Refused" }, Find(new LogQuery(Search: "0hn1:00000002")));
            Assert.Equal(new[] { "Sold", "Refused" }, Find(new LogQuery(FromUtc: Now.AddHours(-3), ToUtc: Now)));
        }

        [Theory, MemberData(nameof(Stores))]
        public void OldEntries_AreDeleted_AndAllOfThem(string name)
        {
            var store = Create(name);
            store.Write(new[] { Entry("Last month", hoursAgo: 24 * 31), Entry("Today") });

            store.Delete(Now.AddDays(-30));
            Assert.Equal("Today", Assert.Single(store.Read(new LogQuery())).Message);

            store.Delete(null);
            Assert.Empty(store.Read(new LogQuery()));
            store.Write(new[] { Entry("Goes on") });
            Assert.Single(store.Read(new LogQuery()));
        }

        [Fact]
        public void AFile_WithUnreadableLines_StillShowsTheOthers()
        {
            var store = Create(LogStores.File);
            store.Write(new[] { Entry("Before") });
            var file = Assert.Single(Directory.GetFiles(_folder, "mercurius_*.log"));
            File.AppendAllText(file, "UNHANDLED EXCEPTION\n{\"TimeUtc\":\"2026-12-24T09:\n");
            store.Write(new[] { Entry("After") });

            Assert.Equal(new[] { "After", "Before" }, store.Read(new LogQuery()).Select(e => e.Message));
        }

        private AppLog Log(ILogStore store) => new(store, Options.Create(new LogSettings { Folder = _folder }), new Host(), new HttpContextAccessor());

        [Fact]
        public void EverythingWritten_IsSavedBeforeItCloses()
        {
            var store = Create(LogStores.File);
            using (var log = Log(store))
            {
                var logger = log.CreateLogger("Mercurius.Services.Loyverse.LoyverseSyncService");
                for (var i = 0; i < 1200; i++) logger.LogInformation("Line {Number}", i);
                logger.LogError(new InvalidOperationException("No token", new IOException("Disk")), "Sync failed");
            }

            var entries = store.Read(new LogQuery());
            Assert.Equal(1201, entries.Count);
            Assert.Equal("Line 0", entries[^1].Message);
            Assert.Equal(("Sync failed", LogLevel.Error, "LoyverseSyncService"), (entries[0].Message, entries[0].Level, entries[0].Source));
            Assert.Contains("No token", entries[0].Details);
            Assert.Contains("Disk", entries[0].Details);
        }

        [Fact]
        public void WhenTheDatabaseCantBeReached_EntriesGoToTheFiles()
        {
            var unreachable = new DatabaseLogStore("the database", options => options.UseSqlite($"Data Source={Path.Combine(_folder, "missing", "x.sqlite")};Mode=ReadOnly"));
            using (var log = Log(unreachable)) log.CreateLogger("Mercurius.X").LogError("The database is down");

            var kept = new FileLogStore(_folder).Read(new LogQuery());
            Assert.Contains(kept, e => e.Message == "The database is down");
            Assert.Contains(kept, e => e.Message.Contains("couldn't be saved in the database") && e.Details != null);
        }

        [Fact]
        public void AStoreWithAnotherName_IsTheFiles() => Assert.IsType<FileLogStore>(Create("Elsewhere"));

        private sealed class Host : IWebHostEnvironment
        {
            public string ContentRootPath { get; set; } = "";
            public string WebRootPath { get; set; } = "";
            public string ApplicationName { get; set; } = "";
            public string EnvironmentName { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = null!;
            public IFileProvider WebRootFileProvider { get; set; } = null!;
        }
    }
}
