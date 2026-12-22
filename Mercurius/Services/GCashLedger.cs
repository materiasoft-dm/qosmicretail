using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.GCash;

namespace Mercurius.Services
{
    /// <summary>
    /// What the branch's GCash wallet and cash drawer should hold, worked out from the receipts (rung up here
    /// or imported from Loyverse) and the entries typed on the GCash page. Nothing derived is stored, so a sale
    /// that arrives late (an offline till, a later sync) or a refund corrects past days by itself.
    ///
    /// For every receipt:
    ///   wallet = what was paid by GCash - its cash-in amounts (GCash sent to the customer)
    ///   drawer = what was paid in cash  - its cash-out amounts (cash handed to the customer)
    /// so a P1,000 cash-in with a P15 fee, paid in cash, is wallet -1,000 and drawer +1,015, and a cash-out
    /// paid by GCash is wallet +1,015 and drawer -1,000. A refund is the same with the signs turned, given back
    /// the way the sale was paid.
    ///
    /// Each balance starts from its own last Check (what the GCash app showed, or the cash counted) and adds what
    /// happened since.
    /// </summary>
    public class GCashLedger
    {
        private readonly IUnitOfWork _uow;

        public GCashLedger(IUnitOfWork uow) => _uow = uow;

        /// <summary>Invoice lines that count as sales: all but the money passed on in cash-ins and cash-outs.</summary>
        public static IQueryable<InvoiceItem> SaleLines(IUnitOfWork uow)
        {
            var money = uow.Query<Product>().Where(p => p.GCashKind == GCashItems.CashIn || p.GCashKind == GCashItems.CashOut)
                .Select(p => p.Id).ToList();
            var lines = uow.Query<InvoiceItem>();
            return money.Count == 0 ? lines : lines.Where(ii => !money.Contains(ii.ProductId));
        }

        public static List<GCashFeeBracketDto> Brackets(IUnitOfWork uow) =>
            uow.Query<GCashFeeBracket>().Select(b => new GCashFeeBracketDto { UpTo = b.UpTo, Fee = b.Fee }).ToList()
                .Select(b => new GCashFeeBracketDto { UpTo = Trim(b.UpTo), Fee = Trim(b.Fee) }).OrderBy(b => b.UpTo).ToList();

        // 15.0000 (the column's decimals) becomes 15, which is how the fee boxes should show it.
        private static decimal Trim(decimal value) => value / 1.0000000000000000000000000000m;

        // One receipt or refund. Amounts are negative on a refund.
        private sealed record Flow(DateTime At, Invoice Invoice, bool IsRefund, decimal GCash, decimal Cash, decimal CashIn, decimal CashOut,
            decimal Fee, decimal? ExpectedFee)
        {
            public decimal Wallet => GCash - CashIn;
            public decimal Drawer => Cash - CashOut;
            public bool TouchesGCash => GCash != 0 || CashIn != 0 || CashOut != 0;
        }

        private static decimal LineTotal(InvoiceItem ii) => ii.CustomTotalPrice ?? ii.SalePrice * ii.Quantity;

