using Microsoft.Extensions.Logging;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// Warnings and errors from the app (a page that throws, a failed sync) go to the console (on
    /// Android: logcat, tag DOTNET) and to logs/app.log next to the app's database, kept to ~1 MB, so
    /// a problem on a device can be looked at afterwards.
    /// </summary>
    public sealed class AppLoggerProvider : ILoggerProvider
    {
        private readonly string _path;
        private readonly object _lock = new();

        public AppLoggerProvider(AppOptions options)
        {
            var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.DatabasePath)) ?? ".", "logs");
            Directory.CreateDirectory(folder);
            _path = Path.Combine(folder, "app.log");
        }

        public ILogger CreateLogger(string categoryName) => new AppLogger(this, categoryName);

        public void Dispose() { }

        internal void Write(string line)
        {
            Console.WriteLine(line.Replace(Environment.NewLine, " | "));
            lock (_lock)
            {
                try
                {
                    var file = new FileInfo(_path);
                    if (file.Exists && file.Length > 1_000_000) File.Move(_path, _path + ".old", overwrite: true);
                    File.AppendAllText(_path, line + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private sealed class AppLogger : ILogger
        {
            private readonly AppLoggerProvider _provider;
            private readonly string _category;

            public AppLogger(AppLoggerProvider provider, string category)
            {
                _provider = provider;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                _provider.Write($"mercurius {DateTime.UtcNow:O} {logLevel} {_category}: {formatter(state, exception)}{(exception == null ? "" : Environment.NewLine + exception)}");
            }
        }
    }
}
