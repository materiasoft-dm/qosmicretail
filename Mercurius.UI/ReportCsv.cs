namespace Mercurius.Client
{
    // CSV text for a report's export (Excel-friendly: callers prefix a BOM).
    public static class ReportCsv
    {
        public static string Cell(string value) =>
            value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

        public static string Build(IEnumerable<string> columns, IEnumerable<IEnumerable<string>> rows) =>
            string.Join("\r\n", new[] { columns }.Concat(rows).Select(l => string.Join(",", l.Select(Cell))));
    }
}
