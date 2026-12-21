using System.Collections.Generic;
using System.Linq;

namespace Mercurius.Repo.Migrations.Data;

/// <summary>
/// The wordings on Norvic Drugs' delivery receipt of 19 Dec 2026 (order 1165530, 54 lines), matched by hand to the
/// shop's Loyverse products and checked against what staff received in Loyverse. Seeded as Receipt names so the
/// receipt reader matches Norvic's next receipts straight away. Used by the SeedNorvicReceiptNames migration of
/// both providers. Only for businesses synced from Loyverse (that is where these product names come from); creates
/// the supplier "Norvic Drugs" there if missing. Products are found by exact name; a renamed one is skipped.
/// NormalizedText is ReceiptWording.Normalize of the receipt text, worked out when this was written.
/// </summary>
public static class NorvicReceiptNames
{
    public const string Supplier = "Norvic Drugs";
    private const string Stamp = "2026-12-21 15:40:00";

    public static readonly (string ReceiptText, string NormalizedText, string ProductName)[] Lines =
    {
            ("ALLERKID SYR 30ML", "allerkid syrup 30ml", "Allerkid 5mg Syrup 30ml"),
            ("ALLERKID SYR 60ML", "allerkid syrup 60ml", "Allerkid 5mg Syrup 60ml"),
            ("ATC FISH OIL 1000MG SOFTGEL CAP 30'S", "atc fish oil 1000mg softgel capsule 30 s", "Fish Oil 1000mg (ATC)"),
            ("BIOFLU TAB 100'S", "bioflu tablet 100 s", "Bioflu"),
            ("BIOGESIC TAB 500'S", "biogesic tablet 500 s", "Biogesic 500mg"),
            ("CALMOSEPTINE OINT 3.5G", "calmoseptine ointment 3.5g", "Calmoseptine Ointment"),
            ("DECOLGEN FORTE CAPLET 100S (20/FLAP)", "decolgen forte caplet 100 s 20 flap", "Decolgen Forte"),
            ("ERCEFLORA GUT DEFENSE 2BCFU/5ML SUS", "erceflora gut defense 2 bcfu 5ml suspension", "Erceflora"),
            ("EXPEL PEDIA SYR 60ML", "expel pedia syrup 60ml", "Ambroxol 15mg Syrup 60ml (EXPEL)"),
            ("GAVISCON 10ML SACHET 24S", "gaviscon 10ml sachet 24 s", "Gaviscon Sachet"),
            ("GAVISCON DOUBLE ACTION 10ML SACHET 24", "gaviscon double action 10ml sachet 24", "Gaviscon Double Action Sachet"),
            ("LADY PILLS 28'S", "lady pills 28 s", "Lady Pills"),
            ("LOLA REMEDIOS FOOD SUPP SYRUP 15ML", "lola remedios food suppository syrup 15ml", "Lola Remedios"),
            ("MEDICOL ADVANCE 200MG SOFTGEL CAP 10", "medicol advance 200mg softgel capsule 10", "Medicol 200mg"),
            ("MEDICOL FORTE ADVANCE 400MG CAP", "medicol forte advance 400mg capsule", "Medicol 400mg"),
            ("NEOZEP FORTE + ZINC TAB 500'S", "neozep forte zinc tablet 500 s", "Neozep Forte + Zinc"),
            ("NEOZEP SYR 60ML", "neozep syrup 60ml", "Neozep syrup 60ml"),
            ("PEDIALYTE MILD 30 APPLE 500ML", "pedialyte mild 30 apple 500ml", "Pedialyte Mild 30 500ml"),
            ("PHAREX VIT B1+B6+B12 500'S", "pharex vit b 1 b 6 b 12 500 s", "Pharex B-Complex"),
            ("PLEMEX FORTE CAPSULE", "plemex forte capsule", "Plemex Forte Capsule"),
            ("POLIDENT ADHESIVE CREAM 20G", "polident adhesive cream 20g", "Polident 20g"),
            ("RESTIME 40MG/ML DROPS", "restime 40mg ml drops", "Restime Drops 40mg 10ml"),
            ("REXIDOL FORTE TAB 100'S", "rexidol forte tablet 100 s", "Rexidol Forte"),
            ("ROBITUSSIN DM 120ML", "robitussin dm 120ml", "Robitussin DM 120ml"),
            ("SOLMUX ADVANCE 500MG/5MG TAB", "solmux advance 500mg 5mg tablet", "Solmux Advance"),
            ("TEMPRA DROPS 15ML ORANGE", "tempra drops 15ml orange", "Tempra Drops 15ml"),
            ("TEMPRA FORTE SYR 60ML ORANGE", "tempra forte syrup 60ml orange", "Tempra Forte 60ml (6yrs+)"),
            ("TEMPRA SYR 120ML ORANGE", "tempra syrup 120ml orange", "Tempra Syrup 120ml (1-5yrs)"),
            ("TEMPRA SYR 60ML ORANGE", "tempra syrup 60ml orange", "Tempra syrup 60ml (1-5y.o)"),
            ("TRUST PILL 28'S", "trust pill 28 s", "Trust Pills"),
            ("VICKS FORMULA 44 100ML", "vicks formula 44 100ml", "Vicks Formula 44 100ml"),
            ("VIVALYTE APPLE FLAVOR 250ML", "vivalyte apple flavor 250ml", "Vivalyte Apple 250ml."),
            ("VIVALYTE ORANGE FLAVOR 230ML", "vivalyte orange flavor 230ml", "Vivalyte Plus Orange 250ml/ hydro boost 230ml."),
            ("ALCOPLUS ETHYL 70% 60ML", "alcoplus ethyl 70% 60ml", "Alcoplus Ethyl 60ml (Blue)"),
            ("EFFICASCENT OIL EXTREME 100ML", "efficascent oil extreme 100ml", "Efficascent Oil Extreme 100ml"),
            ("EFFICASCENT OIL EXTREME 25ML", "efficascent oil extreme 25ml", "Efficascent Oil Extreme 25ml"),
            ("EFFICASCENT RELAXING OIL 3ML", "efficascent relaxing oil 3ml", "Efficascent Relaxing Oil 3ml"),
            ("HAIR-BLACKEN SHAMPOO", "hair blacken shampoo", "Black Hair Shampoo"),
            ("JB OIL 25ML ALOE", "jb oil 25ml aloe", "Johnson's Oil ALOE VERA 25ml (Green)"),
            ("KATIALIS SMALL 5G", "katialis small 5g", "Katialis 5g"),
            ("KATINKO SML 10G 12'S", "katinko sml 10g 12 s", "Katinko 10g"),
            ("KOJIESAN SKIN LIGHTENING SOAP 2 IN 1 65G", "kojiesan skin lightening soap 2 in 1 65g", "Kojiesan 65g x 2s"),
            ("KOJIESAN SKIN LIGHTENING SOAP 3 IN 1 65G", "kojiesan skin lightening soap 3 in 1 65g", "Kojie San 65g x 3's"),
            ("MAXI PEEL #3 60ML", "maxi peel 3 60ml", "Maxipeel No.3 60ml"),
            ("RDL BABYFACE #2 60ML", "rdl babyface 2 60ml", "RDL No.2 60ml"),
            ("RDL BABYFACE #3 30ML", "rdl babyface 3 30ml", "RDL No.3 30ml"),
            ("RDL BABYFACE #3 60ML", "rdl babyface 3 60ml", "RDL No.3 60ml"),
            ("RDL FACIAL CLEANSER W/KALAMANSI 75ML", "rdl facial cleanser w kalamansi 75ml", "RDL Cleanser 75ml (Kalamansi/papaya)"),
            ("SALONPAS PATCH 10'S", "salonpas patch 10 s", "Salonpas Per Pack 10's"),
            ("TENDER CARE POWDER CLASSIC MILD 25G", "tender care powder classic mild 25g", "Tender Care Powder 25g (Blue)"),
            ("VICKS VAPORUB 5G", "vicks vaporub 5g", "Vicks Vaporub 5g"),
            ("VICKS VAPORUB 10G", "vicks vaporub 10g", "Vicks Vaporub 10g"),
            ("DAPHNE PILLS", "daphne pills", "Daphne Pills"),
            ("FLANAX FORTE TAB 250'S", "flanax forte tablet 250 s", "Flanax Forte"),
    };

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    private const string LoyverseTenants = "SELECT DISTINCT TenantId FROM IntegrationSettings WHERE Provider = 'Loyverse'";

