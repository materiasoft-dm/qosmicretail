namespace Mercurius.Services.Logging
{
    /// <summary>One line of the server's log, the same whichever store keeps it.</summary>
    public sealed class LogEntry
    {
        public long Id { get; set; }
        public DateTime TimeUtc { get; set; }
        public LogLevel Level { get; set; }

        /// <summary>The part of Mercurius that wrote it, or "Browser" / "App" for an error on someone's device.</summary>
        public string Source { get; set; } = "";
        public string Message { get; set; } = "";

        /// <summary>The whole exception, with the ones that caused it.</summary>
        public string? Details { get; set; }
        public string? UserName { get; set; }
        public int? TenantId { get; set; }

        /// <summary>For example "POST /api/sales/checkout", without the query: it can hold what someone searched for.</summary>
        public string? Request { get; set; }

        /// <summary>The audit trail's CorrelationId, so what a request changed can be found there.</summary>
        public string? RequestId { get; set; }
    }

    /// <summary>Which entries to read, newest first.</summary>
    public sealed record LogQuery(LogLevel MinLevel = LogLevel.Trace, string? Search = null, DateTime? FromUtc = null, DateTime? ToUtc = null,
        int Skip = 0, int Take = int.MaxValue)
    {
        // The same rules for every store: a database turns them into SQL, the file store runs them on what it read.
        public IQueryable<LogEntry> Filter(IQueryable<LogEntry> entries)
        {
            if (MinLevel > LogLevel.Trace) entries = entries.Where(e => e.Level >= MinLevel);
            if (FromUtc is { } from) entries = entries.Where(e => e.TimeUtc >= from);
            if (ToUtc is { } to) entries = entries.Where(e => e.TimeUtc < to);
            if (Search?.Trim().ToLowerInvariant() is { Length: > 0 } text)
            {
                entries = entries.Where(e => e.Message.ToLower().Contains(text) || e.Source.ToLower().Contains(text)
                    || (e.Details != null && e.Details.ToLower().Contains(text))
                    || (e.UserName != null && e.UserName.ToLower().Contains(text))
                    || (e.Request != null && e.Request.ToLower().Contains(text))
                    || (e.RequestId != null && e.RequestId.ToLower() == text));
            }
            return entries;
        }
    }

    /// <summary>
    /// Where the server's log is kept. "Logs:Store" in appsettings.json picks one of <see cref="LogStores"/>; another kind of
    /// store is a class of this interface and a line there. Nothing in here may write to an ILogger: that would come back here.
    /// </summary>
    public interface ILogStore
    {
        /// <summary>Finishes "Kept in …" on the Logs page.</summary>
        string Place { get; }

        void Write(IReadOnlyCollection<LogEntry> entries);

        IReadOnlyList<LogEntry> Read(LogQuery query);

        /// <param name="beforeUtc">Null deletes everything.</param>
        void Delete(DateTime? beforeUtc);
    }
}
