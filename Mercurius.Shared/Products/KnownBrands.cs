using System.Text.RegularExpressions;

namespace Mercurius.Shared.Products
{
    /// <summary>
    /// What is in the brands whose item names don't say it, such as "Symdex-D Forte" (looked up 2026-12-29 at the Philippine FDA and Philippine
    /// pharmacies). A generic that gets on the list here is split like the others at the next start and sync; what somebody typed on an item stays.
    /// </summary>
    internal static partial class KnownBrands
    {
        // By how the item's name starts. The volume of a bottle is added from the name.
        private static readonly (string Start, string Generic, string? Brand)[] Items = new (string, string, string?)[]
        {
            ("AlMgOH", "Aluminum Magnesium", null),
            ("Ampalaya Plus", "Ampalaya+Banaba", "Ampalaya Plus"),
            ("Appetason", "Buclizine+Iron+Vitamin B Complex", "Appetason"),
            ("Bubiron", "Buclizine+Iron+Vitamin B Complex", "Bubiron"),
            ("Calmoseptine", "Menthol+Zinc Oxide Ointment", "Calmoseptine"),
            ("Clirnaze", "Sodium Chloride Nasal Spray", "Clirnaze"),
            ("Com-B Forte", "Paracetamol+Vitamin B1+B6+B12 500mg/50mg/100mg/100mcg", "Com-B Forte"),
            ("Dehydrosol", "Oral Rehydration", "Dehydrosol"),
            ("Delcon Forte", "Paracetamol+Phenylephrine+Chlorphenamine 500mg/10mg/2mg", "Delcon Forte"),
            ("Equisine Moist", "Hypromellose Eye Drops 30mg/10ml", "Equisine Moist"),
            ("Esselogue", "Ketoanalogue+Amino Acid", "Esselogue"),
            ("Eurivit", "Multivitamins+Minerals Syrup", "Eurivit"),
            ("Ketorose", "Ketoanalogue+Amino Acid", "Ketorose"),
            ("Liver Gold", "Silymarin+Vitamin B Complex", "Liver Gold"),
            ("Mucobron Syrup", "Guaifenesin+Sodium Citrate Syrup 100mg/300mg/5ml", "Mucobron"),
            ("Mucotuss Forte", "Paracetamol+Guaifenesin+Phenylpropanolamine+Dextromethorphan+Chlorphenamine 325mg/50mg/12.5mg/10mg/1mg", "Mucotuss Forte"),
            ("Mucotuss Syrup", "Dextromethorphan+Guaifenesin Syrup 10mg/50mg/5ml", "Mucotuss"),
            ("Multicaps", "Multivitamins", "Multicaps"),
            ("NAC 200", "Acetylcysteine 200mg", null),
            ("NAC 600", "Acetylcysteine 600mg", null),
            ("Pluradec", "Guaifenesin+Phenylpropanolamine+Chlorphenamine Syrup 100mg/6.5mg/2mg/5ml", "Pluradec"),
            ("Reprogen OB", "Prenatal Multivitamins+Minerals", "Reprogen OB"),
            ("SN Phos", "Lecithin+Vitamins", "SN Phos"),
            ("Symdex-D", "Paracetamol+Phenylpropanolamine+Chlorphenamine 325mg/25mg/2mg", "Symdex-D"),
            ("Symdex-D Drops", "Paracetamol+Phenylpropanolamine+Chlorphenamine Drops 100mg/6.25mg/0.5mg/ml", "Symdex-D"),
            ("Symdex-D Forte", "Paracetamol+Phenylpropanolamine+Chlorphenamine 500mg/25mg/2mg", "Symdex-D Forte"),
            ("Symdex-D Syrup", "Paracetamol+Phenylpropanolamine+Chlorphenamine Syrup 125mg/6.25mg/0.5mg/5ml", "Symdex-D"),
            ("Symeril", "Paracetamol+Phenylpropanolamine+Chlorphenamine 325mg/25mg/2mg", "Symeril"),
            ("Syntemax Opthalmic", "Polymyxin B+Neomycin+Dexamethasone Eye Drops", "Syntemax"),
            ("Syntemax Otic", "Polymyxin B+Neomycin+Dexamethasone Ear Drops", "Syntemax"),
            ("Vento Broncho-M", "Salbutamol+Guaifenesin+Bromhexine Syrup 1mg/50mg/4mg/5ml", "Vento Broncho-M"),
            ("Zinc Vita", "Zinc Sulfate Syrup", "Zinc Vita"),
        }.OrderByDescending(i => i.Item1.Length).ToArray();

        // Names that are a generic's own, without a strength or a brand to tell it by.
        private static readonly string[] Drugs =
        {
            "Ascorbic", "Bacillus Claus", "Cefaclor", "Ferrous", "Furazolidone", "Gentamicin", "Hypromellose", "Isoniazid", "Lagundi", "Multivitamins",
            "Sodium Ascorbate", "Tobramycin", "Zinc Oxide"
        };

        public static (string Generic, string? Brand)? Find(string name)
        {
            foreach (var (start, generic, brand) in Items)
            {
                if (!StartsWithWords(name, start)) continue;
                var volume = Volume().Match(name[start.Length..]);
                return (volume.Success ? $"{generic} {volume.Value}" : generic, brand);
            }
            return null;
        }

        public static bool IsDrug(string name) => Drugs.Any(d => name.StartsWith(d, StringComparison.OrdinalIgnoreCase));

        // "Symdex-D" isn't the start of "Symdex-Dry".
        private static bool StartsWithWords(string name, string start) =>
            name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && (name.Length == start.Length || !char.IsLetterOrDigit(name[start.Length]));

        [GeneratedRegex(@"\d+\s*ml\b", RegexOptions.IgnoreCase)] private static partial Regex Volume();
    }
}
