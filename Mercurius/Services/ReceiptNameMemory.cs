using System.Text;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Shipments;

namespace Mercurius.Services
{
    /// <summary>
    /// What the receipt reader has learned about how each supplier names our products (<see cref="ReceiptName"/>).
    /// Saving a received shipment whose lines came from a receipt photo records each line's wording against the
    /// product staff kept (or picked) for it, per supplier. On the next photo from that supplier the saved
    /// wordings are matched first (after <see cref="ReceiptWording.Normalize"/>), overriding the AI's guess, and
    /// the AI is shown the supplier's saved examples so similar wording matches too.
    /// </summary>
    public sealed class ReceiptNameMemory
    {
        /// <summary>How many of a supplier's wordings go to the AI with the photo (most recently confirmed first).</summary>
        public const int MaxExamples = 300;
        private const int MaxLoaded = 5000;

        private readonly IUnitOfWork _unitOfWork;

        public ReceiptNameMemory(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public sealed record Known(string ReceiptText, string Normalized, int ProductId, int? SupplierId, DateTime LastConfirmedUtc);

        /// <summary>
        /// The saved wordings that apply to a receipt from <paramref name="supplierId"/>: that supplier's and the ones
        /// saved with no supplier. With no supplier chosen, every supplier's (only used when they agree).
        /// </summary>
        public List<Known> Load(int? supplierId)
        {
            var query = _unitOfWork.Query<ReceiptName>().Where(r => r.IsActive && r.Product.IsActive);
            if (supplierId is > 0) query = query.Where(r => r.SupplierId == supplierId || r.SupplierId == null);
            return query.OrderByDescending(r => r.LastConfirmedUtc).Take(MaxLoaded)
                .Select(r => new Known(r.ReceiptText, r.NormalizedText, r.ProductId, r.SupplierId, r.LastConfirmedUtc))
                .ToList();
        }

        /// <summary>Normalized wording → product id. The supplier's own wording wins over one saved without a supplier.</summary>
        public static Dictionary<string, int> Lookup(IEnumerable<Known> names, int? supplierId)
        {
            var lookup = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var group in names.GroupBy(n => n.Normalized))
            {
                if (group.Key.Length == 0) continue;
                if (supplierId is > 0)
                {
                    var best = group.Where(n => n.SupplierId == supplierId).OrderByDescending(n => n.LastConfirmedUtc).FirstOrDefault()
                               ?? group.Where(n => n.SupplierId == null).OrderByDescending(n => n.LastConfirmedUtc).FirstOrDefault();
                    if (best != null) lookup[group.Key] = best.ProductId;
                }
                else if (group.Select(n => n.ProductId).Distinct().Count() == 1)
                {
                    // No supplier chosen: only a wording every supplier uses for the same product.
                    lookup[group.Key] = group.First().ProductId;
                }
            }
            return lookup;
        }

        /// <summary>The examples sent to the AI with the photo, or null when nothing is saved yet.</summary>
        public static string? ExamplesText(IEnumerable<Known> names, IReadOnlyDictionary<int, Product> products, bool forSupplier)
        {
            var examples = names
                .Where(n => products.ContainsKey(n.ProductId))
                .GroupBy(n => n.Normalized).Select(g => g.First())
                .Take(MaxExamples).ToList();
            if (examples.Count == 0) return null;

            var sb = new StringBuilder(forSupplier
                ? "Earlier receipts from this supplier named our products like this (receipt wording => product id | our name). Use the same product for the same wording, and use these to recognise similar wording:\n"
                : "Earlier receipts named our products like this (receipt wording => product id | our name). Use them to recognise the same or similar wording:\n");
            foreach (var n in examples)
                sb.Append('"').Append(n.ReceiptText.Replace('"', '\'')).Append("\" => ").Append(n.ProductId).Append(" | ").Append(products[n.ProductId].Name).Append('\n');
            return sb.ToString();
        }

