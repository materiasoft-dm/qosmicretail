namespace Mercurius.Shared.Products
{
    public class ProductListItemDto : IProductChoice
    {
        public int Id { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? GenericNotInName { get; set; }
        public string? Category { get; set; }
        // Where it is usually bought: its own supplier, or its category's.
        public string? Supplier { get; set; }
        public decimal Stock { get; set; }
        // Null for someone who may not see costs: CostAccess.
        public decimal? CostPrice { get; set; }
        public decimal? SalePrice { get; set; }
        public decimal LowStockCount { get; set; }
        public bool IsActive { get; set; }
        public int? GCashKind { get; set; }
    }

    public class ProductListResultDto
    {
        public List<ProductListItemDto> Items { get; set; } = new();
        public int Total { get; set; }
    }
}
