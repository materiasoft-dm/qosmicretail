using System.Text.Json.Nodes;
using static Mercurius.Services.Claude.ToolKind;

namespace Mercurius.Services.Claude
{
    /// <summary>
    /// Everything Claude can do. Left out on purpose: ringing up retail sales, users, roles, passwords, API keys, and keys or
    /// tokens of other services. To add one, name an API endpoint here; its permission comes with it.
    /// </summary>
    public static class ClaudeTools
    {
        private static ToolArg Text(string name, string description, bool required = false) => new(name, "string", description, required);
        private static ToolArg Number(string name, string description, bool required = false) => new(name, "number", description, required);
        private static ToolArg Id(string name, string description, bool required = true) => new(name, "integer", description, required);
        private static ToolArg Whole(string name, string description) => new(name, "integer", description);
        private static ToolArg YesNo(string name, string description, bool required = false) => new(name, "boolean", description, required);
        private static ToolArg List(string name, string description, params ToolArg[] fields) => new(name, "array", description, true) { Fields = fields };

        private static readonly ToolArg Search = Text("search", "Only results containing this text.");
        private static readonly ToolArg Page = Whole("page", "Page number, from 1.");
        private static readonly ToolArg PageSize = Whole("pageSize", "Results per page, at most 200. Default 25.");
        private static readonly ToolArg Descending = YesNo("desc", "Sort highest or latest first.");
        private static readonly ToolArg From = Text("from", "First day, yyyy-MM-dd.", true);
        private static readonly ToolArg To = Text("to", "Last day (included), yyyy-MM-dd.", true);
        private static readonly ToolArg Note = Text("note", "A note to keep with it.");

        private static readonly ToolArg[] ProductFields =
        [
            Text("name", "Item name."), Text("genericName", "Generic name with strength and form, such as Losartan 50mg. In a category of generics, the low stock list counts the items with the same one together."), Text("brandName", "Brand."),
            Text("productCode", "SKU."), Text("barcode", "Barcode; empty text removes it."), Text("description", "Description."),
            Id("productCategoryId", "Category id, from list_categories.", false),
            Id("supplierId", "Its usual supplier, from list_suppliers. 0: its category's supplier.", false),
            Number("currentCostPrice", "Cost per unit."), Number("markUpPercentage", "Markup percentage. Doesn't change the sale price by itself."),
            Number("currentSalePrice", "Retail price per unit, VAT included."), Number("wholesalePrice", "Wholesale price per unit."),
            Number("lowStockCount", "Stock level at which the item counts as low."), Whole("leadTimeDays", "Days a reorder takes."), Text("note", "Internal note."),
        ];

        private static readonly ToolArg[] ProductEdit = [Id("id", "Product id."), .. ProductFields, YesNo("isActive", "False hides the item from the till (this app's delete).")];

        private static readonly ToolArg OrderLines = List("lines", "The items ordered.",
            Id("productId", "Product id."), Number("quantity", "Units.", true), Number("estimatedUnitCost", "Expected cost per unit."));

        private static readonly ToolArg[] CustomerFields =
        [
            Text("firstName", "First name."), Text("middleName", "Middle name."), Text("lastName", "Last name."), Whole("age", "Age."), Text("gender", "Gender."),
            Text("contactNumber", "Phone number."), Text("emailAddress", "Email address."),
        ];

        // Health and tax details stay in Mercurius.
        private static readonly string[] CustomerPrivate = ["bloodType", "allergies", "medicalHistory", "tinnumber"];

        private static readonly ToolArg[] LocationFields =
        [
            Text("name", "Branch name."), Text("mobilePhone", "Mobile."), Text("phoneNumber", "Phone."), Text("emailAddress", "Email."),
            Text("addressLine1", "Address."), Text("addressLine2", "Address, second line."), Text("cityTown", "City or town."), Text("province", "Province."), Text("country", "Country."),
            Number("dailySalesTargetAmount", "Daily sales target in pesos."), Number("monthlySalesTargetAmount", "Monthly sales target in pesos."),
        ];

