namespace Mercurius.Client
{
    // The server stores timestamps in UTC (DateTime.UtcNow) but they arrive here without a kind,
    // so they must be marked UTC before converting to the viewer's own time zone — the same
    // conversion the classic pages do in the browser with their <time class="local-time"> tags.
    public static class LocalTime
    {
        public static DateTime FromUtc(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

        public static string FormatDate(DateTime utc) => FromUtc(utc).ToString("yyyy-MM-dd");
        public static string FormatDate(DateTime? utc) => utc.HasValue ? FormatDate(utc.Value) : "—";

        public static string FormatDateTime(DateTime utc) => FromUtc(utc).ToString("yyyy-MM-dd HH:mm");
        public static string FormatDateTime(DateTime? utc) => utc.HasValue ? FormatDateTime(utc.Value) : "—";

        /// <summary>"9 Dec", or "9 Dec 2025" in another year.</summary>
        public static string FormatDay(DateTime utc)
        {
            var day = FromUtc(utc);
            return day.ToString(day.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy");
        }

        /// <summary>"just now", "5 min ago", "3 hours ago", "yesterday", "4 days ago".</summary>
        public static string Ago(DateTime utc)
        {
            var span = DateTime.UtcNow - utc;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min ago";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours} {((int)span.TotalHours == 1 ? "hour" : "hours")} ago";
            var days = (int)span.TotalDays;
            return days == 1 ? "yesterday" : $"{days} days ago";
        }
    }
}
