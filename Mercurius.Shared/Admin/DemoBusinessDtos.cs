using System;
using System.Collections.Generic;

namespace Mercurius.Shared.Admin
{
    /// <summary>Platform Admin → "Create demo business".</summary>
    public class CreateDemoBusinessRequestDto
    {
        public string BusinessName { get; set; } = "Monkey Business";
        /// <summary>The owner's sign-in; the other staff accounts use the same domain.</summary>
        public string AdminEmail { get; set; } = "";
        /// <summary>Used for the owner and every staff account.</summary>
        public string Password { get; set; } = "";
        /// <summary>Days of sales history (14-180).</summary>
        public int Days { get; set; } = 90;
    }

    public class DemoBusinessStatusDto
    {
        /// <summary>Idle, Running, Done or Failed.</summary>
        public string State { get; set; } = "Idle";
        public string? Step { get; set; }
        public string? BusinessName { get; set; }
        public int? TenantId { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? FinishedUtc { get; set; }
        public string? Error { get; set; }
        public int Products { get; set; }
        public int Customers { get; set; }
        public int Suppliers { get; set; }
        public int Sales { get; set; }
        public int WholesaleOrders { get; set; }
        public int Refunds { get; set; }
        public int Adjustments { get; set; }
        public int PurchaseOrders { get; set; }
        public int Deliveries { get; set; }
        public decimal SalesTotal { get; set; }
        public List<string> StaffAccounts { get; set; } = new();
    }
}
