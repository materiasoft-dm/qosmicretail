using System;
using System.Collections.Generic;
using System.Linq;

namespace Mercurius.Shared.Products
{
    /// <summary>What every product search answers with, so one window can ask which of them a scanned code is for.</summary>
    public interface IProductChoice
    {
        int Id { get; }
        string Name { get; }
        string ProductCode { get; }
        /// <summary>Its generic name, when the item's own name doesn't say it (GenericNames.NotInName): that may be what somebody searched for.</summary>
        string? GenericNotInName { get; }
    }

    /// <summary>
    /// Which item a scanned code means: the one with that barcode, else the one with that SKU. Always the whole code, never a part
    /// of one, so a scan can't end up on an item that merely looks like it. The server's searches (ProductCodeSearch), the till's
    /// copy on the device and the pages all go by this.
    /// </summary>
    public static class ScannedCode
    {
        /// <summary>The room for a barcode on an item.</summary>
        public const int MaxLength = 64;

        /// <summary>
        /// Every way the same barcode is written, in lower case. A 12-digit code (American products) is the 13-digit one without
        /// its leading 0, and scanners differ in which one they send, so leading zeros don't count in codes of 12 to 14 digits.
        /// </summary>
        public static List<string> Forms(string code)
        {
            code = code.Trim().ToLowerInvariant();
            if (code.Length is < 12 or > 14 || !code.All(char.IsAsciiDigit)) return new() { code };
            var digits = code.TrimStart('0');
            return new[] { 12, 13, 14 }.Where(length => length >= digits.Length).Select(length => digits.PadLeft(length, '0')).ToList();
        }

        public static bool SameBarcode(string? saved, string code) =>
            !string.IsNullOrWhiteSpace(saved) && Forms(code).Contains(saved.Trim().ToLowerInvariant());

        /// <summary>Digits only, and as many as the shortest barcode printed on products has: nobody types this as a quantity.</summary>
        public static bool LooksLikeBarcode(string? text) => text?.Trim() is { Length: >= 8 } code && code.All(char.IsAsciiDigit);

        public static List<T> Find<T>(IEnumerable<T> items, string code, Func<T, string?> barcode, Func<T, string?> sku)
        {
            var all = items as ICollection<T> ?? items.ToList();
            var forms = Forms(code);
            var found = all.Where(i => barcode(i) is { } saved && forms.Contains(saved.Trim().ToLowerInvariant())).ToList();
            return found.Count > 0 ? found : all.Where(i => string.Equals(sku(i)?.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    /// <summary>PUT api/products/{id}/barcode: a scanned barcode no item had yet, for the item someone picked.</summary>
    public class SaveBarcodeRequest
    {
        public string Barcode { get; set; } = string.Empty;
        /// <summary>The barcode the item had when it was picked, to replace it. Null: it had none.</summary>
        public string? Replaces { get; set; }
        /// <summary>Names the item in the Outbox while this waits for a connection.</summary>
        public string ProductName { get; set; } = string.Empty;
    }
}
