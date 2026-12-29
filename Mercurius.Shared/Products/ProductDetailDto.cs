namespace Mercurius.Shared.Products
{
    public class ProductDetailDto
    {
        public int Id { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        public string Name { get; set; } = string.Empty;
        // The two parts of a generic's name (GenericNames).
        public string? GenericName { get; set; }
        public string? BrandName { get; set; }
        public string? Description { get; set; }
        public int? ProductCategoryId { get; set; }
        public string? CategoryName { get; set; }
        // Where it is usually bought, when that isn't its category's supplier. Null: the category's.
        public int? SupplierId { get; set; }
        // Its own supplier's name, or else the category's.
        public string? SupplierName { get; set; }
        // The caller may not see costs (CostAccess), so the cost and markup below are null and 0.
        public bool CostHidden { get; set; }
        public decimal? CurrentCostPrice { get; set; }
        public decimal MarkUpPercentage { get; set; }
        public decimal? CurrentSalePrice { get; set; }
        public decimal? WholesalePrice { get; set; }
        // GCashItems: cash-in, cash-out or fee. Null leaves it as it is (older callers).
        public int? GCashKind { get; set; }
        public int? LeadTimeDays { get; set; }
        public decimal CurrentStock { get; set; }
        public decimal LowStockCount { get; set; }
        public string? Note { get; set; }
        public string? Model { get; set; }
        public string? CustomWarning { get; set; }
        public bool IsActive { get; set; }
        // Which edit of the details this is (Product.DetailsVersion); sent back with an edit so a clash is caught.
        public int DetailsVersion { get; set; }
        // The business is connected to Loyverse, whose syncs put back its own name, prices, stock and so on.
        public bool SyncsFromLoyverse { get; set; }
        // Site-relative URL of the product photo, or null if none was uploaded.
        public string? ImageUrl { get; set; }
        public DateTime CreateDate { get; set; }
        public DateTime? UpdatedDate { get; set; }
        // The category's custom fields (e.g. Generic name, Dosage form for Medicines), each with
        // this product's saved value.
        public List<ProductCustomFieldDto> CustomFields { get; set; } = new();
    }

    // A per-category custom field definition, plus this product's value for it (if any).
    public class ProductCustomFieldDto
    {
        public int CategoryFieldId { get; set; }
        public string FieldName { get; set; } = string.Empty;
        public string DisplayLabel { get; set; } = string.Empty;
        // text | number | select | checkbox | date | textarea
        public string FieldType { get; set; } = "text";
        public List<string> Options { get; set; } = new();
        public bool IsRequired { get; set; }
        public string? Value { get; set; }
    }

    public class CreateProductRequest
    {
        public string ProductCode { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        public string Name { get; set; } = string.Empty;
        // Null leaves them as they are (older callers); an item that has none yet gets them from its name (GenericNames).
        public string? GenericName { get; set; }
        public string? BrandName { get; set; }
        public string? Description { get; set; }
        public int? ProductCategoryId { get; set; }
        // Where it is usually bought. 0: from its category's supplier. Null leaves it as it is (older callers).
        public int? SupplierId { get; set; }
        public decimal? CurrentCostPrice { get; set; }
        public decimal MarkUpPercentage { get; set; }
        public decimal? CurrentSalePrice { get; set; }
        public decimal? WholesalePrice { get; set; }
        // GCashItems: cash-in, cash-out or fee. Null leaves it as it is (older callers).
        public int? GCashKind { get; set; }
        public int? LeadTimeDays { get; set; }
        public decimal LowStockCount { get; set; }
        public string? Note { get; set; }
        // CategoryFieldId -> value, for the chosen category's custom fields.
        public Dictionary<int, string?> CustomFieldValues { get; set; } = new();
    }

    public class UpdateProductRequest
    {
        public string ProductCode { get; set; } = string.Empty;
        public string? Barcode { get; set; }
        public string Name { get; set; } = string.Empty;
        // Null leaves them as they are (older callers); an item that has none yet gets them from its name (GenericNames).
        public string? GenericName { get; set; }
        public string? BrandName { get; set; }
        public string? Description { get; set; }
        public int? ProductCategoryId { get; set; }
        // Where it is usually bought. 0: from its category's supplier. Null leaves it as it is (older callers).
        public int? SupplierId { get; set; }
        public decimal? CurrentCostPrice { get; set; }
        public decimal MarkUpPercentage { get; set; }
        public decimal? CurrentSalePrice { get; set; }
        public decimal? WholesalePrice { get; set; }
        // GCashItems: cash-in, cash-out or fee. Null leaves it as it is (older callers).
        public int? GCashKind { get; set; }
        public int? LeadTimeDays { get; set; }
        public decimal LowStockCount { get; set; }
        public string? Note { get; set; }
        public bool IsActive { get; set; }
        // The DetailsVersion this edit started from. Null: no check (older callers).
        public int? BaseDetailsVersion { get; set; }
        // The sale price the person was shown (0 when it had none): the price changes only if CurrentSalePrice differs, since it can
        // move by itself while the form is open (an older batch sells out). Null: older callers.
        public decimal? BaseSalePrice { get; set; }
        public Dictionary<int, string?> CustomFieldValues { get; set; } = new();
    }

    // An edit by someone who may change only part of a product. What is left null stays as it is.
    public class UpdateProductDetailsRequest
    {
        // Names the item in the Outbox while this waits for a connection. A new name goes in Details.
        public string ProductName { get; set; } = string.Empty;
        public ProductDetailsEdit? Details { get; set; }
        public decimal? SalePrice { get; set; }
        public int? BaseDetailsVersion { get; set; }
    }

    public class ProductDetailsEdit
    {
        public string Name { get; set; } = string.Empty;
        // Null leaves them as they are (older callers).
        public string? GenericName { get; set; }
        public string? BrandName { get; set; }
        public string? Barcode { get; set; }
        public int? ProductCategoryId { get; set; }
        // Where it is usually bought. 0: from its category's supplier. Null leaves it as it is (older callers).
        public int? SupplierId { get; set; }
        public string? Description { get; set; }
        public string? Note { get; set; }
        public decimal LowStockCount { get; set; }
    }

    public class ProductImportStartedDto
    {
        public string JobId { get; set; } = string.Empty;
    }

    // Progress of a background CSV import (ProductImportBackgroundService), polled by the page.
    public class ProductImportStatusDto
    {
        // Queued | Parsing | Importing | Completed | Failed
        public string Status { get; set; } = string.Empty;
        public int Total { get; set; }
        public int Processed { get; set; }
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public int StockAdjusted { get; set; }
        public int Errors { get; set; }
        public List<string> Log { get; set; } = new();
        public string? ErrorMessage { get; set; }
    }

    // What a finished CSV import did, for the on-screen and printed report.
    public class ProductImportReportDto
    {
        public string? FileName { get; set; }
        public string Source { get; set; } = string.Empty;
        public DateTime? CompletedAt { get; set; }
        // Rows in the file. Rows with no line in Lines changed nothing.
        public int Total { get; set; }
        public List<ProductImportReportLineDto> Lines { get; set; } = new();
    }

    public class ProductImportReportLineDto
    {
        public string? ProductCode { get; set; }
        public string? Name { get; set; }
        // One of ProductImportResults.
        public string Result { get; set; } = string.Empty;
        public decimal StockBefore { get; set; }
        public decimal StockAfter { get; set; }
        public decimal Change { get; set; }
        public string? Note { get; set; }
    }

    public static class ProductImportResults
    {
        public const string Error = "Error";
        public const string StockRemoved = "Stock removed";
        public const string StockAdded = "Stock added";
        public const string DetailsUpdated = "Details updated";
        public const string NotCounted = "Not counted";
        public const string NewItem = "New item";

        // The order the report lists them in: what needs attention comes first.
        public static readonly string[] DisplayOrder = { Error, StockRemoved, StockAdded, DetailsUpdated, NotCounted, NewItem };
    }
}
