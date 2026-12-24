using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mercurius.Services.Logging
{
    /// <summary>
    /// A file a day (UTC), an entry a line, as JSON: whatever an entry's text holds, it can't pass for another entry.
    /// The files can also be read without Mercurius, for example over FTP when it doesn't start.
    /// </summary>
    public sealed class FileLogStore : ILogStore
    {
        private const string Prefix = "mercurius_", Extension = ".log", DayFormat = "yyyyMMdd";

        private static readonly JsonSerializerOptions Json = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "'" stays "'": this is never put in a page as HTML
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _folder;

        public FileLogStore(string folder) => _folder = folder;

        public string Place => "files on the server";

        public void Write(IReadOnlyCollection<LogEntry> entries)
        {
            Directory.CreateDirectory(_folder);
            foreach (var day in entries.GroupBy(e => e.TimeUtc.Date))
            {
                using var writer = new StreamWriter(OpenToAppend(Path.Combine(_folder, Prefix + day.Key.ToString(DayFormat, CultureInfo.InvariantCulture) + Extension)));
                foreach (var entry in day) writer.WriteLine(JsonSerializer.Serialize(entry, Json));
            }
        }

        // One writer at a time: while the host replaces a running copy of the app by a new one, both write for a moment.
        private static FileStream OpenToAppend(string path)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                }
                catch (IOException) when (attempt < 10)
                {
                    Thread.Sleep(50);
                }
            }
        }

        public IReadOnlyList<LogEntry> Read(LogQuery query) => Files()
            .Where(f => (query.FromUtc == null || f.Day >= query.FromUtc.Value.Date) && (query.ToUtc == null || f.Day <= query.ToUtc.Value.Date))
            .OrderByDescending(f => f.Day)
            .SelectMany(f => query.Filter(Entries(f.Path).AsQueryable()).Reverse()) // read only as far back as needed
            .Skip(query.Skip).Take(query.Take).ToList();

        public void Delete(DateTime? beforeUtc)
        {
            foreach (var file in Files().Where(f => beforeUtc == null || f.Day < beforeUtc.Value.Date)) File.Delete(file.Path);
        }

        private List<(string Path, DateTime Day)> Files()
        {
            var files = new List<(string, DateTime)>();
            if (!Directory.Exists(_folder)) return files;
            foreach (var path in Directory.GetFiles(_folder, Prefix + "*" + Extension))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path)[Prefix.Length..], DayFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day)) files.Add((path, day));
            }
            return files;
        }

        private static List<LogEntry> Entries(string path)
        {
            var entries = new List<LogEntry>();
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                try
                {
                    if (JsonSerializer.Deserialize<LogEntry>(line, Json) is { } entry) entries.Add(entry);
                }
                catch (JsonException)
                {
                    // A line cut short when the server stopped, or from before 2026-12-24, when these files were plain text.
                }
            }
            return entries;
        }
    }
}
