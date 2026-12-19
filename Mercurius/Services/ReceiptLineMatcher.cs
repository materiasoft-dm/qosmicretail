using System.Globalization;
using System.Text.RegularExpressions;
using Mercurius.Repo.Models;
using Mercurius.Shared.Shipments;

namespace Mercurius.Services
{
    /// <summary>
    /// Turns OCR text into conservative product/quantity suggestions. The caller must let staff
    /// review these values before a shipment is saved.
    /// </summary>
    public static partial class ReceiptLineMatcher
    {
        private static readonly Regex QuantityRegex = new("(?<![\\p{L}\\p{N}])\\d+(?:[.,]\\d+)?(?![\\p{L}\\p{N}])", RegexOptions.Compiled);
        private static readonly Regex DoseRegex = new("(\\d+(?:[.,]\\d+)?)\\s*(?:mg|mcg|g|ml|l|iu|%)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <param name="savedNames">Wordings saved for this supplier (normalized → product, Settings → Receipt names):
        /// a line that contains one is that product, whatever the scores say.</param>
        public static ReceiptScanResponseDto Match(string text, IReadOnlyCollection<Product> products,
            IReadOnlyDictionary<string, Product>? savedNames = null)
        {
            var result = new ReceiptScanResponseDto();
            var unmatched = new List<string>();
            // Longest first, so "paracetamol 500mg tablet" wins over "paracetamol".
            var saved = (savedNames ?? new Dictionary<string, Product>()).Where(k => k.Key.Length >= 4)
                .OrderByDescending(k => k.Key.Length).ToList();

            foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var line = raw.Trim().Trim('|', '•', '-', '—');
                if (line.Length < 3 || IsSummaryLine(line)) continue;

                var wording = " " + ReceiptWording.Normalize(line) + " ";
                var known = saved.FirstOrDefault(k => wording.Contains(" " + k.Key + " ", StringComparison.Ordinal));
                var candidates = known.Value != null
                    ? new List<(Product Product, decimal Score)> { (known.Value, 1m) }
                    : products
                    .Select(product => (Product: product, Score: Score(line, product)))
                    .Where(x => x.Score >= 0.65m)
                    .OrderByDescending(x => x.Score)
                    .Take(2)
                    .ToList();

                if (candidates.Count == 0)
                {
                    if (QuantityRegex.IsMatch(line) && unmatched.Count < 30) unmatched.Add(Shorten(line));
                    continue;
                }

                var quantity = ExtractQuantity(line, candidates[0].Product);
                if (candidates.Count > 1 && candidates[0].Score - candidates[1].Score < 0.08m)
                {
                    if (unmatched.Count < 30) unmatched.Add(Shorten(line));
                    continue;
                }

                var product = candidates[0].Product;
                if (!quantity.HasValue)
                {
                    if (unmatched.Count < 30) unmatched.Add(Shorten(line));
                    continue;
                }

                result.Suggestions.Add(new ReceiptScanItemDto
                {
                    ReceiptText = Shorten(line),
                    ProductId = product.Id,
                    ProductName = product.Name ?? string.Empty,
                    ProductCode = product.ProductCode ?? string.Empty,
                    Quantity = quantity,
                    UnitCost = product.CurrentCostPrice ?? 0m,
                    UnitSalePrice = product.CurrentSalePrice ?? 0m,
                    MatchConfidence = candidates[0].Score,
                    FromSavedName = known.Value != null
                });
            }

            result.UnmatchedLines = unmatched;
            result.Unmatched = unmatched.Select(l => new ReceiptScanItemDto { ReceiptText = l }).ToList();
            return result;
        }

        private static decimal Score(string line, Product product)
        {
            var normalizedLine = Normalize(line);
            var code = Normalize(product.ProductCode);
            var barcode = Normalize(product.Barcode);
            if (code.Length >= 3 && normalizedLine.Contains(code, StringComparison.Ordinal)) return 1m;
            if (barcode.Length >= 5 && normalizedLine.Contains(barcode, StringComparison.Ordinal)) return 1m;

            // Compared with abbreviations spelled out, so "Cetirizine HCl 10 mg tab" finds "Cetirizine Hydrochloride 10mg Tablet".
            var name = ReceiptWording.Normalize(product.Name);
            if (name.Length >= 4 && (" " + ReceiptWording.Normalize(line) + " ").Contains(" " + name + " ", StringComparison.Ordinal)) return 0.98m;

            var nameTokens = ReceiptWording.Tokens(product.Name).Where(t => t.Length > 1).Distinct().ToArray();
            if (nameTokens.Length == 0) return 0m;
            var lineTokens = ReceiptWording.Tokens(line).ToHashSet(StringComparer.Ordinal);
            var covered = nameTokens.Count(lineTokens.Contains);
            return (decimal)covered / nameTokens.Length;
        }

        private static decimal? ExtractQuantity(string line, Product product)
        {
            // Do not mistake strengths such as "500 mg" or "10 ml" in the product name for a count.
            var doseNumbers = DoseRegex.Matches(product.Name ?? string.Empty)
                .Select(m => NormalizeNumber(m.Groups[1].Value)).ToList();
            var numbers = QuantityRegex.Matches(line).Select(m => NormalizeNumber(m.Value)).ToList();
            foreach (var dose in doseNumbers)
            {
                var index = numbers.FindIndex(n => n == dose);
                if (index >= 0) numbers.RemoveAt(index);
            }

            if (numbers.Count == 0) return null;
            return decimal.TryParse(numbers[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
                && quantity >= 0m && quantity <= 1_000_000m
                ? quantity
                : null;
        }

        private static string Normalize(string? value) =>
            string.Concat((value ?? string.Empty).Where(char.IsLetterOrDigit)).ToLowerInvariant();

        private static string NormalizeNumber(string value) => value.Replace(',', '.');

        private static bool IsSummaryLine(string line)
        {
            var normalized = Normalize(line);
            return normalized.StartsWith("subtotal") || normalized.StartsWith("grandtotal")
                || normalized.StartsWith("total") || normalized.StartsWith("vat")
                || normalized.StartsWith("tax") || normalized.StartsWith("discount")
                || normalized.StartsWith("change") || normalized.StartsWith("cash")
                || normalized.StartsWith("balance") || normalized.StartsWith("invoice")
                || normalized.StartsWith("receipt") || normalized.StartsWith("date")
                || normalized.StartsWith("page");
        }

        private static string Shorten(string value) => value.Length <= 180 ? value : value[..180];
    }
}