    public static IEnumerable<string> UpSql()
    {
        yield return $"INSERT INTO Suppliers (TenantId, Name, IsActive) SELECT t.TenantId, {Q(Supplier)}, 1 FROM ({LoyverseTenants}) t "
            + $"WHERE NOT EXISTS (SELECT 1 FROM Suppliers s WHERE s.TenantId = t.TenantId AND s.Name = {Q(Supplier)})";

        foreach (var (text, normalized, product) in Lines)
        {
            yield return "INSERT INTO ReceiptNames (TenantId, SupplierId, ReceiptText, NormalizedText, ProductId, TimesConfirmed, CreatedUtc, LastConfirmedUtc, IsActive) "
                + $"SELECT s.TenantId, s.Id, {Q(text)}, {Q(normalized)}, "
                + $"(SELECT MIN(p.Id) FROM Products p WHERE p.TenantId = s.TenantId AND p.Name = {Q(product)}), 1, {Q(Stamp)}, {Q(Stamp)}, 1 "
                + $"FROM Suppliers s WHERE s.Name = {Q(Supplier)} AND s.TenantId IN ({LoyverseTenants}) "
                + $"AND EXISTS (SELECT 1 FROM Products p WHERE p.TenantId = s.TenantId AND p.Name = {Q(product)}) "
                + $"AND NOT EXISTS (SELECT 1 FROM ReceiptNames r WHERE r.TenantId = s.TenantId AND r.SupplierId = s.Id AND r.NormalizedText = {Q(normalized)})";
        }
    }

    public static IEnumerable<string> DownSql()
    {
        yield return $"DELETE FROM ReceiptNames WHERE CreatedUtc = {Q(Stamp)} AND TimesConfirmed = 1 "
            + $"AND SupplierId IN (SELECT Id FROM Suppliers WHERE Name = {Q(Supplier)})";
    }
}
