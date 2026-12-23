using System.Text.Json;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Shared.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Models;

/// <summary>
/// The categories and custom fields a new business starts with, by its type (<see cref="BusinessTypes"/>).
/// Its administrator can change them afterwards under Settings. The pharmacy's are in <see cref="PharmacySeedData"/>.
/// </summary>
public static class StarterCatalog
{
    private sealed record Field(string Name, string Label, string Type = "text", params string[] Choices);
    private sealed record Category(string Name, string Description, params Field[] Fields);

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
