using System;
using Microsoft.Data.SqlClient;

namespace Mercurius.Services
{
    /// <summary>
    /// Running on localhost (the Development environment) must never touch the live database. If SQL Server is
    /// chosen and the connection string points at another machine, the app refuses to start.
    /// "AllowRemoteDatabaseInDevelopment": true switches the check off for someone who really means it.
    /// </summary>
    public static class LocalDatabaseGuard
    {
        public static void Check(string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || IsLocal(connectionString)) return;
            throw new InvalidOperationException(
                $"Refusing to start: this is a Development run, but ConnectionStrings:SqlServer points at \"{new SqlConnectionStringBuilder(connectionString).DataSource}\", " +
                "which isn't this computer. Use your local SQL Server (see appsettings.Development.json), or set AllowRemoteDatabaseInDevelopment to true if you really mean it.");
        }

        public static bool IsLocal(string connectionString)
        {
            var server = new SqlConnectionStringBuilder(connectionString).DataSource.Trim();
            foreach (var protocol in new[] { "tcp:", "np:", "lpc:", "admin:" })
            {
                if (server.StartsWith(protocol, StringComparison.OrdinalIgnoreCase)) server = server[protocol.Length..];
            }
            // "host\instance,port"; a named pipe ("\\.\pipe\...") starts with the machine instead.
            if (server.StartsWith(@"\\", StringComparison.Ordinal)) server = server[2..];
            var host = server.Split('\\', ',')[0].Trim().Trim('[', ']');
            return host is "." or "::1" || host.StartsWith("127.", StringComparison.Ordinal)
                || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals("(local)", StringComparison.OrdinalIgnoreCase)
                || host.Equals("(localdb)", StringComparison.OrdinalIgnoreCase)
                || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