        // Every receipt and refund at the branch from fromUtc to before toUtc.
        private List<Flow> Flows(int locationId, DateTime fromUtc, DateTime toUtc, List<GCashFeeBracketDto> brackets)
        {
            var deleted = (int)StatusCollection.InvoiceStatus.Deleted;
            var kinds = _uow.Query<Product>().Where(p => p.GCashKind > 0).Select(p => new { p.Id, p.GCashKind }).ToList()
                .ToDictionary(p => p.Id, p => p.GCashKind!.Value);

            // Wholesale orders can be on credit, so what the drawer got for them isn't known: left out.
            var invoices = _uow.Query<Invoice>().Where(i => i.StatusId != deleted && i.LocationId == locationId
                && (i.SourceChannel == null || i.SourceChannel != "Wholesale"));
            var sold = invoices.Where(i => i.InvoiceDate < toUtc && i.InvoiceDate >= fromUtc);
            var refunds = (from r in _uow.Query<InvoiceItemRefund>()
                           join h in _uow.Query<InvoiceRefund>() on r.InvoiceRefundId equals h.Id
                           join i in invoices on r.InvoiceId equals i.Id
                           where h.IsActive && h.DateRefunded < toUtc && h.DateRefunded >= fromUtc
                           select new { HeaderId = h.Id, h.DateRefunded, r.InvoiceId, r.InvoiceItemId, r.Quantity }).ToList();

            var soldList = sold.ToList();
            var refundedIds = refunds.Select(r => r.InvoiceId).Distinct().ToList();
            var refundedList = refundedIds.Count == 0 ? new List<Invoice>() : invoices.Where(i => refundedIds.Contains(i.Id)).ToList();
            var byId = soldList.Concat(refundedList).DistinctBy(i => i.Id).ToDictionary(i => i.Id);

            var lines = sold.Join(_uow.Query<InvoiceItem>(), i => i.Id, ii => ii.InvoiceId, (i, ii) => ii).ToList();
            if (refundedIds.Count > 0) lines.AddRange(_uow.Query<InvoiceItem>().Where(ii => refundedIds.Contains(ii.InvoiceId)).ToList());
            var linesOf = lines.DistinctBy(l => l.Id).GroupBy(l => l.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());

            int KindOf(InvoiceItem line) => kinds.GetValueOrDefault(line.ProductId);

            (decimal Total, decimal GCash, bool Card) Paid(Invoice invoice)
            {
                var total = linesOf.GetValueOrDefault(invoice.Id)?.Sum(LineTotal) ?? 0;
                var method = PaymentMethods.Normalize(invoice.PaymentMethod, invoice.Notes);
                return (total, invoice.GCashAmount ?? (method == PaymentMethods.GCash ? total : 0), method == PaymentMethods.Card);
            }

            var flows = new List<Flow>();
            foreach (var invoice in soldList)
            {
                var own = linesOf.GetValueOrDefault(invoice.Id) ?? new();
                var (total, gcash, card) = Paid(invoice);
                var fee = own.Where(l => KindOf(l) == GCashItems.Fee).Sum(LineTotal);
                var money = own.Where(l => GCashItems.IsMoney(KindOf(l))).ToList();
                var due = money.Select(l => GCashItems.FeeFor(l.Quantity == 0 ? 0 : LineTotal(l) / l.Quantity, brackets) * l.Quantity).ToList();
                var expected = due.Count > 0 && due.All(d => d.HasValue) ? due.Sum() : null;
                flows.Add(new Flow(invoice.InvoiceDate, invoice, false, gcash, card ? 0 : total - gcash,
                    money.Where(l => KindOf(l) == GCashItems.CashIn).Sum(LineTotal), money.Where(l => KindOf(l) == GCashItems.CashOut).Sum(LineTotal),
                    fee, expected == fee ? null : expected));
            }
            foreach (var refund in refunds.GroupBy(r => r.HeaderId))
            {
                var invoice = byId[refund.First().InvoiceId];
                var own = (linesOf.GetValueOrDefault(invoice.Id) ?? new()).ToDictionary(l => l.Id);
                var back = refund.Where(r => own.ContainsKey(r.InvoiceItemId)).Select(r =>
                {
                    var line = own[r.InvoiceItemId];
                    return (Kind: KindOf(line), Amount: line.Quantity == 0 ? 0 : Math.Round(LineTotal(line) / line.Quantity * r.Quantity, 2));
                }).ToList();
                var (total, gcash, card) = Paid(invoice);
                var amount = back.Sum(b => b.Amount);
                var gcashBack = total == 0 ? 0 : Math.Round(amount * gcash / total, 2);
                flows.Add(new Flow(refund.First().DateRefunded, invoice, true, -gcashBack, card ? 0 : -(amount - gcashBack),
                    -back.Where(b => b.Kind == GCashItems.CashIn).Sum(b => b.Amount), -back.Where(b => b.Kind == GCashItems.CashOut).Sum(b => b.Amount),
                    -back.Where(b => b.Kind == GCashItems.Fee).Sum(b => b.Amount), null));
            }
            return flows;
        }

