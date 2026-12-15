using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Mercurius.Shared.Products;

namespace Mercurius.Services
{
    public class ImportJobState
    {
        public string JobId { get; set; } = "";
        // The business that started it: only its users can see the progress and report.
        public int TenantId { get; set; }
        // Queued, Parsing, Importing, Completed, Failed
        public string Status { get; set; } = "Queued";
        public int Total { get; set; }
        public int Processed { get; set; }
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public int Errors { get; set; }
        // Products whose stock from the file was recorded as an adjustment.
        public int StockAdjusted { get; set; }
        public List<string> Log { get; } = new();
        public string? FileName { get; set; }
        // "Loyverse import" or "CSV import".
        public string Source { get; set; } = "CSV import";
        // One per row that did something, in file order. Only the import thread adds to this, and
        // it's only read once the job is Completed.
        public List<ProductImportReportLineDto> ReportLines { get; } = new();
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? CompletedAt { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// In-memory, per-process tracker for background import jobs. Deliberately not persisted —
    /// an import realistically completes within the app's lifetime, and losing progress state on
    /// a restart (which would also kill the in-flight job itself) is an acceptable trade-off for
    /// not needing a database table just for this.
    /// </summary>
    public class ImportJobTracker
    {
        private readonly ConcurrentDictionary<string, ImportJobState> _jobs = new();

        public ImportJobState CreateJob(string jobId)
        {
            var job = new ImportJobState { JobId = jobId };
            _jobs[jobId] = job;
            return job;
        }

        public ImportJobState? Get(string jobId)
        {
            return _jobs.TryGetValue(jobId, out var job) ? job : null;
        }

        // The job, only if it belongs to this business.
        public ImportJobState? Get(string jobId, int tenantId)
        {
            var job = Get(jobId);
            return job != null && job.TenantId == tenantId ? job : null;
        }

        public void AppendLog(string jobId, string line)
        {
            if (_jobs.TryGetValue(jobId, out var job))
            {
                lock (job)
                {
                    job.Log.Add(line);
                }
            }
        }

        public List<string> SnapshotLog(ImportJobState job)
        {
            lock (job)
            {
                return new List<string>(job.Log);
            }
        }
    }
}
