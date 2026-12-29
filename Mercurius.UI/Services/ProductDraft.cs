using Mercurius.Shared.Products;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// What is typed on the product page, next to what was loaded: says what changed, and makes the request that saves it.
    /// Someone who may change only part of a product sends only that part.
    /// </summary>
    public sealed class ProductDraft
    {
        private readonly Values _loaded;

        public ProductDraft(ProductDetailDto product)
        {
            Product = product;
            _loaded = Values.Of(product);
        }

        /// <summary>The fields are bound to this.</summary>
        public ProductDetailDto Product { get; }

        /// <summary>Uploaded when the page is saved.</summary>
        public ChosenPhoto? Photo { get; set; }

        public bool Changed => FieldsChanged || Photo != null;
        public bool FieldsChanged => Values.Of(Product) != _loaded;
        public bool PriceChanged => Product.CurrentSalePrice != _loaded.SalePrice;

        /// <summary>One of the values Loyverse keeps was changed: a business connected to it gets Loyverse's back at a later sync.</summary>
        public bool LoyverseReplacesIt => LoyverseValues(Values.Of(Product)) != LoyverseValues(_loaded);

        public CreateProductRequest ToCreate() => new()
        {
            ProductCode = Product.ProductCode,
            Barcode = Product.Barcode,
            Name = Product.Name,
            GenericName = IfTyped(Product.GenericName, _loaded.Details.Generic),
            BrandName = IfTyped(Product.BrandName, _loaded.Details.Brand),
            Description = Product.Description,
            ProductCategoryId = Product.ProductCategoryId,
            SupplierId = Product.SupplierId ?? 0,
            CurrentCostPrice = Product.CurrentCostPrice,
            MarkUpPercentage = Product.MarkUpPercentage,
            CurrentSalePrice = Product.CurrentSalePrice,
            WholesalePrice = Product.WholesalePrice,
            GCashKind = Product.GCashKind,
            LeadTimeDays = Product.LeadTimeDays,
            LowStockCount = Product.LowStockCount,
            Note = Product.Note,
            CustomFieldValues = CustomFieldValues()
        };

        public UpdateProductRequest ToUpdate() => new()
        {
            ProductCode = Product.ProductCode,
            Barcode = Product.Barcode,
            Name = Product.Name,
            GenericName = IfTyped(Product.GenericName, _loaded.Details.Generic),
            BrandName = IfTyped(Product.BrandName, _loaded.Details.Brand),
            Description = Product.Description,
            ProductCategoryId = Product.ProductCategoryId,
            SupplierId = Product.SupplierId ?? 0,
            CurrentCostPrice = Product.CurrentCostPrice,
            MarkUpPercentage = Product.MarkUpPercentage,
            CurrentSalePrice = Product.CurrentSalePrice,
            BaseSalePrice = _loaded.SalePrice ?? 0,
            WholesalePrice = Product.WholesalePrice,
            GCashKind = Product.GCashKind,
            LeadTimeDays = Product.LeadTimeDays,
            LowStockCount = Product.LowStockCount,
            Note = Product.Note,
            IsActive = Product.IsActive,
            BaseDetailsVersion = Product.DetailsVersion,
            CustomFieldValues = CustomFieldValues()
        };

        /// <summary>For someone without the full edit permission: only what they changed.</summary>
        public UpdateProductDetailsRequest ToPartialUpdate() => new()
        {
            ProductName = _loaded.Details.Name,
            Details = Values.Of(Product).Details == _loaded.Details ? null : new ProductDetailsEdit
            {
                Name = Product.Name,
                GenericName = IfTyped(Product.GenericName, _loaded.Details.Generic),
                BrandName = IfTyped(Product.BrandName, _loaded.Details.Brand),
                Barcode = Product.Barcode,
                ProductCategoryId = Product.ProductCategoryId,
                SupplierId = Product.SupplierId ?? 0,
                Description = Product.Description,
                Note = Product.Note,
                LowStockCount = Product.LowStockCount
            },
            SalePrice = PriceChanged ? Product.CurrentSalePrice : null,
            BaseDetailsVersion = Product.DetailsVersion
        };

        // One left as it was isn't sent, so it still follows the item's name.
        private static string? IfTyped(string? now, string loaded) => (now ?? "") == loaded ? null : now ?? "";

        private Dictionary<int, string?> CustomFieldValues() => Product.CustomFields.ToDictionary(f => f.CategoryFieldId, f => f.Value);

        // A barcode for an item that had none stays: Loyverse has none for it, or it would have been here already.
        private (string, string?, int?, decimal, decimal?, string, decimal?, bool) LoyverseValues(Values v) =>
            (v.Details.Name, _loaded.Details.Barcode == "" ? null : v.Details.Barcode, v.Details.Category, v.Details.LowStock, v.SalePrice, v.Rest.Sku, v.Rest.Cost, v.Rest.IsActive);

        // An emptied field can come back as null or as "", which is no change.
        private sealed record Values(
            (string Name, string Barcode, int? Category, int? Supplier, string Description, string Note, decimal LowStock, string Generic, string Brand) Details,
            decimal? SalePrice,
            (string Sku, decimal? Cost, decimal Markup, decimal? Wholesale, int GCash, int? LeadTime, bool IsActive, string CustomFields) Rest)
        {
            public static Values Of(ProductDetailDto p) => new(
                (p.Name ?? "", p.Barcode ?? "", p.ProductCategoryId, p.SupplierId, p.Description ?? "", p.Note ?? "", p.LowStockCount, p.GenericName ?? "", p.BrandName ?? ""),
                p.CurrentSalePrice,
                (p.ProductCode ?? "", p.CurrentCostPrice, p.MarkUpPercentage, p.WholesalePrice, p.GCashKind ?? 0, p.LeadTimeDays, p.IsActive,
                    string.Join('\n', p.CustomFields.Select(f => $"{f.CategoryFieldId}={f.Value}"))));
        }
    }

    public sealed record ChosenPhoto(byte[] Bytes, string FileName, string ContentType)
    {
        public string DataUrl { get; } = $"data:{ContentType};base64,{Convert.ToBase64String(Bytes)}";
    }
}
