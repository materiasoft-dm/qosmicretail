using System.Text.RegularExpressions;

namespace Mercurius.Shared.GCash
{
    /// <summary>
    /// What a product means for the GCash wallet (Product.GCashKind). Cash-in and cash-out only move money
    /// between the cash drawer and the wallet, so they are left out of sales and profit; the fee is an
    /// ordinary sale. All three take their price from the ticket (the amount is typed) and have no stock.
    /// </summary>
    public static class GCashItems
    {
        public const int None = 0;
        /// <summary>The customer hands over cash and gets GCash: drawer up, wallet down.</summary>
        public const int CashIn = 1;
        /// <summary>The customer sends GCash and gets cash: wallet up, drawer down.</summary>
        public const int CashOut = 2;
        public const int Fee = 3;

        public static bool IsMoney(int? kind) => kind is CashIn or CashOut;
        public static bool IsGCash(int? kind) => kind is CashIn or CashOut or Fee;

        public static string Label(int? kind) => kind switch
        {
            CashIn => "Cash-in",
            CashOut => "Cash-out",
            Fee => "Fee",
            _ => "Not a GCash item"
        };

        /// <summary>
        /// The kind an item's name says it is ("GCash Cash-in", "Cash out - GCASH", "GCash Fee 501-1000"), or null.
        /// Used by the Loyverse sync for items nobody has set by hand.
        /// </summary>
        public static int? FromName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || !Regex.IsMatch(name, @"g[\s\-]?cash", RegexOptions.IgnoreCase)) return null;
            // Without "gcash" itself, so its "cash" can't pair up with a later "in" or "out".
            var rest = Regex.Replace(name, @"g[\s\-]?cash", " ", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(rest, @"\b(fees?|charges?)\b", RegexOptions.IgnoreCase)) return Fee;
            if (Regex.IsMatch(rest, @"\bcash[\s\-]*in\b", RegexOptions.IgnoreCase)) return CashIn;
            if (Regex.IsMatch(rest, @"\bcash[\s\-]*out\b", RegexOptions.IgnoreCase)) return CashOut;
            return null;
        }

        /// <summary>The fee for an amount: the first bracket that covers it, or null when none does.</summary>
        public static decimal? FeeFor(decimal amount, IEnumerable<GCashFeeBracketDto> brackets) =>
            brackets.OrderBy(b => b.UpTo).FirstOrDefault(b => amount <= b.UpTo)?.Fee;
    }

    /// <summary>Where the money is. Stored in GCashEntry.Account.</summary>
    public static class GCashAccounts
    {
        public const string Wallet = "GCash";
        public const string Drawer = "Drawer";
    }

    /// <summary>What an entry typed on the Cash & GCash page is. Stored in GCashEntry.Kind.</summary>
    public static class GCashEntryKinds
    {
        /// <summary>Money the owner put in, their own or moved from the other account (FromOther). The opposite of a withdrawal.</summary>
        public const string TopUp = "TopUp";
        /// <summary>Money an owner took for themselves.</summary>
        public const string Withdrawal = "Withdrawal";
        /// <summary>Money moved to the bank.</summary>
        public const string BankDeposit = "BankDeposit";
        /// <summary>Any other money out, outside the till (a bill paid).</summary>
        public const string TakenOut = "TakenOut";
        /// <summary>What was really there: the balance the GCash app showed, or the cash counted. Tracking starts or
        /// carries on from it, so it needs the GCASH_SET_BALANCE permission.</summary>
        public const string Check = "Check";
        /// <summary>The same reading by someone without that permission: the difference is kept, the tracked balance doesn't change.</summary>
        public const string Count = "Count";

        public static readonly string[] All = { TopUp, Withdrawal, BankDeposit, TakenOut, Check, Count };

        public static bool IsReading(string kind) => kind is Check or Count;

        public static bool IsOut(string kind) => kind is Withdrawal or BankDeposit or TakenOut;
    }
}
