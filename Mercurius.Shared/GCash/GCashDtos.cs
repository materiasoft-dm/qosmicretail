using Mercurius.Common;

namespace Mercurius.Shared.GCash
{
    public class GCashFeeBracketDto
    {
        // Amounts up to and including this; the previous bracket's UpTo is where it starts.
        public decimal UpTo { get; set; }
        public decimal Fee { get; set; }
    }

    // What the till needs: the fee product to add next to a cash-in or cash-out, and the fee table.
    public class GCashTillDto
    {
        public int? FeeProductId { get; set; }
        public string? FeeProductName { get; set; }
        public List<GCashFeeBracketDto> Brackets { get; set; } = new();
    }

    public class GCashItemDto
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Kind { get; set; }
    }

    // One line on the GCash page. Amounts are signed: + money came in, - money went out.
    public class GCashMovementDto
    {
        public DateTime AtUtc { get; set; }
        // Sale | CashIn | CashOut | Refund | TopUp | Withdrawal | BankDeposit | TakenOut | Check | Count
        public string Type { get; set; } = string.Empty;
        public decimal Wallet { get; set; }
        public decimal Drawer { get; set; }
        public decimal? Fee { get; set; }
        // The fee table's answer, only when it differs from what was charged.
        public decimal? ExpectedFee { get; set; }
        public int? InvoiceId { get; set; }
        public string? InvoiceNumber { get; set; }
        public string? Note { get; set; }
        public string? By { get; set; }
        // For an entry: the wallet or the drawer (GCashAccounts). Null for receipts, which can move both.
        public string? Account { get; set; }
        // Entries typed on the Cash & GCash page (TopUp, Withdrawal, BankDeposit, TakenOut, Check, Count).
        public int? EntryId { get; set; }
        public bool CanRemove { get; set; }
        // Cancelled entries are still listed but count for nothing.
        public bool Cancelled { get; set; }
        public string? CancelledBy { get; set; }
        public DateTime? CancelledUtc { get; set; }
        // Check and Count rows: what was really there, and what was tracked up to then (null on the first one).
        public decimal? Actual { get; set; }
        public decimal? Tracked { get; set; }
        public decimal? Difference => Actual - Tracked;
    }

    public class GCashPageDto
    {
        public DateTime Date { get; set; }
        public bool IsToday { get; set; }
        // What the wallet should hold now (or held at the end of a past day). Null until a first balance is entered.
        public decimal? Balance { get; set; }
        public decimal? OpeningBalance { get; set; }
        public DateTime? LastCheckUtc { get; set; }

        // The day's totals.
        public decimal Sales { get; set; }
        public decimal CashIns { get; set; }
        public int CashInCount { get; set; }
        public decimal CashOuts { get; set; }
        public int CashOutCount { get; set; }
        public decimal Fees { get; set; }

        // The same for the cash drawer: it starts with the first count, which includes the change fund.
        public decimal? DrawerBalance { get; set; }
        public decimal? DrawerOpening { get; set; }
        public DateTime? DrawerLastCheckUtc { get; set; }
        // What the day's receipts brought to the drawer.
        public decimal DrawerSales { get; set; }
        public decimal DrawerCashIns { get; set; }
        public decimal DrawerCashOuts { get; set; }
        public decimal DrawerTotal => DrawerSales + DrawerCashIns - DrawerCashOuts;

        public List<GCashMovementDto> Movements { get; set; } = new();
        public List<GCashItemDto> Items { get; set; } = new();
        public List<GCashFeeBracketDto> Brackets { get; set; } = new();

        public bool LoyverseConnected { get; set; }
        public bool LoyverseSyncing { get; set; }
        public DateTime? LoyverseSyncedUtc { get; set; }
        // Which of the page's permissions the viewer has.
        public List<string> Permissions { get; set; } = new();
        public bool CanManage => Permissions.Contains(ModuleRegistry.Pages.GCASH_MANAGE);
        public bool CanSetBalance => Permissions.Contains(ModuleRegistry.Pages.GCASH_SET_BALANCE);
        public bool MayRecord(string account, string kind) => GCashRules.MayRecord(account, kind, Permissions.Contains);
    }

    public class SaveGCashEntryRequest
    {
        // Picked when the form opens, so a double click or a resend is one entry.
        public Guid SyncId { get; set; }
        public string Account { get; set; } = GCashAccounts.Wallet;
        public string Kind { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        // A top-up paid for with the other account's money (GCash loaded with cash from the drawer): that one goes down.
        public bool FromOther { get; set; }
        // When it happened on the device (an entry saved offline is sent later). Never in the future.
        public DateTime? AtUtc { get; set; }
        public string? Note { get; set; }
    }

    public class SaveGCashFeesRequest
    {
        public List<GCashFeeBracketDto> Brackets { get; set; } = new();
    }

    public class StartGCashSyncRequest
    {
        public int? UtcOffsetMinutes { get; set; }
    }

    public static class GCashRules
    {
        public const decimal MaxAmount = 10_000_000m;
        public const int MaxNoteLength = 200;

        /// <summary>The permissions behind the page's entries. A Count only needs the page itself.</summary>
        public static readonly string[] Permissions =
        {
            ModuleRegistry.Pages.GCASH_MANAGE, ModuleRegistry.Pages.GCASH_SET_BALANCE, ModuleRegistry.Pages.GCASH_OWNER_MONEY, ModuleRegistry.Pages.DRAWER_WITHDRAW
        };

        /// <summary>Who may record what: staff take cash from the drawer to the bank, the rest is for the owner.</summary>
        public static bool MayRecord(string account, string kind, Func<string, bool> can) => kind switch
        {
            GCashEntryKinds.Count => true,
            GCashEntryKinds.Check => can(ModuleRegistry.Pages.GCASH_SET_BALANCE),
            _ => can(ModuleRegistry.Pages.GCASH_OWNER_MONEY)
                 || (account == GCashAccounts.Drawer && GCashEntryKinds.IsOut(kind) && can(ModuleRegistry.Pages.DRAWER_WITHDRAW))
        };

        /// <summary>What the note has to say, or null when it can be left empty.</summary>
        public static string? CheckNote(string kind, string? note) => !string.IsNullOrWhiteSpace(note) ? null : kind switch
        {
            GCashEntryKinds.Withdrawal => "Say who took it.",
            GCashEntryKinds.TopUp => "Say who added it.",
            GCashEntryKinds.TakenOut => "Say what it was for.",
            _ => null
        };

        public static string? CheckEntry(string account, string kind, decimal? amount)
        {
            if (account is not (GCashAccounts.Wallet or GCashAccounts.Drawer)) return "Choose GCash or the cash drawer.";
            if (!GCashEntryKinds.All.Contains(kind)) return "Choose what to record.";
            if (amount is not decimal a) return "Enter an amount.";
            if (a < 0 || (a == 0 && !GCashEntryKinds.IsReading(kind))) return "Enter an amount above 0.";
            if (a > MaxAmount) return "That amount is too large.";
            if (Math.Round(a, 2) != a) return "Use at most 2 decimal places.";
            return null;
        }

        public static string? CheckBrackets(IReadOnlyCollection<GCashFeeBracketDto> brackets)
        {
            if (brackets.Any(b => b.UpTo <= 0 || b.UpTo > MaxAmount)) return "Every bracket needs an amount above 0.";
            if (brackets.Any(b => b.Fee < 0 || b.Fee > MaxAmount)) return "A fee can't be below 0.";
            if (brackets.Any(b => Math.Round(b.UpTo, 2) != b.UpTo || Math.Round(b.Fee, 2) != b.Fee)) return "Use at most 2 decimal places.";
            if (brackets.Select(b => b.UpTo).Distinct().Count() != brackets.Count) return "Two brackets end at the same amount.";
            return null;
        }
    }
}
