using System.Text.Json.Serialization;

namespace Mercurius.Shared.MedicineBatches
{
    public class MedicineBatchDto
    {
        public int Id { get; set; }
        public string BatchNumber { get; set; } = string.Empty;
        public DateTime ExpiryDate { get; set; }
        public DateTime ReceivedDate { get; set; }
        // Left out for someone who may not see costs (CostAccess). Out of the answer altogether, not sent as null: the installed
        // apps up to 1.0.23 expect a number here.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
        public decimal InitialQuantity { get; set; }
        public decimal RemainingQuantity { get; set; }
    }

    public class MedicineBatchListResultDto
    {
        public string ProductName { get; set; } = string.Empty;
        public List<MedicineBatchDto> Items { get; set; } = new();
    }

    public class CreateMedicineBatchRequest
    {
        public int ProductId { get; set; }
        public string BatchNumber { get; set; } = string.Empty;
        public DateTime ExpiryDate { get; set; }
        public decimal UnitCost { get; set; }
        public decimal UnitSalePrice { get; set; }
        public decimal InitialQuantity { get; set; }
    }
}
