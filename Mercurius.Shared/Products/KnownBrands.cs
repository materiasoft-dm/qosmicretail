using System.Text.RegularExpressions;

namespace Mercurius.Shared.Products
{
    /// <summary>
    /// What is in the brands whose item names don't say it, such as "Symdex-D Forte" and "Biogesic" (looked up 2026-12-29 and 2027-01-01 at the
    /// Philippine FDA, MIMS Philippines, the makers and Philippine pharmacies). An item whose brand gets on a list here is filled in at the next start
    /// and sync; what somebody typed on an item stays.
    /// </summary>
    internal static partial class KnownBrands
    {
        // By how the item's name starts. The volume of a bottle is added from the name.
        private static readonly (string Start, string Generic, string? Brand)[] Items = new (string, string, string?)[]
        {
            ("AlMgOH", "Aluminum Magnesium", null),
            ("Ampalaya Plus", "Ampalaya+Banaba", "Ampalaya Plus"),
            ("Appetason", "Buclizine+Iron+Vitamin B Complex", "Appetason"),
            ("Bactidol Heavy Phlegm", "Guaifenesin+Bromhexine Syrup 100mg/4mg/5ml", "Bactidol"),
            ("Bactidol Ichy Cough", "Ammonium Chloride+Diphenhydramine Syrup 125mg/12.5mg/5ml", "Bactidol"),
            ("Bactidol Itchy Cough", "Ammonium Chloride+Diphenhydramine Syrup 125mg/12.5mg/5ml", "Bactidol"),
            ("Betadine Antiseptic", "Povidone-Iodine", "Betadine"), // its feminine washes don't all have iodine
            ("Betadine Cleanser", "Povidone-Iodine Cleanser", "Betadine"),
            ("Betadine Gargle", "Povidone-Iodine Gargle", "Betadine"),
            ("Bewell - C Zinc", "Ascorbic Acid+Zinc", "Bewell-C"),
            ("Bubiron", "Buclizine+Iron+Vitamin B Complex", "Bubiron"),
            ("Calmoseptine", "Menthol+Zinc Oxide Ointment", "Calmoseptine"),
            ("Clirnaze", "Sodium Chloride Nasal Spray", "Clirnaze"),
            ("Com-B Forte", "Paracetamol+Vitamin B1+B6+B12 500mg/50mg/100mg/100mcg", "Com-B Forte"),
            ("Dehydrosol", "Oral Rehydration", "Dehydrosol"),
            ("Delcon Forte", "Paracetamol+Phenylephrine+Chlorphenamine 500mg/10mg/2mg", "Delcon Forte"),
            ("Dynatussin Cap", "Paracetamol+Guaifenesin+Phenylpropanolamine+Dextromethorphan+Chlorphenamine 325mg/50mg/30mg/15mg/1mg", "Dynatussin"),
            ("Equisine Moist", "Hypromellose Eye Drops 30mg/10ml", "Equisine Moist"),
            ("Esselogue", "Ketoanalogue+Amino Acid", "Esselogue"),
            ("Eurivit", "Multivitamins+Minerals Syrup", "Eurivit"),
            ("Finstal 5", "Finasteride 5mg", "Finstal"),
            ("Karvedilol 12.5mg", "Carvedilol 12.5mg", "Cardipres"),
            ("Ketorose", "Ketoanalogue+Amino Acid", "Ketorose"),
            ("Lilac 120ml", "Lactulose 120ml", "Lilac"),
            ("Lilac 60ml", "Lactulose 60ml", "Lilac"),
            ("Liver Gold", "Silymarin+Vitamin B Complex", "Liver Gold"),
            ("Mucobron Forte", "Guaifenesin+Phenylpropanolamine+Dextromethorphan+Chlorphenamine 50mg/25mg/10mg/2mg", "Mucobron Forte"),
            ("Mucobron Syrup", "Guaifenesin+Sodium Citrate Syrup 100mg/300mg/5ml", "Mucobron"),
            ("Mucotuss Forte", "Paracetamol+Guaifenesin+Phenylpropanolamine+Dextromethorphan+Chlorphenamine 325mg/50mg/12.5mg/10mg/1mg", "Mucotuss Forte"),
            ("Mucotuss Syrup", "Dextromethorphan+Guaifenesin Syrup 10mg/50mg/5ml", "Mucotuss"),
            ("Multicaps", "Multivitamins", "Multicaps"),
            ("NAC 200", "Acetylcysteine 200mg", null),
            ("NAC 600", "Acetylcysteine 600mg", null),
            ("Pharex B-Complex", "Vitamin B Complex 100mg/5mg/50mcg", "Pharex"),
            ("Phenyl + Brompheniramine", "Phenylpropanolamine+Brompheniramine", "Nasatapp"),
            ("Pluradec", "Guaifenesin+Phenylpropanolamine+Chlorphenamine Syrup 100mg/6.5mg/2mg/5ml", "Pluradec"),
            ("Prazole Plus", "Pantoprazole+Domperidone 40mg/30mg", "Prazole Plus"),
            ("PTU", "Propylthiouracil 50mg", "Rhea"),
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
        };