        private static Action<JsonObject> Default(string name, JsonNode value) => body => { if (body[name] == null) body[name] = value.DeepClone(); };
        private static void NewSyncId(JsonObject body) => body["syncId"] = Guid.NewGuid().ToString();

        private static void ProductBody(JsonObject body)
        {
            body["baseDetailsVersion"] = body["detailsVersion"]?.DeepClone(); // refused if someone edits it in between
            body["baseSalePrice"] = body["currentSalePrice"]?.DeepClone() ?? 0; // a price that differs from it reaches the batches too
            // The API replaces the custom fields with what it's sent, so send back the ones it has.
            var values = new JsonObject();
            foreach (var field in body["customFields"]?.AsArray() ?? [])
            {
                values[field!["categoryFieldId"]!.ToString()] = field["value"]?.DeepClone();
            }
            body["customFieldValues"] = values;
        }

        public static IReadOnlyList<ClaudeTool> All { get; } =
        [
            // ---- the business
            new("get_business", "Business and branch", View, "GET", "api/account/me", "The business, its branches, the branch the figures are for, and the VAT rate.") { Withhold = ["pages", "photoUrl", "welcomeBackground", "welcomePhotoUrl", "isPlatformAdmin", "databaseBackupsEnabled"] },
            new("get_dashboard", "Dashboard", View, "GET", "api/dashboard",
                "Overview: sales today, this month and last month, targets, the last 30 days' sales per day, how many items sold out or are running low with the ten most urgent (list_low_stock has all), and expired or soon expiring batches.") { UsesTimeZone = true },
            new("get_notifications", "What is waiting", View, "GET", "api/notifications",
                "What the bell in Mercurius lists: stock changes, stock counts and purchase orders waiting for approval, a Loyverse sync that fails, how many items are running low."),

            // ---- sales and trends
            new("get_sales_summary", "Sales summary", View, "GET", "api/dashboard/day",
                "Net sales, profit and receipts for one day, week, month or year at the current branch, compared with the period before, plus the items sold. "
                + "'hourly' holds the net sales per part of the period, named by 'bucketLabels' (hours of a day, weekdays, days of a month, months of a year): use it for trends.",
                Text("date", "Any day in the period, yyyy-MM-dd. Default today."),
                new ToolArg("period", "string", "Default day.") { Choices = ["day", "week", "month", "year"] }) { UsesTimeZone = true, LongList = "items" },
            new("get_top_items", "Sales by item", View, "GET", "api/reports/top-items",
                "Every item sold between two dates, all branches: quantity, sales, refunds, net sales, cost, profit and current stock. Sort by netSales, netQuantity, profit or salesCount.",
                From, To) { UsesTimeZone = true, LongList = "rows" },
            new("get_item_sales", "One item's sales", View, "GET", "api/reports/item-sales", "Each sale of one item between two dates.",
                Id("productId", "Product id, from search_products."), From, To) { UsesTimeZone = true, LongList = "lines" },
            new("search_invoices", "Search sales", View, "GET", "api/invoice-list", "Sales receipts, newest first. Search matches the number, customer, item name or SKU.",
                Search, Text("from", "First day, yyyy-MM-dd."), Text("to", "Last day, yyyy-MM-dd."), Page, PageSize) { UsesTimeZone = true },
            new("get_invoice", "One sale", View, "GET", "api/invoice-list/{id}", "One sale with its items, refunds, and the refund reasons that can be used.", Id("id", "Invoice id.")),
            new("list_refunds", "Refunds", View, "GET", "api/invoice-list/refunds", "Refunds made, newest first.", Search, Page, PageSize),

            // ---- products and stock
            new("search_products", "Search products", View, "GET", "api/products", "Products with stock, cost, price and usual supplier. Search matches name, generic name (every brand of it), SKU, barcode or category.",
                Search, Id("categoryId", "Only this category.", false), Id("supplierId", "Only items usually bought from this supplier. 0: items without one.", false), YesNo("lowStock", "Only active items at or below their low-stock level."),
                new ToolArg("sort", "string", "Default name.") { Choices = ["name", "code", "cost", "price", "stock", "status"] }, Descending, Page, PageSize),
            new("get_product", "One product", View, "GET", "api/products/{id}", "Every detail of one product.", Id("id", "Product id.")),
            new("get_product_history", "Product history", View, "GET", "api/products/{id}/history",
                "What happened to one product: sales, refunds, adjustments, deliveries, orders and edits, newest first.",
                Id("id", "Product id."), Text("kinds", "Comma-separated: sale, refund, adjustment, received, po, batch, edit. Default all."),
                Text("from", "First day, yyyy-MM-dd."), Text("to", "Last day, yyyy-MM-dd."), Whole("skip", "Events to skip."), Whole("take", "Events to return, default 50.")) { UsesTimeZone = true },
            new("get_product_batches", "Product batches", View, "GET", "api/medicine-batches", "A product's batches with expiry, cost, price and units left.", Id("productId", "Product id.")),
            new("list_categories", "Product categories", View, "GET", "api/products/categories", "Product categories, their ids, and the supplier their items usually come from."),
            new("create_product", "Add product", Change, "POST", "api/products", "Adds a product, with no stock. Without an SKU it gets a temporary one. Search first so it isn't added twice.",
                [.. ProductFields.Select(f => f.Name == "name" ? f with { Required = true } : f)]),
            new("update_product", "Edit product", Change, "PUT", "api/products/{id}", "Changes a product's details or prices. Only the fields given change. Stock isn't changed here: use adjust_stock.",
                ProductEdit) { EditsFrom = "api/products/{id}", Prepare = ProductBody },
            new("update_products", "Edit several products", Change, "PUT", "api/products/{id}", "The same as update_product for up to 50 products, such as a price change. Says which succeeded.",
                List("items", "One entry per product.", ProductEdit)) { EditsFrom = "api/products/{id}", Prepare = ProductBody, Batch = true },
            new("create_category", "Add category", Change, "POST", "api/product-categories", "Adds a product category.",
                Text("name", "Name.", true), Text("description", "Description."), Id("supplierId", "Where its items are usually bought.", false)),
            new("update_category", "Edit category", Change, "PUT", "api/product-categories/{id}", "Renames or deactivates a category, or sets the usual supplier of its items.",
                Id("id", "Category id."), Text("name", "Name."), Text("description", "Description."), Id("supplierId", "Where its items are usually bought. 0: nowhere in particular.", false),
                YesNo("isActive", "Active.")) { EditsFrom = "api/product-categories" },
            new("list_adjustments", "Stock adjustments", View, "GET", "api/adjustments", "Stock added or written off outside sales, newest first.", Search, Page, PageSize),
            new("list_adjustment_reasons", "Adjustment reasons", View, "GET", "api/adjustments/reasons", "Reasons for adjust_stock. isInbound true adds stock, false removes it."),
            new("adjust_stock", "Adjust stock", Risky, "POST", "api/adjustments", "Adds or removes stock of one product. The reason decides which.",
                Id("productId", "Product id."), Id("reasonId", "Reason id, from list_adjustment_reasons."), Number("quantity", "Units to add or remove, above 0.", true), Note),
            new("list_stock_changes", "Stock changes to approve", View, "GET", "api/stock-changes",
                "Stock changes staff asked for. The stock only moves once one is approved. 'difference' is what it adds (or takes off, below 0).",
                YesNo("waiting", "True (default): waiting for approval. False: already decided."), Page, PageSize),
            new("approve_stock_change", "Approve stock change", Risky, "POST", "api/stock-changes/{id}/approve", "Approves one: its difference is applied to the stock.",
                Id("id", "Stock change id, from list_stock_changes.")),
            new("decline_stock_change", "Decline stock change", Change, "POST", "api/stock-changes/{id}/decline", "Declines one: the stock stays as it is.",
                Id("id", "Stock change id, from list_stock_changes."), Text("note", "Why. Whoever asked sees it.")),
            new("add_batch", "Add batch", Risky, "POST", "api/medicine-batches", "Adds a batch of stock received outside a shipment. Raises the product's stock.",
                Id("productId", "Product id."), Text("batchNumber", "Batch number.", true), Text("expiryDate", "yyyy-MM-dd.", true),
                Number("unitCost", "Cost per unit.", true), Number("unitSalePrice", "Price per unit.", true), Number("initialQuantity", "Units received.", true)),
            new("get_stock_count", "Monthly stock count", View, "GET", "api/stock-count", "A month's stock count: status, what was counted and the differences.",
                Text("period", "Month, yyyy-MM.", true), Search, new ToolArg("filter", "string", "Which items. Default uncounted.") { Choices = ["uncounted", "counted", "mismatch", "all"] }, Page, PageSize),
            new("approve_stock_count", "Approve stock count", Risky, "POST", "api/stock-count/{period}/approve", "Approves a submitted count: every difference becomes a stock adjustment.",
                Text("period", "Month, yyyy-MM.", true), Note),
            new("return_stock_count", "Send stock count back", Change, "POST", "api/stock-count/{period}/return", "Sends a submitted count back to be corrected.",
                Text("period", "Month, yyyy-MM.", true), Note),

            // ---- buying
            new("get_supplier_prices", "Supplier prices", View, "GET", "api/reports/supplier-prices", "What each supplier last charged for each item, to decide where to order.",
                Whole("months", "How far back to look. 0 is all time, default 12.")) { LongList = "rows" },
            new("list_suppliers", "Suppliers", View, "GET", "api/suppliers", "Suppliers, their ids, and how many active items usually come from each.", Search, Page, PageSize),
            new("create_supplier", "Add supplier", Change, "POST", "api/suppliers", "Adds a supplier.", Text("name", "Name.", true)),
            new("update_supplier", "Edit supplier", Change, "PUT", "api/suppliers/{id}", "Renames or deactivates a supplier.",
                Id("id", "Supplier id."), Text("name", "Name.", true), YesNo("isActive", "Active.", true)),
            new("list_low_stock", "Items running low", View, "GET", "api/purchase-orders/low-stock",
                "What to order: items that sold out in the last months (soldOutUtc says when), then those that sell and are at their low stock warning or will run out within a week. With stock, that warning, units sold in the last 30 days (sold out: the 30 days up to its last sale), units already on order, cost, and the usual supplier. "
                + "The brands of one generic are one entry with their stock and sales together: productId is the brand that sells best, brands lists all of them with what each cost last. "
                + "To order enough for a number of days: sold / 30 x days + warning - stock (0 if below 0) - onOrder, rounded up, at least 1.",
                Whole("soldOutMonths", "How many months back an item may have sold out, 1 to 12, default 3.")),
            new("list_purchase_orders", "Purchase orders", View, "GET", "api/purchase-orders", "Purchase orders and their status.") { LongList = "items" },
            new("get_purchase_order", "One purchase order", View, "GET", "api/purchase-orders/{id}", "One purchase order with its items.", Id("id", "Order id.")),
            new("create_purchase_order", "New purchase order", Change, "POST", "api/purchase-orders", "Creates a purchase order. A draft unless draft is false, which sends it for approval.",
                Id("supplierId", "Supplier id."), YesNo("draft", "Default true."), Text("notes", "Notes."), OrderLines) { Prepare = Default("draft", true) },
            new("update_purchase_order", "Edit purchase order", Change, "PUT", "api/purchase-orders/{id}",
                "Changes a draft or an order waiting for approval. The lines given replace all its lines, so read the order first.",
                Id("id", "Order id."), Id("supplierId", "Supplier id."), YesNo("draft", "True keeps it a draft; false sends it for approval.", true), Text("notes", "Notes; left out, they're cleared."), OrderLines),
            new("discard_draft_order", "Discard draft order", Risky, "DELETE", "api/purchase-orders/{id}", "Discards a draft purchase order.", Id("id", "Order id.")),
            new("approve_purchase_order", "Approve purchase order", Risky, "POST", "api/purchase-orders/{id}/approve", "Approves an order waiting for approval.", Id("id", "Order id.")),
            new("mark_purchase_order_sent", "Mark order sent", Change, "POST", "api/purchase-orders/{id}/mark-sent", "Records that an approved order was sent to the supplier. Sends nothing itself.", Id("id", "Order id.")),
            new("list_shipments", "Deliveries", View, "GET", "api/shipments", "Deliveries recorded.") { LongList = "items" },
            new("get_shipment", "One delivery", View, "GET", "api/shipments/{id}", "One delivery with the items that arrived: quantity, cost, sale price, batch and expiry.",
                Id("id", "Shipment id, from list_shipments.")),
            new("receive_shipment", "Receive delivery", Risky, "POST", "api/shipments",
                "Records a delivery that arrived. Adds its items to stock as new batches. Not for a shop that uses Loyverse, where the next sync takes that stock off again: see record_added_stock.",
                Id("supplierId", "Supplier id."), Id("purchaseOrderId", "The order it's for, if any.", false), Text("arrivalDate", "yyyy-MM-dd. Default today."),
                Text("trackingNumber", "Receipt or tracking number."), Text("notes", "Notes."),
                List("items", "What arrived.", Id("productId", "Product id."), Number("quantity", "Units.", true), Number("unitCost", "Cost per unit.", true),
                    Number("unitSalePrice", "Selling price per unit.", true), Text("batchNumber", "Batch number."), Text("expiryDate", "yyyy-MM-dd.")))
                { Prepare = body => { NewSyncId(body); body["statusId"] = 2; body["arrivalDate"] ??= DateTime.UtcNow.ToString("O"); } },
            new("list_added_stock", "Stock added in Loyverse", View, "GET", "api/added-stock",
                "Stock that staff added in Loyverse and that isn't recorded as a delivery here yet, with when it was added, the item's usual supplier and what it costs now.",
                YesNo("notDeliveries", "True: what was marked as not being a delivery.")) { LongList = "items", UsesTimeZone = true },
            new("record_added_stock", "Record Loyverse delivery", Risky, "POST", "api/added-stock/delivery",
                "Records stock from list_added_stock as the delivery it was: a shipment, with a purchase order if it had none. The stock itself doesn't change.",
                Id("supplierId", "Supplier id."), Id("purchaseOrderId", "The order it's for, if there is one: approved or sent, and not received yet.", false), Text("deliveredOn", "yyyy-MM-dd.", true),
                Text("receiptNumber", "The receipt's number."),
                List("items", "What was delivered.", Id("addedStockId", "id from list_added_stock."), Number("quantity", "Units delivered.", true), Number("unitCost", "Cost per unit. Default: what the item costs now.")))
                { Prepare = NewSyncId, UsesTimeZone = true },

            // ---- customers and wholesale
            new("list_customers", "Customers", View, "GET", "api/customers", "Customers with contact details.", Search, Page, PageSize) { Withhold = CustomerPrivate },
            new("get_customer", "One customer", View, "GET", "api/customers/{id}", "One customer. Health and tax details are left out.", Id("id", "Customer id.")) { Withhold = CustomerPrivate },
            new("create_customer", "Add customer", Change, "POST", "api/customers", "Adds a customer.",
                [.. CustomerFields.Select(f => f.Name is "firstName" or "lastName" ? f with { Required = true } : f)]) { Withhold = CustomerPrivate },
            new("update_customer", "Edit customer", Change, "PUT", "api/customers/{id}", "Changes a customer. Only the fields given change.",
                [Id("id", "Customer id."), .. CustomerFields, YesNo("isActive", "Active.")]) { EditsFrom = "api/customers/{id}", Withhold = CustomerPrivate },
            new("list_wholesale_orders", "Wholesale orders", View, "GET", "api/wholesale", "Wholesale orders with what is paid and owed.", Search, Page, PageSize),
            new("get_wholesale_order", "One wholesale order", View, "GET", "api/wholesale/{id}", "One wholesale order.", Id("id", "Order id.")),
            new("create_wholesale_order", "New wholesale order", Risky, "POST", "api/wholesale", "Records a wholesale sale. Takes the items out of stock, at their wholesale prices.",
                Id("customerId", "Customer id."), Text("dueDate", "yyyy-MM-dd."), Number("amountPaid", "Paid now. Default 0."), Text("notes", "Notes."),
                List("lines", "What was sold.", Id("productId", "Product id."), Number("quantity", "Units.", true))) { Prepare = NewSyncId },
            new("record_wholesale_payment", "Record wholesale payment", Risky, "POST", "api/wholesale/{id}/payments", "Records money received for a wholesale order. Moves no money itself.",
                Id("id", "Order id."), Number("amount", "Pesos received.", true)),

            // ---- money already taken
            new("refund_sale_item", "Refund an item", Risky, "POST", "api/invoice-list/refund",
                "Records a refund of one item of a sale. Can't be undone. The customer's money is given back by staff, and Loyverse isn't told.",
                Id("invoiceItemId", "invoiceItemId from get_invoice."), Number("quantity", "Units.", true), Id("refundReasonId", "Reason id from get_invoice."),
                YesNo("restock", "Put the units back on the shelf.", true), Text("notes", "Notes.")),
            new("get_cash", "Cash drawer and GCash", View, "GET", "api/gcash", "What the cash drawer and GCash should hold on a day, and what moved.", Text("date", "yyyy-MM-dd. Default today.")) { UsesTimeZone = true },
            new("list_bank_deposits", "Bank deposits", View, "GET", "api/gcash/deposits", "Bank deposits recorded in a month.", Text("month", "Any day in the month, yyyy-MM-dd.")) { UsesTimeZone = true },
            new("record_cash_entry", "Record cash entry", Risky, "POST", "api/gcash/entries",
                "Writes down money counted in, taken from or added to the drawer or GCash. Moves no money itself. Check sets the balance; Count only records the difference.",
                new ToolArg("account", "string", "Which one.", true) { Choices = ["Drawer", "GCash"] },
                new ToolArg("kind", "string", "What happened.", true) { Choices = ["Count", "Check", "BankDeposit", "Withdrawal", "TakenOut", "TopUp"] },
                Number("amount", "Pesos.", true), YesNo("fromOther", "A top-up paid for from the other account."), Text("note", "Who or what for. Needed for Withdrawal, TakenOut and TopUp.")) { Prepare = NewSyncId },

            // ---- setup
            new("list_discounts", "Discounts", View, "GET", "api/discounts", "Discounts that can be given on a sale."),
            new("create_discount", "Add discount", Change, "POST", "api/discounts", "Adds a discount.",
                Text("name", "Name.", true), YesNo("isPercentage", "True: value is a percentage. False: pesos off.", true), Number("value", "Percentage or pesos.", true)),
            new("update_discount", "Edit discount", Change, "PUT", "api/discounts/{id}", "Changes or switches off a discount.",
                Id("id", "Discount id."), Text("name", "Name."), YesNo("isPercentage", "Percentage or pesos."), Number("value", "Percentage or pesos."), YesNo("isActive", "Active.")) { EditsFrom = "api/discounts" },
            new("list_branches", "Branches", View, "GET", "api/locations", "Branches with contact details and sales targets."),
            new("update_branch", "Edit branch", Change, "PUT", "api/locations/{id}", "Changes a branch's details or sales targets. Only the fields given change.",
                [Id("id", "Branch id."), .. LocationFields]) { EditsFrom = "api/locations" },
            new("start_loyverse_sync", "Sync from Loyverse", Change, "POST", "api/admin/loyverse/sync", "Brings the latest products, stock and sales from Loyverse. Runs in the background.",
                YesNo("updateStock", "Default true."), YesNo("importSales", "Default true.")) { UsesTimeZone = true },
            new("get_loyverse_sync", "Loyverse sync status", View, "GET", "api/admin/loyverse/status", "How the running or last Loyverse sync went."),
            new("get_loyverse_settings", "Last Loyverse sync", View, "GET", "api/admin/loyverse/settings", "When Loyverse was last synced, so you know how fresh the figures are."),
        ];
    }
}
