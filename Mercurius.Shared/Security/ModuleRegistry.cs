using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mercurius.Common
{
    // Every permission ("page") a role can be granted. Lives in Mercurius.Shared — but keeps its
    // original Mercurius.Common namespace, so no reference changed — because the Blazor client
    // needs the same names to decide what to show; the server's policies are built from them.
    public class ModuleRegistry
    {
        public static IReadOnlyList<string> Modules { get; } = new[]
        {
            ModuleRegistry.Pages.HOME_PAGE,
                    ModuleRegistry.Pages.PRODUCTS_INDEX,
                    ModuleRegistry.Pages.PRODUCTS_CREATE,
                    ModuleRegistry.Pages.PRODUCTS_EDIT,
                    ModuleRegistry.Pages.PRODUCTS_EDIT_DETAILS,
                    ModuleRegistry.Pages.PRODUCTS_EDIT_PRICE,
                    ModuleRegistry.Pages.PRODUCTS_SAVE_BARCODE,
                    ModuleRegistry.Pages.PRODUCTS_DELETE,
                    ModuleRegistry.Pages.PRODUCTS_CREATE_SHOW_COST,

                    ModuleRegistry.Pages.PRODUCTS_CREATE_SHOW_MARKUP,
                    ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST,
                    ModuleRegistry.Pages.PRODUCT_HISTORY,
                    ModuleRegistry.Pages.PRODUCT_HISTORY_PRINT,
                    ModuleRegistry.Pages.SHIPMENT_CREATE,


                    ModuleRegistry.Pages.SHIPMENT_LIST,
                    ModuleRegistry.Pages.SHIPMENT_EDIT,
                    ModuleRegistry.Pages.SHIPMENT_VIEW,
                    ModuleRegistry.Pages.SHIPMENT_VIEW_COSTPRICE,
                    ModuleRegistry.Pages.SHIPMENT_VIEW_SALESPRICE,
                    ModuleRegistry.Pages.NEWSALE_CREATE,
                    ModuleRegistry.Pages.NEWSALE_VIEW_COSTPRICE,
                    ModuleRegistry.Pages.INVOICE_INDEX,
                    ModuleRegistry.Pages.INVOICE_VIEW,
                    ModuleRegistry.Pages.INVOICE_VIEW_SHOWCOST,
                    ModuleRegistry.Pages.INVOICE_UPDATE_PAYMENT,

                    ModuleRegistry.Pages.ADJUSTMENTS_CREATE,
                    ModuleRegistry.Pages.ADJUSTMENTS_DELETE,
                    ModuleRegistry.Pages.ADJUSTMENTS_VIEW,
                    ModuleRegistry.Pages.ADJUSTMENTS_EDIT,
                    ModuleRegistry.Pages.ADJUSTMENTS_INDEX,
                    ModuleRegistry.Pages.ADJUSTMENTS_REQUEST,
                    ModuleRegistry.Pages.ADJUSTMENTS_APPROVE,
                    ModuleRegistry.Pages.STOCK_COUNT,
                    ModuleRegistry.Pages.STOCK_COUNT_APPROVE,
                    ModuleRegistry.Pages.GCASH,
                    ModuleRegistry.Pages.GCASH_MANAGE,
                    ModuleRegistry.Pages.GCASH_SET_BALANCE,
                    ModuleRegistry.Pages.GCASH_OWNER_MONEY,
                    ModuleRegistry.Pages.DRAWER_WITHDRAW,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD,
                    ModuleRegistry.Pages.CUSTOMER_ADD,
                    ModuleRegistry.Pages.CUSTOMER_DELETE,
                    ModuleRegistry.Pages.CUSTOMER_EDIT,
                    ModuleRegistry.Pages.CUSTOMER_LIST,
                    ModuleRegistry.Pages.CUSTOMER_VIEW,
                    ModuleRegistry.Pages.REPORT_INVENTORY,
                    ModuleRegistry.Pages.REPORT_INVENTORY_PRINT,

                    ModuleRegistry.Pages.REPORT_SALES,
                    ModuleRegistry.Pages.REPORT_SALES_PRINT,
                                        ModuleRegistry.Pages.REPORT_SHIPMENT,
                    ModuleRegistry.Pages.REPORT_SHIPMENT_PRINT,
                    ModuleRegistry.Pages.REPORT_REFUND,
                    ModuleRegistry.Pages.REPORT_REFUND_PRINT,
                                        ModuleRegistry.Pages.REPORT_ADJUSTMENTS,
                    ModuleRegistry.Pages.REPORT_ADJUSTMENTS_PRINT,
                    ModuleRegistry.Pages.REPORT_SUPPLIER_PRICES,

                    ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlySalesWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyNewCustomers,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_MonthlyTargetWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_ShortcutWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_StockWarningWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_DailySalesWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_PreviousMonthSalesWidget,
                    ModuleRegistry.Pages.CLIENT_DASHBOARD_ItemsSoldTodayWidget,
                    ModuleRegistry.Pages.CONFIG_PRODUCT_CATEGORIES,
                    ModuleRegistry.Pages.CONFIG_LOCATIONS,
                    ModuleRegistry.Pages.CONFIG_SUPPLIERS,
                    ModuleRegistry.Pages.CONFIG_ADJUSTMENT_REASONS,
                    ModuleRegistry.Pages.CONFIG_REFUND_REASONS,
                    ModuleRegistry.Pages.CONFIG_DISCOUNTS,
                    ModuleRegistry.Pages.CONFIG_TAX,
                    ModuleRegistry.Pages.CONFIG_LOYVERSE_SYNC,
                    ModuleRegistry.Pages.CONFIG_RECEIPT_READER,
                    ModuleRegistry.Pages.CONFIG_RECEIPT_NAMES,
                    ModuleRegistry.Pages.CONFIG_APPEARANCE,
                    ModuleRegistry.Pages.CONFIG_API_KEYS,
                    ModuleRegistry.Pages.REFUND_CREATE,
                    ModuleRegistry.Pages.CONFIG_CATEGORY_FIELDS,
                    ModuleRegistry.Pages.CONFIG_DATABASE_BACKUPS,
                    ModuleRegistry.Pages.PURCHASE_ORDERS_LIST,
                    ModuleRegistry.Pages.PURCHASE_ORDERS_CREATE,
                    ModuleRegistry.Pages.PURCHASE_ORDERS_EDIT,
                    ModuleRegistry.Pages.PURCHASE_ORDERS_APPROVE,
                    ModuleRegistry.Pages.PURCHASE_ORDERS_ADD_ITEM,
                    ModuleRegistry.Pages.ADMIN_ROLES_MANAGEMENT,
                    ModuleRegistry.Pages.ADMIN_USERS_MANAGEMENT,
                    ModuleRegistry.Pages.ADMIN_SERVER_LOGS,
                    ModuleRegistry.Pages.ADMIN_AUDIT_TRAIL,
                    ModuleRegistry.Pages.WHOLESALE_INDEX,
                    ModuleRegistry.Pages.WHOLESALE_DELETE,
                    ModuleRegistry.Pages.WHOLESALE_VIEW,
                    ModuleRegistry.Pages.WHOLESALE_CREATE,
            ModuleRegistry.Pages.WHOLESALE_RECORD_PAYMENT
        };

        // Permissions that reach the whole server rather than one tenant's data (the full
        // SQLite snapshot, the server-wide log files). They are held only by the seeded Database Administrator role, never
        // by Administrator, and only a platform admin can grant that role or these permissions.
        public const string DatabaseAdministratorRole = "Database Administrator";

        // Each tenant's full-access role. Startup re-grants it every non-database permission.
        public const string AdministratorRole = "Administrator";

        // Created for every tenant and looked up by name at startup, so these can't be renamed.
        public static IReadOnlyList<string> FixedRoles { get; } = new[] { AdministratorRole, "Manager", "User" };

        public static IReadOnlyList<string> DatabaseModules { get; } = new[]
        {
            ModuleRegistry.Pages.CONFIG_DATABASE_BACKUPS,
            ModuleRegistry.Pages.ADMIN_SERVER_LOGS
        };

        public static class Pages
        {
            public const string HOME_PAGE = "Dashboard Page";
            public const string PRODUCTS_INDEX = "Product List Page";
            public const string PRODUCTS_INDEX_SHOW_COST = "Product List Page - Show Cost Price";
            public const string PRODUCTS_CREATE = "Product Create Page";
            public const string PRODUCTS_CREATE_SHOW_COST = "Product Create Page - Show Cost Price";

            public const string PRODUCTS_CREATE_SHOW_MARKUP = "Product Create Page - Show Markup";
            // The whole product, its cost, batches and whether it is sold included. The three below are parts of it, for staff.
            public const string PRODUCTS_EDIT = "Product Edit Page";
            public const string PRODUCTS_EDIT_DETAILS = "Product Edit - Details";
            public const string PRODUCTS_EDIT_PRICE = "Product Edit - Sale Price";
            // A scanned barcode, onto an item that has none. PRODUCTS_EDIT_DETAILS can also replace one.
            public const string PRODUCTS_SAVE_BARCODE = "Product Edit - Save Barcode";
            public const string PRODUCTS_DELETE = "Product Delete";
            public const string PRODUCT_HISTORY = "Product History";
            public const string PRODUCT_HISTORY_PRINT = "Product History - Print";

            public const string SHIPMENT_CREATE = "Shipment Add New";
            public const string SHIPMENT_LIST = "Shipment List";
            public const string SHIPMENT_VIEW = "Shipment View";
            public const string SHIPMENT_EDIT = "Shipment Edit";
            public const string SHIPMENT_VIEW_COSTPRICE = "Shipment - View Cost Price Columns";
            public const string SHIPMENT_VIEW_SALESPRICE = "Shipment - View Sales Price Columns";
            public const string NEWSALE_CREATE = "Create New Sale";
            public const string NEWSALE_VIEW_COSTPRICE = "New Sale - View Cost Price Columns";
            public const string INVOICE_INDEX = "Invoice List";
            public const string INVOICE_VIEW = "Invoice View";
            public const string INVOICE_VIEW_SHOWCOST = "Invoice View - Show Cost";
            public const string INVOICE_UPDATE_PAYMENT = "Invoice View - Update Payment";
            public const string ADJUSTMENTS_CREATE = "Adjustments Create Page";
            public const string ADJUSTMENTS_INDEX = "Adjustments Index Page";
            public const string ADJUSTMENTS_DELETE = "Adjustments Delete";
            public const string ADJUSTMENTS_VIEW = "Adjustments View Page";
            public const string ADJUSTMENTS_EDIT = "Adjustments Edit Page";
            // "Adjust stock" on a product's page: stock changes only once someone with ADJUSTMENTS_APPROVE approves it.
            // ADJUSTMENTS_CREATE changes stock at once.
            public const string ADJUSTMENTS_REQUEST = "Adjustments Request";
            public const string ADJUSTMENTS_APPROVE = "Adjustments Approve";
            // Monthly stock count: enter what is on the shelf, save a draft, submit for approval.
            public const string STOCK_COUNT = "Monthly Stock Count";
            // Approve a submitted count (its differences become adjustments) or send it back.
            public const string STOCK_COUNT_APPROVE = "Monthly Stock Count - Approve";
            public const string GCASH = "GCash";
            // The fee table, and cancelling entries.
            public const string GCASH_MANAGE = "GCash - Manage";
            // The amount tracking starts or carries on from, for the wallet and the drawer. Without it a count is only recorded.
            public const string GCASH_SET_BALANCE = "GCash - Set starting amount";
            // Money out of GCash, and top-ups of GCash or the drawer. Includes DRAWER_WITHDRAW.
            public const string GCASH_OWNER_MONEY = "GCash - Withdrawals and top-ups";
            public const string DRAWER_WITHDRAW = "Cash Drawer - Withdrawals";
            public const string CLIENT_DASHBOARD = "Client App Dashboard";

            public const string CUSTOMER_LIST = "Customer List";
            public const string CUSTOMER_ADD = "Customer Add";
            public const string CUSTOMER_EDIT = "Customer Edit";
            public const string CUSTOMER_DELETE = "Customer Delete";
            public const string CUSTOMER_VIEW = "Customer View";

            public const string REPORT_INVENTORY = "Report - Inventory";
            public const string REPORT_INVENTORY_PRINT = "Report - Inventory - Print";

            public const string REPORT_SALES = "Report - Sales";
            public const string REPORT_SALES_PRINT = "Report - Sales - Print";
            public const string REPORT_SHIPMENT = "Report - Shipment";
            public const string REPORT_SHIPMENT_PRINT = "Report - Shipment - Print";


            public const string REPORT_REFUND = "Report - Refund";
            public const string REPORT_REFUND_PRINT = "Report - Refund - Print";

            public const string REPORT_ADJUSTMENTS = "Report - Adjustments";
            public const string REPORT_ADJUSTMENTS_PRINT = "Report - Adjustments - Print";

            // Side-by-side unit costs per supplier (from received shipments and PO quotes), to decide where to order.
            public const string REPORT_SUPPLIER_PRICES = "Report - Supplier Price Comparison";

            public const string CLIENT_DASHBOARD_MonthlySalesWidget = "Dashboard Widget - Monthly Sales";
            public const string CLIENT_DASHBOARD_MonthlyNewCustomers = "Dashboard Widget - Monthly New Customers";
            public const string CLIENT_DASHBOARD_MonthlyTargetWidget = "Dashboard Widget - Monthly Target";

            public const string CLIENT_DASHBOARD_ShortcutWidget = "Dashboard Widget -Shortcut Links";
            public const string CLIENT_DASHBOARD_StockWarningWidget = "Dashboard Widget - Stock Warning";
            public const string CLIENT_DASHBOARD_DailySalesWidget = "Dashboard Widget - Daily Sales";
            public const string CLIENT_DASHBOARD_PreviousMonthSalesWidget = "Dashboard Widget - Previous Month Sales";
            public const string CLIENT_DASHBOARD_ItemsSoldTodayWidget = "Dashboard Widget - Items Sold Today";
            public const string CONFIG_PRODUCT_CATEGORIES = "Configuration - Product Categories";
            public const string CONFIG_LOCATIONS = "Configuration - Locations";
            public const string CONFIG_SUPPLIERS = "Configuration - Suppliers";
            public const string CONFIG_ADJUSTMENT_REASONS = "Configuration - Adjustment Reasons";
            public const string CONFIG_REFUND_REASONS = "Configuration - Refund Reasons";
            public const string CONFIG_DISCOUNTS = "Configuration - Discounts";
            public const string CONFIG_TAX = "Configuration - Tax";
            public const string CONFIG_LOYVERSE_SYNC = "Configuration - Loyverse Sync";
            public const string CONFIG_RECEIPT_READER = "Configuration - Receipt Reader";
            public const string CONFIG_APPEARANCE = "Configuration - Appearance";
            public const string CONFIG_RECEIPT_NAMES = "Configuration - Receipt Names";
            // API keys that connect Claude to this business. A key acts as the person who made it.
            public const string CONFIG_API_KEYS = "Configuration - Claude Connection";
            public const string REFUND_CREATE = "Refund Create";
            public const string CONFIG_CATEGORY_FIELDS = "Configuration - Category Custom Fields";
            public const string CONFIG_DATABASE_BACKUPS = "Configuration - Database Backups";
            public const string PURCHASE_ORDERS_LIST = "Purchase Order List";
            public const string PURCHASE_ORDERS_CREATE = "Purchase Order Create";
            public const string PURCHASE_ORDERS_EDIT = "Purchase Order Edit";
            public const string PURCHASE_ORDERS_APPROVE = "Purchase Order Approve";
            // A new item by name only, from an order. PRODUCTS_CREATE also allows it, with every detail.
            public const string PURCHASE_ORDERS_ADD_ITEM = "Purchase Order Add New Item";
            public const string ADMIN_USERS_MANAGEMENT = "ADMIN - User management";
            public const string ADMIN_ROLES_MANAGEMENT = "ADMIN - Roles management";
            public const string ADMIN_SERVER_LOGS = "ADMIN - Server Logs";
            public const string ADMIN_AUDIT_TRAIL = "ADMIN - Audit Trail";

            public const string WHOLESALE_INDEX = "Whole Sale List Page";
            public const string WHOLESALE_DELETE = "Whole Sale Delete";
            public const string WHOLESALE_VIEW = "Whole Sale View";
            public const string WHOLESALE_CREATE = "Whole Sale Create";
            public const string WHOLESALE_RECORD_PAYMENT = "Whole Sale Record Payment";
        }
    }
}
