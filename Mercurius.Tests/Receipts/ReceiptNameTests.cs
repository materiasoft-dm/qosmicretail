using System;
using System.Collections.Generic;
using Mercurius.Repo.Models;
using Mercurius.Services;
using Mercurius.Shared.Shipments;
using Xunit;

namespace Mercurius.Tests.Receipts;

public class ReceiptNameTests
{
    [Theory]
    [InlineData("Cetirizine HCl 10mg tab", "cetirizine hydrochloride 10mg tablet")]
    [InlineData("CETIRIZINE Hydrochloride 10 MG Tablets", "cetirizine hydrochloride 10mg tablet")]
    [InlineData("Amoxicillin 500 mg. caps", "amoxicillin 500mg capsule")]
    [InlineData("Losartan K 50mgs", "losartan potassium 50mg")]
    [InlineData("Paracetamol 120mg/5ml susp 60 mL", "paracetamol 120mg 5ml suspension 60ml")]
    [InlineData("Ascorbic acid 500.0 mg", "ascorbic acid 500mg")]
    public void Normalize_SpellsOutAbbreviationsAndStrengths(string text, string expected) =>
        Assert.Equal(expected, ReceiptWording.Normalize(text));

    private static readonly DateTime T = new(2026, 12, 1);

    [Fact]
    public void Lookup_PrefersTheSuppliersOwnWording_AndNeedsAgreementWithNoSupplier()
    {
        var names = new List<ReceiptNameMemory.Known>
        {
            new("Biogesic", "biogesic", 1, 7, T),
            new("Biogesic", "biogesic", 2, 8, T.AddDays(1)),
            new("Biogesic", "biogesic", 3, null, T.AddDays(2)),
            new("Neozep", "neozep", 4, 7, T),
            new("Neozep", "neozep", 4, 8, T),
        };

        Assert.Equal(1, ReceiptNameMemory.Lookup(names, 7)["biogesic"]);
        Assert.Equal(2, ReceiptNameMemory.Lookup(names, 8)["biogesic"]);
        Assert.Equal(3, ReceiptNameMemory.Lookup(names, 9)["biogesic"]); // saved with no supplier
        var anySupplier = ReceiptNameMemory.Lookup(names, null);
        Assert.False(anySupplier.ContainsKey("biogesic")); // suppliers disagree
        Assert.Equal(4, anySupplier["neozep"]);
    }

    [Fact]
    public void Apply_CorrectsAGuessAndMatchesAnUnmatchedLine()
    {
        var products = new Dictionary<int, Product>
        {
            [1] = new() { Id = 1, Name = "Cetirizine Hydrochloride 10mg Tablet", CurrentSalePrice = 8m, CurrentCostPrice = 5m },
            [2] = new() { Id = 2, Name = "Cetirizine 10mg Syrup", CurrentSalePrice = 90m },
            [3] = new() { Id = 3, Name = "Losartan Potassium 50mg", CurrentSalePrice = 12m, CurrentCostPrice = 6m },
        };
        var result = new ReceiptScanResponseDto
        {
            Suggestions = { new ReceiptScanItemDto { ReceiptText = "Cetirizine HCL 10MG TAB", ProductId = 2, ProductName = "Cetirizine 10mg Syrup", Quantity = 100 } },
            Unmatched = { new ReceiptScanItemDto { ReceiptText = "LOSARTAN K 50 mg", Quantity = 30 }, new ReceiptScanItemDto { ReceiptText = "Freebie", Quantity = 1 } },
        };
        var lookup = new Dictionary<string, int>
        {
            [ReceiptWording.Normalize("Cetirizine HCl 10mg tab")] = 1,
            [ReceiptWording.Normalize("Losartan K 50mg")] = 3,
        };

        ReceiptNameMemory.Apply(result, lookup, products);

        Assert.Equal(2, result.Suggestions.Count);
        Assert.Equal(1, result.Suggestions[0].ProductId);
        Assert.True(result.Suggestions[0].FromSavedName);
        Assert.Equal(3, result.Suggestions[1].ProductId);
        Assert.Equal(6m, result.Suggestions[1].UnitCost); // nothing read: the product's cost
        Assert.Equal("Freebie", Assert.Single(result.Unmatched).ReceiptText);
        Assert.Equal(new[] { "Freebie" }, result.UnmatchedLines);
    }

    [Fact]
    public void LineMatcher_UsesSavedNamesAndAbbreviations()
    {
        var cetirizine = new Product { Id = 1, Name = "Cetirizine Hydrochloride 10mg Tablet", IsActive = true };
        var mefenamic = new Product { Id = 2, Name = "Dolfenal 500mg", IsActive = true };
        var products = new[] { cetirizine, mefenamic };
        var saved = new Dictionary<string, Product> { [ReceiptWording.Normalize("Mefenamic acid 500mg cap")] = mefenamic };

        var result = ReceiptLineMatcher.Match("Cetirizine HCl 10mg tab 100\nMEFENAMIC ACID 500MG CAP 50", products, saved);

        Assert.Equal(2, result.Suggestions.Count);
        Assert.Equal(1, result.Suggestions[0].ProductId);
        Assert.Equal(100m, result.Suggestions[0].Quantity);
        Assert.Equal(2, result.Suggestions[1].ProductId);
        Assert.True(result.Suggestions[1].FromSavedName);
        Assert.Equal(50m, result.Suggestions[1].Quantity);
    }
}
