using System;

namespace Mercurius.Shared.Products
{
    // The SKU given to an item added without one (e.g. something a customer asked for, to be ordered from a supplier).
    public static class TemporarySku
    {
        public const string Prefix = "TEMP-";

        public static string New() => Prefix + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        public static bool Is(string? sku) => sku != null && sku.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    }

    // POST api/purchase-orders/new-item
    public class NewItemRequest
    {
        public string Name { get; set; } = string.Empty;
    }

    // What creating a product answers; ProductCode is the temporary SKU when none was typed.
    public class CreatedProductDto
    {
        public int Id { get; set; }
        public string ProductCode { get; set; } = string.Empty;
    }
}
