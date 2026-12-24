using System.Text.Json;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Models;

/// <summary>
/// The categories, custom fields and refund reasons a new business starts with, by its type (<see cref="BusinessTypes"/>).
/// Its administrator can change them afterwards under Settings. The pharmacy's categories are in <see cref="PharmacySeedData"/>.
/// </summary>
public static class StarterCatalog
{
    private sealed record Field(string Name, string Label, string Type = "text", params string[] Choices);
    private sealed record Category(string Name, string Description, params Field[] Fields);
    private sealed record Reason(string Name, string Description);

    private static readonly Field Brand = new("Brand", "Brand");
    private static readonly Field Size = new("Size", "Size");
    private static readonly Field Color = new("Color", "Color");
    private static readonly Field Material = new("Material", "Material");
    private static readonly Field Warranty = new("WarrantyMonths", "Warranty (months)", "number");
    private static readonly Field NetContent = new("NetContent", "Net weight or volume");
    private static readonly Field Allergens = new("Allergens", "Allergens");

    private static readonly Category[] Retail =
    {
        new("Clothing & Footwear", "Clothes, shoes, bags and accessories", Brand, Size, Color, Material),
        new("Electronics & Appliances", "Gadgets, appliances and accessories", Brand, new("Model", "Model"), Warranty, new("Power", "Power or voltage")),
        new("Hardware & Parts", "Tools, electrical, plumbing and spare parts", Brand, new("PartNumber", "Part number"), Size,
            new("Fits", "Fits (compatible models)", "textarea"), Warranty),
        new("Home & Kitchen", "Housewares, furniture and decor", Brand, Size, Color, Material),
        new("Groceries", "Packaged food, drinks and household supplies", Brand, NetContent,
            new("UnitOfMeasure", "Unit", "select", "Piece", "Pack", "Box", "Set", "Pair", "Roll", "Bottle", "Can", "Sachet", "Kilo", "Meter")),
        new("School & Office", "Paper, pens and office supplies", Brand, Size, Color),
        new("Toys & Gifts", "Toys, games, gifts and party supplies", Brand, Size, Color),
        new("General Merchandise", "Everything else", Brand, Size, Color),
    };

    private static readonly Field[] DishFields =
    {
        new("ServingSize", "Serving size"), Allergens,
        new("SpiceLevel", "Spice level", "select", "Not spicy", "Mild", "Medium", "Hot"),
        new("Vegetarian", "Vegetarian", "checkbox"),
    };

    private static readonly Category[] Food =
    {
        new("Meals", "Main dishes and combo meals", DishFields),
        new("Snacks & Sides", "Snacks, side dishes and extras", DishFields),
        new("Desserts & Pastries", "Cakes, bread, ice cream and sweets", DishFields),
        new("Drinks", "Coffee, juice, shakes and other drinks",
            new("DrinkSize", "Size", "select", "Small", "Medium", "Large", "12 oz", "16 oz", "22 oz"),
            new("HotOrCold", "Hot or cold", "select", "Hot", "Cold", "Either"), Allergens),
        new("Packaged Goods", "Bottled, canned and packed items sold as they are", Brand, NetContent, Allergens),
        new("Ingredients & Supplies", "Ingredients, packaging and cleaning supplies",
            new("UnitOfMeasure", "Unit", "select", "Piece", "Pack", "Kilo", "Gram", "Liter", "mL", "Tray", "Sack"),
            new("Storage", "Storage", "select", "Room temperature", "Chilled", "Frozen")),
    };

    private static readonly Reason WrongItem = new("Wrong item", "Not the product the customer needed, whoever made the mistake.");
    private static readonly Reason Damaged = new("Damaged or defective", "Broken, leaking, incomplete or not working.");
    private static readonly Reason ChangedMind = new("Customer changed mind", "Unopened and unused, so it can be sold again.");
    private static readonly Reason CashierMistake = new("Cashier mistake", "Wrong quantity, price or discount punched in, or the sale was entered twice.");
    private static readonly Reason Other = new("Other", "Anything else. Say what it was in the notes.");