        /// <summary>
        /// Applies saved wordings to a reader's answer: a suggestion whose wording is saved for another product is
        /// moved to that product, and an unmatched line whose wording is saved becomes a suggestion. Both are marked
        /// <see cref="ReceiptScanItemDto.FromSavedName"/>.
        /// </summary>
        public static void Apply(ReceiptScanResponseDto result, IReadOnlyDictionary<string, int> lookup, IReadOnlyDictionary<int, Product> products)
        {
            if (lookup.Count == 0) return;

            foreach (var suggestion in result.Suggestions)
            {
                if (!lookup.TryGetValue(ReceiptWording.Normalize(suggestion.ReceiptText), out var productId)
                    || !products.TryGetValue(productId, out var product)) continue;
                if (suggestion.ProductId != productId)
                {
                    suggestion.ProductId = product.Id;
                    suggestion.ProductName = product.Name ?? "";
                    suggestion.ProductCode = product.ProductCode ?? "";
                    suggestion.UnitSalePrice = product.CurrentSalePrice ?? 0m;
                }
                suggestion.FromSavedName = true;
                suggestion.MatchConfidence = 1m;
            }

            var stillUnmatched = new List<ReceiptScanItemDto>();
            foreach (var line in result.Unmatched)
            {
                if (line.Quantity is decimal quantity && quantity > 0
                    && lookup.TryGetValue(ReceiptWording.Normalize(line.ReceiptText), out var productId)
                    && products.TryGetValue(productId, out var product))
                {
                    line.ProductId = product.Id;
                    line.ProductName = product.Name ?? "";
                    line.ProductCode = product.ProductCode ?? "";
                    if (line.UnitCost <= 0) line.UnitCost = product.CurrentCostPrice ?? 0m;
                    line.UnitSalePrice = product.CurrentSalePrice ?? 0m;
                    line.FromSavedName = true;
                    line.MatchConfidence = 1m;
                    result.Suggestions.Add(line);
                }
                else stillUnmatched.Add(line);
            }
            result.Unmatched = stillUnmatched;
            result.UnmatchedLines = stillUnmatched.Select(l => l.ReceiptText).ToList();
        }

        /// <summary>
        /// Records what staff confirmed on a saved shipment: each receipt wording → the product its line was saved
        /// as, for this supplier. A wording saved for another product is moved (staff corrected it). The caller saves.
        /// </summary>
        public async Task LearnAsync(int? supplierId, IEnumerable<ReceiptMatchRequest> matches, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var wanted = matches
                .Select(m => (Text: ReceiptWording.Clean(m.ReceiptText), m.ProductId))
                .Select(m => (m.Text, Normalized: Shorten(ReceiptWording.Normalize(m.Text)), m.ProductId))
                .Where(m => m.Text.Length > 0 && m.Normalized.Length > 0 && m.ProductId > 0)
                .GroupBy(m => m.Normalized).Select(g => g.Last())
                .Take(200).ToList();
            if (wanted.Count == 0) return;

            var supplier = supplierId is > 0 ? supplierId : null;
            var productIds = wanted.Select(w => w.ProductId).Distinct().ToList();
            var known = _unitOfWork.Query<Product>().Where(p => productIds.Contains(p.Id)).Select(p => p.Id).ToHashSet();
            var keys = wanted.Select(w => w.Normalized).ToList();
            var existing = _unitOfWork.Query<ReceiptName>()
                .Where(r => r.SupplierId == supplier && keys.Contains(r.NormalizedText))
                .ToList();

            foreach (var (text, normalized, productId) in wanted)
            {
                if (!known.Contains(productId)) continue;
                var row = existing.Where(r => r.NormalizedText == normalized)
                    .OrderByDescending(r => r.IsActive).ThenByDescending(r => r.LastConfirmedUtc).FirstOrDefault();
                if (row == null)
                {
                    await _unitOfWork.Repository<ReceiptName>().AddAsync(new ReceiptName
                    {
                        SupplierId = supplier,
                        ReceiptText = text,
                        NormalizedText = normalized,
                        ProductId = productId,
                        TimesConfirmed = 1,
                        CreatedUtc = now,
                        LastConfirmedUtc = now,
                        IsActive = true,
                    }, ct);
                    continue;
                }

                row.TimesConfirmed = row.ProductId == productId && row.IsActive ? row.TimesConfirmed + 1 : 1;
                row.ProductId = productId;
                row.ReceiptText = text;
                row.LastConfirmedUtc = now;
                row.IsActive = true;
                await _unitOfWork.Repository<ReceiptName>().UpdateAsync(row, ct);
            }
        }

        public static string Shorten(string normalized) => normalized.Length <= 250 ? normalized : normalized[..250];
    }
}
