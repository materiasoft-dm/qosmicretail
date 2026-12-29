namespace Mercurius.Shared.Configuration
{
    /// <summary>
    /// What kind of shop a business is, chosen when it is created (Settings → Tenants). It decides the wording,
    /// which details are shown and the categories and fields it starts with (StarterCatalog on the server).
    /// A new type is one entry here plus its starter categories.
    /// </summary>
    public sealed record BusinessTypeInfo
    {
        /// <summary>Stored in Tenant.BusinessType; never change one that is in use.</summary>
        public required string Key { get; init; }
        public required string Label { get; init; }
        public required string Description { get; init; }
        /// <summary>Under the logo in the menu.</summary>
        public required string Tagline { get; init; }
        /// <summary>Bootstrap icon for products.</summary>
        public required string ProductIcon { get; init; }
        /// <summary>Whether a new business of this type starts with batch numbers and expiry on (Tenant.TracksExpiry).</summary>
        public required bool TracksExpiry { get; init; }
        /// <summary>Blood type, allergies and medical history on customers.</summary>
        public bool CustomerHealthDetails { get; init; }
        /// <summary>Generic name and brand on items (GenericNames).</summary>
        public bool GenericNames { get; init; }
        /// <summary>Background of "Choose your own password" until the business picks one (WelcomeBackgrounds).</summary>
        public required string WelcomeBackground { get; init; }
        /// <summary>"like dosage form or strength", in Settings.</summary>
        public required string FieldExamples { get; init; }
        /// <summary>Example choices for a pick-from-a-list field.</summary>
        public required string ChoiceExamples { get; init; }
        /// <summary>How a supplier might word an item on a receipt.</summary>
        public required string ReceiptNameExample { get; init; }
        /// <summary>Rows of the sample import file: SKU,Name,Category,Description,Cost,Price,In stock.</summary>
        public required string SampleImportRows { get; init; }
    }

    public static class BusinessTypes
    {
        public const string Pharmacy = "pharmacy";
        public const string Retail = "retail";
        public const string Food = "food";

        public static IReadOnlyList<BusinessTypeInfo> All { get; } = new[]
        {
            new BusinessTypeInfo
            {
                Key = Pharmacy,
                Label = "Pharmacy",
                Description = "Medicines with generic name, strength and dosage form, batches and expiry dates, and customers' health details.",
                Tagline = "Pharmacy POS",
                ProductIcon = "bi-capsule",
                TracksExpiry = true,
                CustomerHealthDetails = true,
                GenericNames = true,
                WelcomeBackground = WelcomeBackgrounds.Default,
                FieldExamples = "dosage form or strength",
                ChoiceExamples = "Tablet, Capsule, Syrup",
                ReceiptNameExample = "Cetirizine HCl 10mg tab",
                SampleImportRows =
                    "AMOX-250,Amoxicillin 250mg Capsule,Medicines,Antibiotic,5.00,8.50,100\n" +
                    "PARA-500,Paracetamol 500mg Tablet,Medicines,Pain reliever,1.20,2.00,250\n",
            },
            new BusinessTypeInfo
            {
                Key = Retail,
                Label = "Retail",
                Description = "Clothes, electronics, hardware, groceries and general goods, with brand, model, size, color and warranty.",
                Tagline = "Retail POS",
                ProductIcon = "bi-box-seam",
                TracksExpiry = false,
                WelcomeBackground = WelcomeBackgrounds.Plain,
                FieldExamples = "brand, size or color",
                ChoiceExamples = "Small, Medium, Large",
                ReceiptNameExample = "LED BULB 9W DL",
                SampleImportRows =
                    "BULB-9W,LED Bulb 9W Daylight,Hardware & Parts,E27 base,55.00,89.00,40\n" +
                    "SHIRT-M,Plain White Shirt Medium,Clothing & Footwear,Cotton,120.00,199.00,25\n",
            },
            new BusinessTypeInfo
            {
                Key = Food,
                Label = "Restaurant / Food",
                Description = "Counter-service meals, snacks and drinks, with serving size and allergens. No tables or kitchen tickets yet.",
                Tagline = "Food POS",
                ProductIcon = "bi-cup-straw",
                TracksExpiry = true,
                WelcomeBackground = WelcomeBackgrounds.Plain,
                FieldExamples = "serving size or allergens",
                ChoiceExamples = "Mild, Medium, Hot",
                ReceiptNameExample = "COKE 330ML CAN",
                SampleImportRows =
                    "COKE-330,Coke in Can 330mL,Drinks,Chilled,28.00,45.00,48\n" +
                    "CHIPS-60,Potato Chips 60g,Packaged Goods,Salted,18.00,30.00,60\n",
            },
        };

        public static bool IsValid(string? key) => All.Any(t => t.Key == key);

        /// <summary>The type for a stored key. Unknown or missing (an older server or a saved copy) is a pharmacy, as every business was.</summary>
        public static BusinessTypeInfo Of(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All[0];
    }
}