    private static Reason[] RefundReasons(string businessType) => businessType switch
    {
        BusinessTypes.Pharmacy => new[]
        {
            WrongItem, Damaged,
            new("Expired or near expiry", "Past its expiry date, or too close to it to be used up."),
            new("Prescription changed", "The doctor changed or stopped the medicine."),
            new("Allergy or side effect", "The customer reacted to it or can't take it."),
            ChangedMind, CashierMistake, Other,
        },
        BusinessTypes.Retail => new[]
        {
            WrongItem, Damaged,
            new("Wrong size, color or fit", "The right product, but not the size, color or fit the customer needed."),
            ChangedMind, CashierMistake, Other,
        },
        BusinessTypes.Food => new[]
        {
            new("Wrong order", "Not what the customer ordered."),
            new("Quality complaint", "Cold, stale, spoiled, undercooked or badly made."),
            new("Not available", "Paid for, but it had run out."),
            new("Order cancelled", "The customer cancelled it or couldn't wait."),
            CashierMistake, Other,
        },
        _ => throw new ArgumentException($"No starter refund reasons for \"{businessType}\".", nameof(businessType)),
    };

    /// <summary>
    /// Adds the type's refund reasons to a business that has none to choose from, since a refund can't be made without one.
    /// Runs when a business is created and for every business at startup. What it already has, switched off, is left as it is.
    /// </summary>
    public static async Task AddRefundReasonsAsync(MercuriusDbContext dbContext, int tenantId, string businessType, ILogger logger, CancellationToken ct = default)
    {
        var existing = await dbContext.RefundReasons.IgnoreQueryFilters().Where(r => r.TenantId == tenantId)
            .Select(r => new { r.Name, r.IsActive }).ToListAsync(ct);
        if (existing.Any(r => r.IsActive)) return;

        var names = existing.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reasons = RefundReasons(businessType).Where(r => !names.Contains(r.Name))
            .Select(r => new RefundReason { TenantId = tenantId, Name = r.Name, Description = r.Description, IsActive = true }).ToList();
        if (reasons.Count == 0) return;
        dbContext.RefundReasons.AddRange(reasons);
        await dbContext.SaveChangesAsync(ct);
        logger.LogInformation("Added {Count} starter refund reasons ({BusinessType}) to tenant {TenantId}", reasons.Count, businessType, tenantId);
    }

    /// <summary>
    /// Adds the type's categories and fields. The caller makes sure the business has none yet, and runs this inside
    /// ITenantScopeOverride.UseTenant when it isn't the signed-in user's own.
    /// </summary>
    public static async Task SeedAsync(IUnitOfWork unitOfWork, MercuriusDbContext dbContext, int tenantId, string businessType,
        ILogger logger, CancellationToken ct = default)
    {
        if (businessType == BusinessTypes.Pharmacy)
        {
            await PharmacySeedData.SeedAsync(unitOfWork, dbContext, tenantId, logger);
            return;
        }

        var starter = businessType switch
        {
            BusinessTypes.Retail => Retail,
            BusinessTypes.Food => Food,
            _ => throw new ArgumentException($"No starter categories for \"{businessType}\".", nameof(businessType)),
        };
        var categories = starter.Select(c => new ProductCategory
        {
            TenantId = tenantId, Name = c.Name, Description = c.Description, IsActive = true, CreatedDate = DateTime.UtcNow
        }).ToList();
        await unitOfWork.Repository<ProductCategory>().AddRangeAsync(categories, ct);
        await unitOfWork.SaveChangesAsync(ct); // the fields need the categories' ids

        var fields = starter.Zip(categories).SelectMany(pair => pair.First.Fields.Select((f, order) => new CategoryField
        {
            TenantId = tenantId,
            CategoryId = pair.Second.Id,
            FieldName = f.Name,
            DisplayLabel = f.Label,
            FieldType = f.Type,
            Options = f.Choices.Length == 0 ? null : JsonSerializer.Serialize(f.Choices),
            SortOrder = order,
        })).ToList();
        await unitOfWork.Repository<CategoryField>().AddRangeAsync(fields, ct);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation("Added {Categories} starter categories and {Fields} fields ({BusinessType}) to tenant {TenantId}",
            categories.Count, fields.Count, businessType, tenantId);
    }
}
