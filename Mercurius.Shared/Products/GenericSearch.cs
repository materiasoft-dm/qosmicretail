using System.Text.RegularExpressions;

namespace Mercurius.Shared.Products
{
    /// <summary>
    /// What somebody typed in a search box, to find items by their generic name and brand as well: "febuxostat 40" finds "Atenurix 40mg",
    /// "co-amoxiclav" finds "Co-Amox 457mg/5ml (Clavoxel)" and "vitamin c" finds "Ceelin 120ml". Every typed word has to begin a word of the item,
    /// in any order. The server (ProductTextSearch) and the device's own copy of the catalog (DeviceCatalog) both go by this.
    /// </summary>
    public sealed partial class GenericSearch
    {
        private readonly List<string> _typed;
        private readonly string[] _needles = Array.Empty<string>();

        public GenericSearch(string? typed)
        {
            _typed = Split(typed);
            if (_typed.Where(w => w.Length > 2 && char.IsLetter(w[0])).MaxBy(w => w.Length) is not { } word) return;
            SaysEnough = true;
            _needles = Needles(word).Distinct().ToArray();
        }

        /// <summary>A number, or the first letter or two, begins a word of far too many items: nothing is found by those alone.</summary>
        public bool SaysEnough { get; }

        public bool Finds(string? name, string? genericName, string? brandName)
        {
            if (!SaysEnough || (string.IsNullOrEmpty(genericName) && string.IsNullOrEmpty(brandName))) return false;
            var text = $"{name} {genericName} {brandName}";
            // A catalog has thousands of items and a phone is slow: only those that can be found are taken apart.
            var joined = text.Replace("-", "");
            if (!_needles.Any(n => joined.Contains(n, StringComparison.OrdinalIgnoreCase))) return false;
            var words = Words(text);
            return _typed.All(word => Begins(words, word));
        }

        // An item that has the word holds at least one of these, hyphens left out: the word itself, or what stands for it ("isdn" for "isosorbide").
        private static IEnumerable<string> Needles(string word)
        {
            var parts = word.Split('-', StringSplitOptions.RemoveEmptyEntries);
            var needles = GenericNames.SameWord.Keys.Concat(AlsoCalled.Keys).Where(k => Begins(Words(k), word)).Select(k => k.Replace("-", "")).Append(string.Concat(parts));
            if (parts.Length > 1) needles = needles.Concat(Needles(parts.MaxBy(p => p.Length)!));
            return GenericNames.SameWord.TryGetValue(word, out var full) ? needles.Concat(Needles(full.Split(' ')[0])) : needles;
        }

        /// <summary>The words of a name, with what else they are called: "Co-Amox 457mg/5 mL" has co-amoxiclav too, and "Ascorbic Acid" vitamin c.</summary>
        internal static HashSet<string> Words(string? name)
        {
            var words = new HashSet<string>(StringComparer.Ordinal);
            foreach (var word in Split(name)) Add(word);
            return words;

            void Add(string word)
            {
                var parts = word.Split('-');
                words.UnionWith(parts.Append(string.Concat(parts)));
                foreach (var w in parts.Append(word).Distinct())
                {
                    if (GenericNames.SameWord.TryGetValue(w, out var full)) foreach (var f in full.Split(' ')) Add(f);
                    if (AlsoCalled.TryGetValue(w, out var other)) words.UnionWith(other.Split(' '));
                }
            }
        }

        private static readonly Dictionary<string, string> AlsoCalled = new()
        {
            ["ascorbate"] = "vitamin c", ["ascorbic"] = "vitamin c", ["ferrous"] = "iron", ["iron"] = "ferrous", ["multivitamins"] = "vitamins"
        };

        // "5" begins 5mg and 50mg, it isn't in 25mg. A single letter is a vitamin's: "b complex".
        private static bool Begins(HashSet<string> words, string typed)
        {
            var parts = typed.Split('-');
            var word = string.Concat(parts);
            return (word.Length == 1 ? words.Contains(word) : words.Any(w => w.StartsWith(word, StringComparison.Ordinal)))
                || (parts.Length > 1 && parts.All(p => Begins(words, p)))
                || (GenericNames.SameWord.TryGetValue(typed, out var full) && full.Split(' ').All(w => Begins(words, w)));
        }

        private static List<string> Split(string? text) => Word().Matches(GenericNames.SameUnits(text ?? "")).Select(w => w.Value).ToList();

        // "co-amoxiclav" and "12.5mg" are one.
        [GeneratedRegex(@"[\p{L}\d]+(?:(?:(?<=\d)\.(?=\d)|-)[\p{L}\d]+)*")] private static partial Regex Word();
    }
}
