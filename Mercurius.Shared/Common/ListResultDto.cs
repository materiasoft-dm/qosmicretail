namespace Mercurius.Shared.Common
{
    public class ListResultDto<T>
    {
        public List<T> Items { get; set; } = new();
        public int Total { get; set; }
    }

    public class ProductOptionDto : Mercurius.Shared.Products.IProductChoice
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public string? GenericNotInName { get; set; }
        // Where it is usually bought. Only filled in for purchase orders.
        public int? SupplierId { get; set; }
    }

    public class SupplierOptionDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }
}