        public GCashPageDto Day(int locationId, DateTime localDate, TimeSpan offset, IReadOnlyCollection<string> permissions)
        {
            var dayStart = DateTime.SpecifyKind(localDate.Date - offset, DateTimeKind.Utc);
            var dayEnd = dayStart.AddDays(1);
            var brackets = Brackets(_uow);

            var all = _uow.Query<GCashEntry>().Where(e => e.LocationId == locationId && e.EntryDate < dayEnd);
            var entries = all.Where(e => e.IsActive);
            var cancelled = all.Where(e => !e.IsActive && e.EntryDate >= dayStart).ToList();
            var wallet = Start(GCashAccounts.Wallet);
            var drawer = Start(GCashAccounts.Drawer);
            var from = new[] { wallet.Since ?? dayStart, drawer.Since ?? dayStart }.Min();

            var flows = Flows(locationId, from, dayEnd, brackets);
            // Before the last check of its own account, an entry is already in that check.
            var own = entries.Where(e => e.EntryDate >= from).ToList()
                .Where(e => e.FromOther || (e.Account == GCashAccounts.Drawer ? drawer : wallet).IsAfter(e.EntryDate, e.Id)).ToList();
            var names = Names(People(own.Concat(cancelled))
                .Concat(flows.Where(f => f.TouchesGCash && f.Invoice.SourceChannel != "Loyverse").Select(f => f.Invoice.CreatedBy)));

            var page = new GCashPageDto
            {
                Date = localDate.Date,
                IsToday = localDate.Date == (DateTime.UtcNow + offset).Date,
                Brackets = brackets,
                Permissions = permissions.ToList(),
                Items = _uow.Query<Product>().Where(p => p.IsActive && p.GCashKind > 0).OrderBy(p => p.GCashKind).ThenBy(p => p.Name)
                    .Select(p => new GCashItemDto { ProductId = p.Id, Name = p.Name ?? "", Kind = p.GCashKind!.Value }).ToList()
            };

            // Everything in the order it happened; a balance check comes after what shares its moment.
            var events = flows.Select(f => (At: f.At, Order: 0, Id: f.Invoice.Id, Flow: (Flow?)f, Entry: (GCashEntry?)null))
                .Concat(own.Select(e => (At: e.EntryDate, Order: e.Kind == GCashEntryKinds.Check ? 2 : 1, Id: e.Id, Flow: (Flow?)null, Entry: (GCashEntry?)e)))
                .OrderBy(e => e.At).ThenBy(e => e.Order).ThenBy(e => e.Id);

            foreach (var (at, _, _, flow, entry) in events)
            {
                var inDay = at >= dayStart;
                if (inDay) { wallet.Open(); drawer.Open(); }
                if (flow != null)
                {
                    wallet.Move(at, flow.Wallet);
                    drawer.Move(at, flow.Drawer);
                    if (!inDay) continue;
                    page.Sales += flow.GCash - flow.CashOut;
                    page.CashIns += flow.CashIn;
                    page.CashOuts += flow.CashOut;
                    page.Fees += flow.Fee;
                    if (!flow.IsRefund && flow.CashIn > 0) page.CashInCount++;
                    if (!flow.IsRefund && flow.CashOut > 0) page.CashOutCount++;
                    page.DrawerSales += flow.Cash - flow.CashIn;
                    page.DrawerCashIns += flow.CashIn;
                    page.DrawerCashOuts += flow.CashOut;
                    if (!flow.TouchesGCash) continue;
                    page.Movements.Add(new GCashMovementDto
                    {
                        AtUtc = at,
                        Type = flow.IsRefund ? "Refund" : flow.CashIn > 0 ? "CashIn" : flow.CashOut > 0 ? "CashOut" : "Sale",
                        Wallet = flow.Wallet,
                        Drawer = flow.Drawer,
                        Fee = flow.Fee != 0 ? flow.Fee : null,
                        ExpectedFee = flow.ExpectedFee,
                        InvoiceId = flow.Invoice.Id,
                        InvoiceNumber = flow.Invoice.InvoiceNumber,
                        By = flow.Invoice.SourceChannel == "Loyverse" ? "Loyverse" : names.GetValueOrDefault(flow.Invoice.CreatedBy.ToString())
                    });
                    continue;
                }

                var isDrawer = entry!.Account == GCashAccounts.Drawer;
                var account = isDrawer ? drawer : wallet;
                var isCheck = entry.Kind == GCashEntryKinds.Check;
                var tracked = account.Balance;
                var (change, otherChange) = Changes(entry);
                if (isCheck) account.Check(at, entry.Amount); else account.Move(at, change);
                (isDrawer ? wallet : drawer).Move(at, otherChange);
                if (!inDay) continue;
                var movement = Movement(entry, names);
                movement.CanRemove = page.CanManage && page.MayRecord(entry.Account, entry.Kind);
                movement.Tracked = GCashEntryKinds.IsReading(entry.Kind) ? tracked : null;
                page.Movements.Add(movement);
            }
            wallet.Open();
            drawer.Open();
            (page.Balance, page.OpeningBalance, page.LastCheckUtc) = (wallet.Balance, wallet.Opening, wallet.Since);
            (page.DrawerBalance, page.DrawerOpening, page.DrawerLastCheckUtc) = (drawer.Balance, drawer.Opening, drawer.Since);
            page.Movements.Reverse();
            page.Movements = page.Movements.Concat(cancelled.Select(e => Movement(e, names))).OrderByDescending(m => m.AtUtc).ToList(); // newest first
            return page;

            // The account as it was at its last check before the day.
            Account Start(string name)
            {
                var check = entries.Where(e => e.Account == name && e.Kind == GCashEntryKinds.Check && e.EntryDate < dayStart)
                    .OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.Id).FirstOrDefault();
                return new Account(check);
            }
        }

