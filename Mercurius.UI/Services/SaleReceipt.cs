using Mercurius.Shared.Account;
using Mercurius.Shared.GCash;
using Mercurius.Shared.Invoices;
using Mercurius.Shared.Reports;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// The customer's printed receipt, for a 58 or 80 mm thermal printer (mercuriusPrint.printReceipt). Built
    /// on the device, from the ticket just charged or an invoice, so the till can print while offline.
    /// </summary>
    public sealed class SaleReceipt
    {
        public sealed record Line(string Name, decimal Quantity, decimal UnitPrice, decimal Total, string? DiscountName, bool IsMoney = false)
        {
            public decimal ListTotal => UnitPrice * Quantity;
            public decimal Discount => ListTotal - Total;
        }

        public string? Business { get; init; }
        public string? Branch { get; init; }
        public string? Address { get; init; }
        public string? Phone { get; init; }
        // Null for a sale still waiting to be sent: the server gives the number.
        public string? Number { get; init; }
        public DateTime Date { get; init; }
        public string? Cashier { get; init; }
        public string? Customer { get; init; }
        public List<Line> Lines { get; init; } = new();
        public string? PaymentMethod { get; init; }
        public decimal Paid { get; init; }
        public decimal Refunded { get; init; }
        // The part of Refunded that was GCash cash-in or cash-out money, which carries no VAT.
        public decimal RefundedMoney { get; init; }
        // 0: the business doesn't show VAT (Settings → Tax).
        public decimal VatRate { get; init; }

        public decimal Total => Lines.Sum(l => l.Total);

        public static SaleReceipt FromInvoice(InvoiceDetailDto invoice, CurrentUserDto user) => new()
        {
            Business = user.TenantName,
            Branch = invoice.LocationName,
            Address = invoice.LocationAddress,
            Phone = invoice.LocationPhone,
            Number = invoice.InvoiceNumber,
            Date = LocalTime.FromUtc(invoice.InvoiceDate),
            Cashier = invoice.CashierName,
            Customer = invoice.CustomerName,
            Lines = invoice.Items.Select(i => new Line(i.ProductName, i.QuantitySold,
                // Charged more than the list price (it happens on imported sales): show what was charged.
                i.QuantitySold != 0 && i.LineTotal > i.SalePrice * i.QuantitySold ? i.LineTotal / i.QuantitySold : i.SalePrice,
                i.LineTotal, i.DiscountName, GCashItems.IsMoney(i.GCashKind))).ToList(),
            PaymentMethod = invoice.PaymentMethod,
            Paid = invoice.PaidAmount ?? 0,
            Refunded = invoice.RefundedAmount,
            RefundedMoney = invoice.Items.Where(i => GCashItems.IsMoney(i.GCashKind)).Sum(i => i.UnitPrice * i.QuantityRefunded),
            VatRate = user.VatRate
        };

        /// <summary>False when the browser blocked the print window.</summary>
        public ValueTask<bool> PrintAsync(IJSRuntime js) =>
            js.InvokeAsync<bool>("mercuriusPrint.printReceipt", new { title = $"Receipt {Number}".Trim(), rows = Rows() });

        public sealed record Row(string? Left, string? Right, string Style);

        public List<Row> Rows()
        {
            var rows = new List<Row>();
            void Center(string? text, string style = "center") { if (!string.IsNullOrWhiteSpace(text)) rows.Add(new Row(text.Trim(), null, style)); }
            void Pair(string left, string right, string style = "") => rows.Add(new Row(left, right, style));
            void Rule() => rows.Add(new Row(null, null, "rule"));

            Center(Business, "center big");
            if (!string.Equals(Branch?.Trim(), Business?.Trim(), StringComparison.OrdinalIgnoreCase)) Center(Branch);
            Center(Address);
            Center(Phone);
            Rule();
            Pair("Date", Date.ToString("MMM d, yyyy h:mm tt"));
            Pair("No.", Number ?? "Given once online");
            if (!string.IsNullOrWhiteSpace(Cashier)) Pair("Cashier", Cashier);
            if (!string.IsNullOrWhiteSpace(Customer)) Pair("Customer", Customer);
            Rule();
            foreach (var l in Lines)
            {
                rows.Add(new Row(l.Name, null, "item"));
                Pair($"{l.Quantity:0.##} x {Money.Format(l.UnitPrice)}", Money.Format(l.ListTotal), "indent");
                if (l.Discount > 0) Pair(l.DiscountName ?? "Discount", "-" + Money.Format(l.Discount), "indent");
            }
            Rule();
            var discount = Lines.Sum(l => l.Discount);
            if (discount > 0)
            {
                Pair("Subtotal", Money.Format(Total + discount));
                Pair("Discount", "-" + Money.Format(discount));
            }
            Pair("TOTAL", Money.Format(Total), "total");
            Pair(string.IsNullOrWhiteSpace(PaymentMethod) ? "Paid" : PaymentMethod, Money.Format(Paid));
            if (Paid > Total) Pair("Change", Money.Format(Paid - Total));
            if (Paid < Total) Pair("Balance due", Money.Format(Total - Paid));
            if (Refunded > 0)
            {
                Pair("Refunded", "-" + Money.Format(Refunded));
                Pair("Net", Money.Format(Total - Refunded));
            }
            // VAT is on what was sold, not on money passed on in a GCash cash-in or cash-out.
            var net = Total - Refunded - Lines.Where(l => l.IsMoney).Sum(l => l.Total) + RefundedMoney;
            if (VatRate > 0 && net > 0)
            {
                var vat = Vat.Included(net, VatRate);
                Rule();
                Pair("Sales without VAT", Money.Format(net - vat));
                Pair(Vat.Label(VatRate) + " included", Money.Format(vat));
            }
            Rule();
            Center("Thank you!");
            Center("This is not a BIR invoice.", "center small");
            return rows;
        }
    }
}
