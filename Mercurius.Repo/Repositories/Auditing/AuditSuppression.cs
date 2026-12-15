using System;
using System.Threading;

namespace Mercurius.Repo.Repositories.Auditing
{
    /// <summary>
    /// Turns off <see cref="AuditSaveChangesInterceptor"/> for the current async flow, for bulk
    /// platform tooling that writes thousands of rows nobody would read one by one (the demo
    /// business seeder). The caller logs one summary row through IAuditLogger instead.
    /// </summary>
    public static class AuditSuppression
    {
        private static readonly AsyncLocal<int> Depth = new();

        public static bool IsSuppressed => Depth.Value > 0;

        public static IDisposable Begin()
        {
            Depth.Value++;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Depth.Value--;
            }
        }
    }
}