        // Money moved to the bank at the branch in a month, newest first, to compare with the bank account.
        public List<GCashMovementDto> Deposits(int locationId, DateTime localMonth, TimeSpan offset)
        {
            var first = new DateTime(localMonth.Year, localMonth.Month, 1);
            var from = DateTime.SpecifyKind(first - offset, DateTimeKind.Utc);
            var to = DateTime.SpecifyKind(first.AddMonths(1) - offset, DateTimeKind.Utc);
            var deposits = _uow.Query<GCashEntry>()
                .Where(e => e.LocationId == locationId && e.Kind == GCashEntryKinds.BankDeposit && e.EntryDate >= from && e.EntryDate < to)
                .OrderByDescending(e => e.EntryDate).ThenByDescending(e => e.Id).ToList();
            var names = Names(People(deposits));
            return deposits.Select(e => Movement(e, names)).ToList();
        }

        private static IEnumerable<Guid> People(IEnumerable<GCashEntry> entries) =>
            entries.SelectMany(e => new[] { e.CreatedBy, e.CancelledBy ?? Guid.Empty });

        // What an entry does to its own account and to the other one. A Check sets the balance instead; a Count is only shown.
        private static (decimal Own, decimal Other) Changes(GCashEntry entry)
        {
            var change = entry.Kind == GCashEntryKinds.TopUp ? entry.Amount : GCashEntryKinds.IsOut(entry.Kind) ? -entry.Amount : 0;
            return (change, entry.FromOther ? -change : 0);
        }

        private static GCashMovementDto Movement(GCashEntry entry, Dictionary<string, string> names)
        {
            var (own, other) = Changes(entry);
            var isDrawer = entry.Account == GCashAccounts.Drawer;
            return new GCashMovementDto
            {
                AtUtc = entry.EntryDate,
                Type = entry.Kind,
                Account = entry.Account,
                Wallet = isDrawer ? other : own,
                Drawer = isDrawer ? own : other,
                Note = entry.Note,
                By = names.GetValueOrDefault(entry.CreatedBy.ToString()),
                EntryId = entry.Id,
                Actual = GCashEntryKinds.IsReading(entry.Kind) ? entry.Amount : null,
                Cancelled = !entry.IsActive,
                CancelledBy = entry.CancelledBy is Guid by ? names.GetValueOrDefault(by.ToString()) : null,
                CancelledUtc = entry.CancelledDate
            };
        }

        // A running balance. It is unknown (null) until the first check, and nothing before a check counts after it.
        private sealed class Account
        {
            private readonly int _startId;
            private bool _opened;

            public Account(GCashEntry? start)
            {
                _startId = start?.Id ?? 0;
                Balance = start?.Amount;
                Since = start?.EntryDate;
            }

            public decimal? Balance { get; private set; }
            public decimal? Opening { get; private set; }
            public DateTime? Since { get; private set; }

            public bool IsAfter(DateTime at, int entryId) => Since == null || at > Since || (at == Since && entryId > _startId);

            // The first thing of the day is about to be counted (or nothing was).
            public void Open()
            {
                if (_opened) return;
                _opened = true;
                Opening = Balance;
            }

            public void Move(DateTime at, decimal change)
            {
                if (Since == null || at > Since) Balance += change;
            }

            public void Check(DateTime at, decimal amount)
            {
                Balance = amount;
                Since = at;
            }
        }

        private Dictionary<string, string> Names(IEnumerable<Guid> users)
        {
            var ids = users.Where(u => u != Guid.Empty).Select(u => u.ToString()).Distinct().ToList();
            if (ids.Count == 0) return new();
            // Users aren't tenant-filtered, but these ids come from this tenant's own rows.
            return _uow.Query<MercuriusUser>().Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.UserName }).ToList()
                .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } name ? name : u.Email ?? u.UserName ?? "",
                    StringComparer.OrdinalIgnoreCase);
        }
    }
}
