using System.Text.RegularExpressions;

namespace Mercurius.Shared.Products
{
    /// <summary>
    /// The generic name and the brand of an item, which the shop's item names hold together: "Losartan 50mg (Natrasol)" is Losartan 50mg, brand
    /// Natrasol. Only in the categories of generics: a branded item's name says something else in brackets, such as a flavor or an age. What is in
    /// those brands was looked up (<see cref="KnownBrands"/>): "Atenurix 40mg" is Febuxostat 40mg.
    /// </summary>
    public static partial class GenericNames
    {
        public const int MaxLength = 200;

        /// <summary>The field some categories of a pharmacy's starter list have for it (PharmacySeedData), which the product form shows instead.</summary>
        public const string CategoryField = "GenericName";

        public static bool IsGenericsCategory(string? category) => category?.Contains("generic", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>Both null when the name doesn't say, and isn't one of the <see cref="KnownBrands"/> either.</summary>
        public static (string? Generic, string? Brand) Split(string? name, string? category)
        {
            if (string.IsNullOrWhiteSpace(name)) return (null, null);
            if (KnownBrands.Find(name.Trim()) is { } known) return known;
            if (!IsGenericsCategory(category)) return (null, null);
            var brand = Tidy(string.Join("/", Brackets().Matches(name).Select(m => m.Value.Trim(' ', '(', ')'))));
            var generic = Tidy(Brackets().Replace(SupplierNote().Replace(name, ""), " "));
            // Without a brand, a name with a strength is a generic's: "Furosemide 40mg".
            if (generic.Length == 0 || (brand.Length == 0 && !Strength().IsMatch(generic) && !KnownBrands.IsDrug(generic))) return (null, null);
            return (Cut(generic), brand.Length == 0 ? null : Cut(brand));
        }

        /// <summary>Whether what was taken for the generic name is a brand, as in "Clirnaze Nasal Spray (Sodium Chloride)".</summary>
        public static bool IsKnownBrand(string? genericName) => genericName != null && KnownBrands.Find(genericName) is { Brand: not null };

        /// <summary>
        /// The same for every brand of one drug in one strength and form, however it is written: "Cefalexin 250mg/5ml Syrup 60mL" and
        /// "Cefalexin  250mg 60ml". Null without a generic name.
        /// </summary>
        public static string? Key(string? genericName)
        {
            if (string.IsNullOrWhiteSpace(genericName)) return null;
            var name = Per5Ml().Replace(SameUnits(Brackets().Replace(genericName, " ")), " "); // how a syrup's strength is always given
            name = LooseDot().Replace(name, " ");
            var words = Between().Split(name).Select(w => SameWord.GetValueOrDefault(w, w)).SelectMany(w => w.Split(' ')).Where(w => w.Length > 0 && !Solid.Contains(w)).ToHashSet();
            if (words.Any(w => Volume().IsMatch(w))) words.ExceptWith(Liquid);
            return words.Count == 0 ? null : string.Join(' ', words.Order(StringComparer.Ordinal));
        }

        /// <summary>The generic name to show with an item, when the item's own name doesn't say it: "Febuxostat 40mg" for "Atenurix 40mg".</summary>
        public static string? NotInName(string? name, string? genericName)
        {
            if (string.IsNullOrWhiteSpace(genericName) || name?.Contains(genericName, StringComparison.OrdinalIgnoreCase) == true) return null;
            var said = GenericSearch.Words(name);
            return GenericSearch.Words(genericName).All(w => char.IsDigit(w[0]) || Solid.Contains(w) || said.Contains(w)) ? null : genericName;
        }

        // Short for the same, spelled the old or American way, or misspelled in the shop's own items.
        internal static readonly Dictionary<string, string> SameWord = new()
        {
            ["acyclovir"] = "aciclovir", ["carbocysteine"] = "carbocisteine", ["cephalexin"] = "cefalexin", ["cgf"] = "chlorella growth factor",
            ["chlorpheniramine"] = "chlorphenamine", ["clausi"] = "clausii", ["co-amox"] = "co-amoxiclav", ["cpm"] = "chlorphenamine", ["dexa"] = "dexamethasone",
            ["dicyclomine"] = "dicycloverine", ["glimep"] = "glimepiride", ["guai"] = "guaifenesin", ["hctz"] = "hydrochlorothiazide", ["hisperidin"] = "hesperidin",
            ["hydrochrolothiazide"] = "hydrochlorothiazide", ["isdn"] = "isosorbide dinitrate", ["ketoanalogues"] = "ketoanalogue",
            ["levetiracitem"] = "levetiracetam", ["mononitrare"] = "mononitrate", ["multivatimins"] = "multivitamins", ["opth"] = "ophthalmic",
            ["opthalmic"] = "ophthalmic", ["ors"] = "oral rehydration", ["pio"] = "pioglitazone", ["ppa"] = "phenylpropanolamine", ["primerose"] = "primrose",
            ["simethicone"] = "simeticone", ["sylimarin"] = "silymarin", ["vit"] = "vitamin"
        };

        // Some names say it and some don't, for the same thing.
        private static readonly HashSet<string> Solid = new() { "tab", "tabs", "tablet", "tablets", "cap", "caps", "capsule", "capsules", "1s" };
        private static readonly string[] Liquid = { "syrup", "suspension" };

        // "Levothyroxine100mcg" and "100 mcg" as "100mcg".
        internal static string SameUnits(string text) => SpaceInStrength().Replace(NoSpaceBeforeStrength().Replace(text.ToLowerInvariant(), " "), "$1$2");

        private static string Tidy(string text) => Spaces().Replace(text, " ").Trim(' ', '.', '/', '-', ',');
        private static string Cut(string text) => text.Length <= MaxLength ? text : text[..MaxLength];

        // With one of the two missing as well: "Doxycycline 100mg DOTHIX)".
        [GeneratedRegex(@"\([^)]*(\)|$)|[^\s()]*\)")] private static partial Regex Brackets();
        // "Bisacodyl 5mg (DYLAX) - RK": from which supplier.
        [GeneratedRegex(@"(?<=\))\s*-\s*\w+\s*$")] private static partial Regex SupplierNote();
        [GeneratedRegex(@"\d\s*(mg|mcg|g)\b", RegexOptions.IgnoreCase)] private static partial Regex Strength();
        [GeneratedRegex(@"(?<=[a-z])(?=\d+(\.\d+)?\s*(mg|mcg|g|ml)\b)")] private static partial Regex NoSpaceBeforeStrength();
        [GeneratedRegex(@"(\d)\s*(mg|mcg|g|ml)(?:rams?)?\b")] private static partial Regex SpaceInStrength();
        [GeneratedRegex(@"/\s*5ml\b")] private static partial Regex Per5Ml();
        [GeneratedRegex(@"\.(?!\d)")] private static partial Regex LooseDot();
        [GeneratedRegex(@"[\s+,&]+|(?<=[a-z])/(?=[a-z])")] private static partial Regex Between();
        [GeneratedRegex(@"^\d+(\.\d+)?ml$")] private static partial Regex Volume();
        [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    }
}