        // What the branded medicines are brands of, by how the item's name starts. The strength, form and volume come from the name:
        // "Biogesic 120mg 60ml (2-6y.o)" is Paracetamol 120mg 60ml.
        private static readonly (string Generic, string[] Brands)[] Branded =
        {
            ("Acetylcysteine", new[] { "Fluimucil" }),
            ("Aluminum Magnesium+Simeticone", new[] { "Kremil S", "Kremil-S" }),
            ("Ambroxol", new[] { "Ambrolex", "Mucosolvan", "Strepsils Chesty Cough" }),
            ("Amlodipine", new[] { "Ambesyl" }),
            ("Amoxicillin", new[] { "Himox", "Pediamox" }),
            ("Ascorbic Acid", new[] { "Bewell C", "Bewell-C", "Ceelin", "Poten-Cee" }),
            ("Ascorbic Acid+Collagen", new[] { "Poten-Cee w/ Collagen" }),
            ("Ascorbic Acid+Zinc", new[] { "Bewell-C Zinc", "Ceelin Plus", "Guard-C Plus", "Pedzinc Plus", "Poten-Cee + ZN", "Poten-Cee Plus" }),
            ("Aspirin", new[] { "Aspilet" }),
            ("Atenolol", new[] { "Therabloc" }),
            ("Bacillus Clausii", new[] { "Erceflora" }),
            ("Bacopa", new[] { "Memo Plus Gold" }),
            ("Benzocaine+Boric Acid+Eucalyptus", new[] { "United Home Burn" }),
            ("Benzydamine", new[] { "Difflam" }),
            ("Betamethasone+Dexchlorpheniramine", new[] { "Celestamine" }),
            ("Bisacodyl", new[] { "Dulcolax" }),
            ("Buclizine+Iron+Lysine+Vitamin B Complex", new[] { "Appebon Kid" }),
            ("Buclizine+Iron+Multivitamins", new[] { "Propan w/Iron", "Propan with Iron" }),
            ("Buclizine+Iron+Vitamin B Complex", new[] { "Appebon W/ Iron", "Appebon with Iron" }),
            ("Buclizine+Multivitamins", new[] { "Pediafortan", "Propan" }),
            ("Butamirate", new[] { "Sinecod" }),
            ("Calamine+Diphenhydramine", new[] { "Caladryl" }),
            ("Calcitriol", new[] { "Rocaltrol" }),
            ("Calcium Carbonate", new[] { "Calci-Aid" }),
            ("Calcium Carbonate+Vitamin D3+Minerals", new[] { "Calciumade", "Calciumaide", "Caltrate" }),
            ("Carbocisteine", new[] { "RobiKids", "Solmux" }),
            ("Carbocisteine+Salbutamol", new[] { "Solmux Broncho" }),
            ("Carbocisteine+Zinc", new[] { "Solmux Advance" }),
            ("Carvedilol", new[] { "Betacard" }),
            ("Cefuroxime", new[] { "Zoltax" }),
            ("Cetirizine", new[] { "Allerkid", "Alnix" }),
            ("Cetrimide+Benzalkonium Chloride", new[] { "Drapolene" }),
            ("Chlorhexidine", new[] { "Orahex" }),
            ("Cinnarizine", new[] { "Stugeron" }),
            ("Clonidine", new[] { "Catapres" }),
            ("Clopidogrel", new[] { "Neoclopid" }),
            ("Clotrimazole", new[] { "Canesten" }),
            ("CM-Glucan", new[] { "Immunomax" }),
            ("Co-Amoxiclav", new[] { "Augmentin" }),
            ("Cyproterone+Ethinylestradiol", new[] { "Althea Pills", "Diane Pills" }),
            ("Dequalinium Chloride", new[] { "Dequadin" }),
            ("Desogestrel+Ethinylestradiol", new[] { "Marvelon" }),
            ("Dextromethorphan", new[] { "Strepsils Dry Cough", "Vicks Formula 44" }),
            ("Dextromethorphan+Guaifenesin", new[] { "Robitussin DM" }),
            ("Dicycloverine", new[] { "Relestal" }),
            ("Diosmin+Hesperidin", new[] { "Daflon", "Hemorid" }),
            ("Dydrogesterone", new[] { "Duphaston" }),
            ("Empagliflozin", new[] { "Jardiance" }),
            ("Empagliflozin+Linagliptin", new[] { "Glyxambi" }),
            ("Eperisone", new[] { "Myonal" }),
            ("Erdosteine", new[] { "Ectrin" }),
            ("Etoricoxib", new[] { "Arcoxia" }),
            ("Famotidine+Calcium Carbonate+Magnesium Hydroxide", new[] { "Kremil-S Advance", "Kremil S Advance" }),
            ("Febuxostat", new[] { "Atenurix", "Furic" }),
            ("Fenofibrate", new[] { "Fenoflex" }),
            ("Finasteride", new[] { "Finstal" }),
            ("Folic Acid", new[] { "Folart", "Folicard" }),
            ("Gentian+Primula+Sorrel+Elder+Verbena", new[] { "Sinupret" }),
            ("Guaifenesin", new[] { "Robitussin" }),
            ("Hexetidine", new[] { "Bactidol" }),
            ("Hyoscine N-Butylbromide", new[] { "Buscopan" }),
            ("Hyoscine N-Butylbromide+Paracetamol", new[] { "Buscopan Plus", "Buscopan Venus" }),
            ("Ibuprofen", new[] { "Advil", "Medicol" }),
            ("Irbesartan", new[] { "Irbezyd" }),
            ("Iron+Folic Acid+Vitamin B Complex+Vitamin C", new[] { "Iberet Folic" }),
            ("Iron+Vitamin B Complex", new[] { "Ferlin" }),
            ("Iron+Vitamins", new[] { "Hemarate", "Sangobion" }),
            ("Ketoconazole", new[] { "Nizoral" }),
            ("Lactoferrin+Vitamin E+Zinc", new[] { "Lactezin" }),
            ("Lagundi", new[] { "Ascof", "Plemex" }),
            ("Levonorgestrel+Ethinylestradiol", new[] { "Lady Pills" }),
            ("Levonorgestrel+Ethinylestradiol+Iron", new[] { "Trust Pills" }),
            ("Levothyroxine", new[] { "Euthyrox" }),
            ("Loperamide", new[] { "Diatabs", "Imodium", "Lomotil" }),
            ("Loratadine", new[] { "Allerta", "Claritin" }),
            ("Losartan", new[] { "Arbloc" }),
            ("Losartan+Amlodipine", new[] { "Amlife", "Tozam" }),
            ("Lynestrenol", new[] { "Daphne Pills" }),
            ("Mebendazole", new[] { "Antiox" }),
            ("Meclizine", new[] { "Bonamine" }),
            ("Mefenamic Acid", new[] { "Dolfenal", "Ponstan" }),
            ("Melatonin", new[] { "Sleepwell" }),
            ("Metformin", new[] { "Glumet", "Neoform" }),
            ("Metoprolol", new[] { "Neobloc" }),
            ("Metronidazole", new[] { "Flagyl" }),
            ("Miconazole", new[] { "Daktarin" }),
            ("Mometasone", new[] { "Elica" }),
            ("Montelukast+Levocetirizine", new[] { "Zykast" }),
            ("Multivitamins", new[] { "Enervon", "Nutrilin", "Tiki Tiki" }),
            ("Multivitamins+Chlorella Growth Factor", new[] { "Growee" }),
            ("Multivitamins+Chlorella Growth Factor+Taurine", new[] { "Cherifer" }),
            ("Multivitamins+Chlorella Growth Factor+Taurine+CM-Glucan", new[] { "Cherifer Immunomax" }),
            ("Multivitamins+Chlorella Growth Factor+Taurine+Lysine", new[] { "Propan TLC" }),
            ("Multivitamins+Chlorella Growth Factor+Taurine+Zinc", new[] { "Cherifer Forte w/ Zinc", "Cherifer PGM w/Zinc", "Cherifer w/ Zinc" }),
            ("Multivitamins+Iron", new[] { "Stresstab", "Stresstabs" }),
            ("Multivitamins+Minerals", new[] { "Berocca", "Centrum", "Clusivol", "Maxvit", "Obimin", "Revicon" }),
            ("Multivitamins+Minerals+Ginseng", new[] { "Pharmaton", "Rogin E", "Rogin-E" }),
            ("Multivitamins+Minerals+Lysine", new[] { "Nutroplex" }),
            ("Multivitamins+Zinc", new[] { "Conzace", "Enervon + Zinc" }),
            ("Mupirocin", new[] { "Bactroban" }),
            ("Naproxen Sodium", new[] { "Flanax", "Skelan" }),
            ("Norethisterone+Ethinylestradiol", new[] { "Micropil" }),
            ("Oral Rehydration", new[] { "Hydrite", "Pedialyte", "Vivalyte" }),
            ("Oral Rehydration+Zinc", new[] { "Vivalyte Plus" }),
            ("Paracetamol", new[] { "Biogesic", "Calpol", "Tempra" }),
            ("Paracetamol+Caffeine", new[] { "Rexidol" }),
            ("Paracetamol+Ibuprofen", new[] { "Alaxan" }),
            ("Paracetamol+Phenylephrine", new[] { "Sinutab" }),
            ("Paracetamol+Phenylephrine+Chlorphenamine", new[] { "Bioflu", "Neozep", "Sinutab Cold Plus" }),
            ("Paracetamol+Phenylephrine+Chlorphenamine+Zinc", new[] { "Neozep Forte + Zinc" }),
            ("Paracetamol+Phenylephrine+Zinc", new[] { "Neozep Non Drowse" }),
            ("Paracetamol+Phenylpropanolamine", new[] { "Decolgen Non-Drowse", "Nasathera" }),
            ("Paracetamol+Phenylpropanolamine+Chlorphenamine", new[] { "Decolgen", "Nafarin-A" }),
            ("Paracetamol+Phenylpropanolamine+Dextromethorphan", new[] { "Tuseran" }),
            ("Paracetamol+Propyphenazone+Caffeine", new[] { "Saridon" }),
            ("Paracetamol+Vitamin B Complex", new[] { "Dolo-Neurobion" }),
            ("Phenylephrine+Chlorphenamine", new[] { "Disudrin", "Neozep Drops" }),
            ("Phenylpropanolamine+Brompheniramine", new[] { "Nasatapp" }),
            ("Phospholipids", new[] { "Essentiale" }),
            ("Pizotifen+Vitamin B Complex", new[] { "Mosegor Vita" }),
            ("Procaterol", new[] { "Brezu", "Meptin" }),
            ("Psyllium", new[] { "C-Lium" }),
            ("Racecadotril", new[] { "Hidrasec" }),
            ("Rifampicin+Isoniazid+Pyrazinamide+Ethambutol", new[] { "Fixcom 4", "Quadmax", "Quadtab" }),
            ("Salbutamol", new[] { "Asmalin", "Ventolin" }),
            ("Salbutamol+Guaifenesin", new[] { "Ventolin Expectorant" }),
            ("Senna", new[] { "Watsonal Castoria" }),
            ("Silymarin", new[] { "Liveraide" }),
            ("Simeticone", new[] { "Restime" }),
            ("Sitagliptin+Metformin", new[] { "Janumet", "Velmetia" }),
            ("Sodium Alginate+Sodium Bicarbonate+Calcium Carbonate", new[] { "Gaviscon", "Kremil S Cool Relief", "Kremil-S Cool Relief" }),
            ("Sodium Ascorbate", new[] { "Fern-C", "Poten-Cee N. A." }),
            ("Sodium Ascorbate+Zinc", new[] { "Fern-C Kidz", "Immunpro" }),
            ("Sodium Chloride Nasal", new[] { "Nasoclear", "Salinase" }),
            ("Sodium Citrate+Sodium Bicarbonate+Citric Acid+Tartaric Acid", new[] { "Ural" }),
            ("Spironolactone", new[] { "Aldactone" }),
            ("Telmisartan", new[] { "Micardis" }),
            ("Telmisartan+Amlodipine", new[] { "Twynsta" }),
            ("Telmisartan+Hydrochlorothiazide", new[] { "Micardis Plus" }),
            ("Tetrahydrozoline", new[] { "Visine" }),
            ("Tioconazole", new[] { "Trosyd" }),
            ("Trimetazidine", new[] { "Vastarel" }),
            ("Uridine+Vitamin B12+Folic Acid", new[] { "Keltican" }),
            ("Vildagliptin", new[] { "Galvus" }),
            ("Vildagliptin+Metformin", new[] { "Galvus Met", "Galvusmet" }),
            ("Vitamin B Complex", new[] { "Neurobion" }),
            ("Vitamin B Complex+Vitamin E", new[] { "Neurogen-E" }),
            ("Vitamin E", new[] { "Myra E" }),
            ("Xylitol", new[] { "Xylogel" }),
            ("Zinc Oxide", new[] { "Rashfree" }),
            ("Zinc Sulfate", new[] { "E zinc", "E-zinc" }),
        };

