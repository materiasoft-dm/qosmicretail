using System.Text;
using System.Text.RegularExpressions;

namespace Mercurius.Services
{
    /// <summary>
    /// Puts receipt wording and product names in one comparable form: lower case, punctuation dropped, common
    /// pharmacy abbreviations spelled out (HCl → hydrochloride, tab → tablet, cap → capsule ...) and strengths
    /// written one way ("10 MG", "10mg." → "10mg"). Used to match saved receipt names and by
    /// <see cref="ReceiptLineMatcher"/>.
    /// </summary>
    public static partial class ReceiptWording
    {
        // One word each way, so "HCl", "HCL", "hci" (a common OCR misread) and "hydrochloride" compare equal.
        private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
        {
            ["hcl"] = "hydrochloride", ["hci"] = "hydrochloride", ["hydrochlor"] = "hydrochloride",
            ["hbr"] = "hydrobromide",
            ["na"] = "sodium", ["sod"] = "sodium",
            ["k"] = "potassium", ["pot"] = "potassium",
            ["ca"] = "calcium", ["calc"] = "calcium",
            ["tab"] = "tablet", ["tabs"] = "tablet", ["tablets"] = "tablet", ["tbl"] = "tablet", ["tabl"] = "tablet", ["tablt"] = "tablet",
            ["cap"] = "capsule", ["caps"] = "capsule", ["capsules"] = "capsule", ["cps"] = "capsule", ["capsul"] = "capsule",
            ["susp"] = "suspension", ["sus"] = "suspension",
            ["syr"] = "syrup", ["syrp"] = "syrup",
            ["inj"] = "injection", ["injectable"] = "injection",
            ["amp"] = "ampule", ["amps"] = "ampule", ["ampul"] = "ampule", ["ampoule"] = "ampule", ["ampules"] = "ampule",
            ["sol"] = "solution", ["soln"] = "solution",
            ["oint"] = "ointment", ["ung"] = "ointment",
            ["crm"] = "cream",
            ["drp"] = "drops", ["drop"] = "drops", ["gtts"] = "drops",
            ["sach"] = "sachet", ["sachets"] = "sachet",
            ["btl"] = "bottle", ["bot"] = "bottle", ["bottles"] = "bottle",
            ["pc"] = "piece", ["pcs"] = "piece", ["pieces"] = "piece",
            ["bx"] = "box", ["boxes"] = "box",
            ["supp"] = "suppository",
            ["neb"] = "nebule", ["nebs"] = "nebule", ["nebules"] = "nebule",
            ["susten"] = "sustained", ["sr"] = "sustained", ["er"] = "extended", ["xr"] = "extended",
            // Units, so "10 mgs" and "10 MG" both become "10mg".
            ["mgs"] = "mg", ["mcgs"] = "mcg", ["µg"] = "mcg", ["ug"] = "mcg",
            ["gm"] = "g", ["gms"] = "g", ["grams"] = "g", ["gram"] = "g",
            ["mls"] = "ml", ["cc"] = "ml",
            ["ltr"] = "l", ["liter"] = "l", ["litre"] = "l",
            ["iu"] = "iu", ["units"] = "iu",
        };

        private static readonly HashSet<string> Units = new(StringComparer.Ordinal) { "mg", "mcg", "g", "ml", "l", "iu", "%", "kg" };

        [GeneratedRegex(@"\d+(?:[.,]\d+)?|[\p{L}µ]+|%")]
        private static partial Regex TokenRegex();

        /// <summary>The comparable form of <paramref name="text"/>, e.g. "Cetirizine HCl 10 MG Tab" → "cetirizine hydrochloride 10mg tablet".</summary>
        public static string Normalize(string? text) => string.Join(' ', Tokens(text));

        /// <summary>The words of <see cref="Normalize"/>, strengths joined to their number ("10mg").</summary>
        public static List<string> Tokens(string? text)
        {
            var raw = new List<string>();
            foreach (Match m in TokenRegex().Matches((text ?? "").ToLowerInvariant()))
            {
                var token = m.Value;
                if (char.IsDigit(token[0]))
                {
                    token = token.Replace(',', '.');
                    if (token.Contains('.')) token = token.TrimEnd('0').TrimEnd('.');
                }
                else if (Words.TryGetValue(token, out var word))
                {
                    token = word;
                }
                raw.Add(token);
            }

            // "10" "mg" → "10mg".
            var tokens = new List<string>(raw.Count);
            for (var i = 0; i < raw.Count; i++)
            {
                if (char.IsDigit(raw[i][0]) && i + 1 < raw.Count && Units.Contains(raw[i + 1]))
                {
                    tokens.Add(raw[i] + raw[i + 1]);
                    i++;
                }
                else tokens.Add(raw[i]);
            }
            return tokens;
        }

        /// <summary>The wording to keep: trimmed, spaces collapsed, at most 200 characters.</summary>
        public static string Clean(string? text)
        {
            var sb = new StringBuilder();
            foreach (var part in (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(part);
            }
            var cleaned = sb.ToString();
            return cleaned.Length <= 200 ? cleaned : cleaned[..200];
        }
    }
}
