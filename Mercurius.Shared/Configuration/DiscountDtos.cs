using System;

namespace Mercurius.Shared.Configuration
{
    public class DiscountDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsPercentage { get; set; }
        public decimal Value { get; set; }
        public bool IsActive { get; set; }
        public int Version { get; set; }
    }

    public class SaveDiscountRequest
    {
        public string Name { get; set; } = string.Empty;
        // True: Value is a percentage (20 = 20%). False: a fixed peso amount.
        public bool IsPercentage { get; set; }
        public decimal Value { get; set; }
        public bool IsActive { get; set; } = true;
        // The version the edit form loaded; ignored when creating.
        public int Version { get; set; }
    }

    // The same checks on the form and on the server.
    public static class DiscountRules
    {
        public const int MaxNameLength = 100;
        public const decimal MaxAmount = 1_000_000m;

        public static string? Check(string? name, bool isPercentage, decimal? value)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Name is required.";
            if (name.Trim().Length > MaxNameLength) return $"The name can be at most {MaxNameLength} characters.";
            if (value is not decimal v || v <= 0) return isPercentage ? "Enter a percentage above 0." : "Enter an amount above 0.";
            if (isPercentage && v > 100) return "A percentage can't be more than 100.";
            if (!isPercentage && v > MaxAmount) return "That amount is too large.";
            if (Math.Round(v, 2) != v) return "Use at most 2 decimal places.";
            return null;
        }
    }
}