        // Something else under the name of one of these, or nobody confirms what is in it.
        private static readonly string[] Others = { "Bactidol Extra", "Tempra Cool Fever" };

        // The longest first: "Kremil-S Advance" is something else than Kremil-S.
        private static readonly (string Start, string Generic, string? Brand, bool StrengthInName)[] ByStart = Items.Select(i => (i.Start, i.Generic, i.Brand, false))
            .Concat(Branded.SelectMany(b => b.Brands.Select(start => (start, b.Generic, (string?)PlusWhat().Replace(start, ""), true))))
            .Concat(Others.Select(start => (start, "", (string?)null, false)))
            .OrderByDescending(i => i.Item1.Length).ToArray();

        // Names that are a generic's own, without a strength or a brand to tell it by.
        private static readonly string[] Drugs =
        {
            "Ascorbic", "Bacillus Claus", "Cefaclor", "Ferrous", "Furazolidone", "Gentamicin", "Hypromellose", "Isoniazid", "Lagundi", "Multivitamins",
            "Sodium Ascorbate", "Tobramycin", "Zinc Oxide"
        };

        public static (string Generic, string? Brand)? Find(string name)
        {
            var (start, generic, brand, strengthInName) = ByStart.FirstOrDefault(i => StartsWithWords(name, i.Start));
            if (string.IsNullOrEmpty(generic)) return null;
            var rest = name[start.Length..];
            var said = strengthInName ? new[] { Strength(), Form(), Size() }.Select(r => r.Match(Brackets().Replace(rest, " ")).Value) : new[] { Volume().Match(rest).Value };
            return (string.Join(' ', said.Where(s => s.Length > 0).Select(s => char.ToUpperInvariant(s[0]) + s[1..]).Prepend(generic)), brand);
        }

        public static bool IsDrug(string name) => Drugs.Any(d => name.StartsWith(d, StringComparison.OrdinalIgnoreCase));

        // "Symdex-D" isn't the start of "Symdex-Dry".
        private static bool StartsWithWords(string name, string start) =>
            name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && (name.Length == start.Length || !char.IsLetterOrDigit(name[start.Length]));

        // "Cherifer w/ Zinc" and "Enervon + Zinc" are Cherifer and Enervon.
        [GeneratedRegex(@"\s+(\+|w/).*$", RegexOptions.IgnoreCase)] private static partial Regex PlusWhat();
        [GeneratedRegex(@"\d+(\.\d+)?\s*ml\b", RegexOptions.IgnoreCase)] private static partial Regex Volume();
        [GeneratedRegex(@"\([^)]*\)?")] private static partial Regex Brackets();
        // "50mg/12.5mg", "10/5" and "75mg".
        [GeneratedRegex(@"\d+(\.\d+)?\s*(mg|mcg)?(/\d+(\.\d+)?\s*(mg|mcg)?)+(?![a-z\d])|\d+(\.\d+)?\s*(mg|mcg)\b", RegexOptions.IgnoreCase)] private static partial Regex Strength();
        [GeneratedRegex(@"(?<![a-z])(chewables?|cream|drops?|gargle|inhaler|lotion|lozenges?|nebule|ointment|oral gel|rotacap|sachet|shampoo|spray|suppository|syrup)(?![a-z])", RegexOptions.IgnoreCase)]
        private static partial Regex Form();
        [GeneratedRegex(@"\d+(\.\d+)?\s*(ml|g)\b", RegexOptions.IgnoreCase)] private static partial Regex Size();
    }
}
