# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## No raw-SQL console

The `/data-query` page and `POST api/admin/data-query` (raw SQL against the live database) were removed
in 2026-12 at DM's request, with the `ADMIN - Data Query` permission. Old links redirect to `/settings`.
Don't bring a raw-SQL endpoint back: fix live data through the app's own screens/APIs, or a reviewed
migration. The `DataQuery*` audit action names stay so old audit rows still display.

## Do not touch live database data

The live site runs on a remote SQL Server (site4now.net shared hosting) whose connection string is only on that server (`appsettings.Production.json`, not in git). Do not run anything that inserts, updates, deletes, or drops data/schema against it (including "just testing" seed/cleanup scripts, ad-hoc `SqlConnection`/`sqlcmd` commands, or destructive EF Core operations) without the user explicitly asking for that specific action first. Read-only queries against it are fine.

**Localhost uses the local SQL Server** (database `MercuriusLocalDev`, `appsettings.Development.json`). `LocalDatabaseGuard` stops a Development run whose connection string names another machine; `AllowRemoteDatabaseInDevelopment=true` is the only way round it. Don't loosen it.

## Commands

There is no `.sln` file — build/run projects individually; MSBuild resolves `ProjectReference`s automatically.

```
# Build the web app (also builds Mercurius.Common and Mercurius.Repo transitively)
cd Mercurius && dotnet build

# Run it (serves http://localhost:5094 in the Development environment)
cd Mercurius && dotnet run --no-build

# Run the full test suite
cd Mercurius.Tests && dotnet test

# Run a single test
cd Mercurius.Tests && dotnet test --filter "FullyQualifiedName~EfRepositoryTests.AddAsync_ShouldInsertProduct"

# Run the browser-driven end-to-end tests (see "End-to-end tests" below) — requires
# Mercurius to already be built once
cd Mercurius && dotnet build
cd Mercurius.E2ETests && dotnet test
```

All four projects target `net9.0` with `TreatWarningsAsErrors=true` — a nullable-reference warning fails the build, not just `dotnet build` locally.

If a `dotnet run` process is left running, a subsequent `dotnet build` will fail with `MSB3027`/file-lock errors on `Mercurius.Common.dll`/`Mercurius.Repo.dll`; stop the running `Mercurius` process first.

## Architecture

**Projects**: `Mercurius` (ASP.NET Core host, entry point: the `/api` controllers, the sign-in/error pages in `Components/`, and prerendering for the Blazor client), `Mercurius.Client` (the web UI, Blazor WebAssembly + MudBlazor, served from the site root), `Mercurius.Shared` (DTOs shared by server and client, plus `ModuleRegistry`), `Mercurius.Repo` (EF Core persistence + domain models), `Mercurius.Common` (server-side constants: `StatusCollection`, `LocationSettingKeys`), `Mercurius.Tests` (xUnit).

### Persistence is provider-switchable

`Program.cs` reads `DatabaseProvider` from configuration (`"Sqlite"` default, or `"SqlServer"`) and configures `MercuriusDbContext` (in `Mercurius.Repo/Repositories/`) accordingly. `MercuriusDbContext.OnModelCreating` does several things that apply regardless of provider and are easy to miss:

- Forces every `string` property without an explicit `[Required]` attribute to be nullable at the EF model level, overriding the convention that infers `NOT NULL` from C#'s non-nullable-reference-type annotation. This mirrors `SuppressImplicitRequiredAttributeForNonNullableReferenceTypes` in `Program.cs`'s `AddControllers` config — the two must stay in sync, since many models declare optional fields (`Description`, `Note`, etc.) as non-nullable `string` for convenience.
- Sets `DeleteBehavior.Restrict` on every foreign key, globally overriding EF's cascade-by-default convention for required relationships. SQL Server refuses to create a schema where two cascade paths converge on the same table (e.g. `InvoiceStatus` → `Invoice` → `InvoiceItem` and `InvoiceStatus` → `InvoiceItem` directly) — SQLite never enforced this, so the failure only surfaces against SQL Server.
- Gives every `decimal`/`decimal?` property explicit `HasPrecision(18, 4)` — SQL Server requires an explicit precision/scale or defaults silently; SQLite doesn't care.
- Mirrors the index list from the old LiteDB implementation (see `EnsureCoreIndexes`-style grouping by entity) directly as `HasIndex` calls.

### Schema changes go through EF Core Migrations (one history per provider)

`Database.Migrate()` runs at startup in `Program.cs` for whichever provider is active — this preserves existing data, unlike the `EnsureCreated()` approach used earlier in this project's history. The two providers' migrations aren't interchangeable (column type strings are baked in at generation time), so each has its own history: SQLite's lives in `Mercurius.Repo/Migrations/`, SQL Server's in the separate `Mercurius.Repo.Migrations.SqlServer` assembly, selected via `MigrationsAssembly(...)` in `Program.cs`. SQL Server used to call `EnsureCreated()` while it was dormant; it is now the live provider and has a real history (see `MULTITENANCY_ARCHITECTURE.md` §6.1).

To add a schema change: edit the model, then from `Mercurius/`, run:
```
dotnet-ef migrations add <Name> --context MercuriusDbContext --project "..\Mercurius.Repo\Mercurius.Repo.csproj" --startup-project "Mercurius.csproj" --output-dir Migrations
```
(`--context` is needed because the server's log has a small context of its own. Use the `dotnet-ef` executable directly, not `dotnet ef` — a stray user-level tool manifest at `C:\Users\<user>\.config\dotnet-tools.json` can make the local-manifest resolution fail with "Run dotnet tool restore" even though the global tool works fine.) Commit the generated migration; it applies automatically on next startup via `Migrate()`, both locally and on publish to the live site.

The live database was migrated onto this system by wiping its schema (via the Admin Data Query API) and letting `EnsureCreated()` rebuild it one last time, then manually inserting a row into `__EFMigrationsHistory` to mark the generated `InitialCreate` migration as already applied — this let migrations take over without redundantly recreating a schema that already matched. That was a one-time bootstrap; it should never need repeating.

### Mobile sync API (`Api/AuthController`, `Api/SyncController`)

`Product`, `Invoice`, and `InvoiceItem` each carry an additive `SyncId` (Guid) column — a stable
cross-device identity, independent of the server's int `Id`, for the offline-first `Mercurius.Mobile`
MAUI app being built alongside this repo. `Api/AuthController.Login` issues a JWT (a second auth
scheme registered alongside Identity's cookie scheme in `Program.cs`; `Jwt:Key`/`Issuer`/`Audience` in
config) — note it deliberately does not gate on `MercuriusUser.IsActive`, since that field isn't
enforced anywhere else in the app either (it's display-only), so checking it here would be an
inconsistent, surprise restriction. `Api/SyncController` (`[Authorize(AuthenticationSchemes =
JwtBearerDefaults.AuthenticationScheme)]`) exposes `GET .../pull?since=<utc timestamp>` and `POST
.../push` for `products` and `invoices`:

- **Products** fully support create-or-update via push (matched by `SyncId`) — the mobile app's
  Products page can add and edit products. On *update*, `CurrentStock` from the device is ignored
  (a device's copy can be stale; stock only moves via sales/adjustments/shipments); it's only
  accepted on create, as opening stock. `Barcode`: `null` in a push means "keep the server's"
  (older app builds), `""` means "cleared".
- **Invoices** are create-once/idempotent by `SyncId` — a synced sale is a completed financial
  record; re-pushing the same `SyncId` is a safe no-op rather than overwriting it. Edits to a
  submitted sale should go through a refund/void flow, not sync. `PushInvoices` and web checkout
  (`SalesApiController`) record every line through the same `SaleRecorder` (`Mercurius/Services/`):
  it picks the batch (`BatchPricingService.FindFulfillingBatchAsync`), takes the line's cost from
  that batch, decrements `MedicineBatch.RemainingQuantity`/`Product.CurrentStock`, writes a
  `ZeroStockSaleAuditLog` row when stock goes to zero or below, and refreshes the active price
  afterward. **Pricing rule for both tills:** a sale the customer has already paid keeps the price
  the till charged (a mobile push's `SalePrice`, a web offline sale's `CartLineRequest.UnitPrice`);
  a web sale charged online is priced by the server, and if the ticket showed a different unit
  price checkout returns 409 with the current prices and saves nothing, so the cashier re-quotes
  before charging. The device's `CostPrice` is ignored (cost is server bookkeeping). The payment
  method is stored in `Invoice.PaymentMethod` (`Cash`/`Card`); older tills only wrote it into
  `Notes` ("Paid by card"), which `PaymentMethods.Normalize` falls back to.
- **Permissions on push.** Mobile JWTs carry no `access.pages` claims, so `SyncController` reads the
  user's role permissions from the database (`UserPermissions`): invoice push needs
  `NEWSALE_CREATE`, product push needs `PRODUCTS_CREATE` (new) or `PRODUCTS_EDIT` (existing).
  A refusal is a per-item error, so the device keeps the record queued and shows the reason.
- Conflict resolution is last-write-wins using the **server's own clock**, never a client-supplied
  timestamp — `UpdatedDate`/`CreatedDate` are always stamped server-side on write acceptance, whether
  the write came from the admin UI or a sync push. Business-meaning dates the client actually observed
  (e.g. `InvoiceDate`) are still trusted from the client.
- Pull cursors use `>=`, not `>`, so a record modified at exactly `since` is returned again rather
  than silently skipped — harmless, since push/pull both upsert by `SyncId`.

No refresh-token flow exists yet (access tokens are simply long-lived, `Jwt:AccessTokenDays`); add one
if/when token revocation or shorter lifetimes become a real requirement.

**Invoice push guarantees** (`PushInvoices`): each sale is its own transaction (a failed line rolls the
whole sale back — previously the header committed first, and since a re-push of an existing SyncId is a
no-op, a failed line was lost forever); a line whose product isn't on the server yet fails the sale
(retryable) instead of being silently dropped; invoice numbers are computed per sale with a SyncId
suffix (`INV-<ms>-XXXX`) — one timestamp per batch used to give every sale in an offline backlog the same
number, violating the unique index and failing them all, forever. `EfUnitOfWork.RollbackTransactionAsync`
also clears the change tracker so a rolled-back sale isn't re-attempted by the next save. The device may
send `CashierUserId` (who rang it up); it's only trusted if that user is in the pusher's tenant.

**Receipts pull** (`GET api/sync/receipts/pull?cursor&fromDate&take`): every sale in the tenant (all
terminals + web), display-ready (branch/cashier/channel/terminal names, line items with product names and
refunded quantities). Keyset-paged on (last-modified, Id) — a plain timestamp cursor either skips rows
sharing the boundary timestamp or loops on them. `InvoiceChangeStampInterceptor` (registered before the
audit interceptor) bumps `Invoice.UpdatedDate` whenever the invoice, its items, or its refund rows change —
refunds never touched it before, so devices pulling "changed since" would never have seen them.
`Invoice.SourceChannel`/`SourceDeviceId`/`SourceDeviceName` record where a sale was rung up (web
checkouts also now record `CreatedBy`, which they never did).

**Mobile sync strategy** (`Mercurius.Mobile/Services/SyncCoordinator.cs`): every trigger — login,
checkout, Receipts page, a 2-minute timer, connectivity regained, app resumed — goes through one
single-flight pass: push products → push sales → pull products → pull receipts (30-day window, cursor
persisted per page, synced rows older than the window pruned). Pages must not call `SyncService`
directly (concurrent passes can double-push). Local `Sales` is one table for this device's sales and
everyone else's, keyed by SyncId: a pulled copy overwrites the local one and marks it synced (recovering
pushes whose response was lost); unsynced rows are never overwritten, pruned, or deleted — logout
(`ClearAllAsync`) keeps them, and `AppShell` warns before logging out with anything unsent.
Android Back on a top-level page backgrounds the app instead of finishing the activity (finishing crashed
MAUI when a text field was focused, and closing a till on one stray press is wrong anyway).

### The native apps are PARKED and out of this repo (2026-12)

`Mercurius.Mobile` (.NET MAUI), `Mercurius.Mobile.UITests`, `Mercurius.Mobile.UITests.Windows` and the old
`mercurius-mcp` were removed: the web app is the installable, offline-capable client (see "Installable offline app").
They live in git history (commit before this one) and the first two are also copied to `parked-native-desktop-2026-11-24/`
next to the repo (not tracked). The server side they used is unchanged and still maintained, so terminals already running
the native app keep working: `Api/AuthController`, `Api/SyncController` and the "Mobile sync API" section above. Their
downloads stay under "Older native apps (paused)" on the Install page. (The old `release-pos-apps` skill that built
them was removed with it.)

### Installable app (`Mercurius.App`, .NET MAUI Blazor Hybrid) — Windows first, then Android, iOS

Chosen by DM (2026-12) for **reliable offline**: the pages are inside the app and its data is in its own
SQLite file, which no browser can clear. Same look as the web because it runs the same pages.

- **`Mercurius.UI`** (Razor class library, namespace still `Mercurius.Client`): every page, dialog, the
  layout, client services and their css/js (served from `_content/Mercurius.UI/`). Used by both the web
  (`Mercurius.Client`, now just the WASM entry point + root files: service worker, manifest, icons) and
  the app. **A feature built once lands in both; devices get it with the next app build.**
- **`IAppHost`** (`Mercurius.UI/Services/AppHost.cs`) is where web and app differ: sign-in navigation,
  sign-out, server URLs, images (`ImageSourceAsync`: the app fetches them through its signed-in,
  offline-saving HttpClient since an `<img>` can't send a bearer token). New code that links to a server
  file, signs in/out or uses the service worker must go through it.
- **`Mercurius.App.Core`** (plain net10.0 RCL): `AddMercuriusApp` swaps in `AppSession` (token from
  `POST api/auth/login`, claims from `GET api/auth/claims`, refreshed via `POST api/auth/refresh`, all
  kept in SQLite so the app opens signed in offline), `SqliteOfflineStore` (outbox + till catalog),
  `SavedResponsesHandler` (what the service worker does: every GET saved per user, served with
  `X-Mercurius-Offline` when the server can't be reached or takes > 10 s; same unsaved prefixes),
  `NativeAppHost`, the sign-in page (`AppLogin.razor`, the web's look) and `AppRoutes` (root component).
- **Server**: the default auth scheme is a selector (`CookieOrBearer`, Program.cs): `Authorization: Bearer`
  → JWT, else the cookie as before. A bearer request gets the user's cookie claims (permissions etc.)
  added from the database (`BearerClaimsCache`, 1 min), so every `[Authorize(Policy)]` API works for the app.
- **`Mercurius.App`** (MAUI): `MainPage.xaml` BlazorWebView → `AppRoutes`; `wwwroot/index.html` mirrors the
  web's head with fonts bundled (`Mercurius.App.Core/wwwroot/fonts`). Windows data: `%LOCALAPPDATA%\Mercurius\mercurius.db`.
  Can't be built on Linux: `.github/workflows/app-build.yml` (windows-latest) builds `Mercurius-Setup-1.0.N.exe`
  (Inno Setup, per-user, unsigned) + a zip, as prerelease `app-build-N`. Start it from the Actions tab or by
  pushing a change to `.github/app-build-request.txt` on master.
- **`Mercurius.App.DevHost`**: the app's pages + services under Blazor Server, for testing on Linux
  (`dotnet run -- --Server=http://localhost:5094/ --Database=/tmp/app.db`). Same .NET HttpClient/SQLite paths.
- **Offline data before it's needed** (`OfflineDataSync`, singleton, started by `AppRoutes`): after sign-in, at
  start and every 5 min it downloads invoices (last 30 days), customers and suppliers into the `records` table,
  plus the detail of each invoice from the last 7 days and each purchase order (re-fetched only when its list
  row changed) and the profile/dashboard, through `SavedResponsesHandler`. Offline, `OfflineListQueries` answers
  `api/invoice-list`, `api/customers`, `api/suppliers` (any search/page/sort/date range) from those rows,
  mirroring the server endpoints' filters: keep them in step when those endpoints change.
- **Sync spinner** (`SyncActivity`, singleton in Mercurius.UI): background work wraps itself in
  `activity.Begin("what")`; `SyncIndicator` shows a small spinning icon while anything runs (web and app).
  Connection pings aren't shown.
- **Over-the-air updates (Windows)** (`AppUpdater`, registered only when `AppOptions.QuitForUpdate` is set):
  checks `api/downloads` (App.Version) at start/sign-in and hourly; `Layout/AppUpdateNotice` shows "Update to
  1.0.N"; installing downloads `/Downloads/App/Windows` with the bearer token, checks it's an exe, runs it with
  `/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS` and quits; `Mercurius.iss` reopens the app after a
  silent install. Staff confirm by clicking the update chip and accepting its prompt. The Windows job's "Update test"
  step installs and updates over the running app on the runner. Every successful Windows app build publishes its
  installer and version to the update server, making it available to installed apps. DevHost:
  `--Version=1.0.1 --SelfUpdate=true` shows the chip.
- **Counter-terminal mode (Windows)** (`Platforms/Windows/WindowsAppWindow.cs`, `IAppWindow`): full screen over
  the taskbar and "open when Windows starts" (HKCU Run value `Mercurius`), both on by default from the first run;
  switches and "Close Mercurius" in the account menu. Alt+F4 also closes.
- Not done yet: downloads/printing inside the app, iOS build, Android self-update.

### End-to-end tests (`Mercurius.E2ETests`)

`Mercurius.Tests` only covers the repository/data layer — nothing in it ever drives an actual HTTP
request through a controller, which is how the checkout bug above went unnoticed for as long as it
did. `Mercurius.E2ETests` (Playwright + xUnit) closes that gap by driving a real headless Chromium
browser against a real instance of the app:

- `Infrastructure/TestServerFixture` launches the **already-built** `Mercurius.dll` (it does not
  rebuild) on a free port, against a throwaway database unique to the run (`Infrastructure/TestDatabase`): SQLite
  `e2e_<guid>`, or with `E2E_SQLSERVER` set (`1` = SQL Server on this computer with Windows sign-in, or a connection
  string) `MercuriusE2E_<guid>` there. **Nothing a test makes is kept**: the database and uploaded photos are deleted after
  the run, and what a killed run left behind is deleted by the next one a day later. It is never the developer's own
  database, and never the live site. `ASPNETCORE_ENVIRONMENT` is forced to `Development` so
  `appsettings.Development.json`'s seed admin credentials actually load (the base
  `appsettings.json` ships those blank on purpose — see the secrets-splitting note below).
- One shared server + one shared Chromium instance run for the whole test run
  (`MercuriusCollectionFixture`); each test method gets its own `IBrowserContext`/`IPage` (its own
  cookies/session) via `MercuriusTestBase`. Tests run sequentially, not in parallel
  (`xunit.runner.json`), since they all share one database.
- Before running for the first time: build `Mercurius` (`dotnet build`, not `dotnet run` — the
  fixture execs the DLL directly) and install the Chromium binary once via the packaged script,
  e.g. `pwsh Mercurius.E2ETests/bin/Debug/net10.0/playwright.ps1 install chromium`. That brings the small headless browser and
  the full one; `NotificationTests` needs the full one, since the small one shows no notifications.
- Nothing outside is called: Loyverse, the AI services and the phones' push services are stand-ins in `Infrastructure/Fake*.cs`, which the
  test server is pointed at with settings (`TestServerFixture`). Its log goes to a folder of the run, deleted with the rest.
- Every test drives the Blazor UI through `Infrastructure/BlazorTestBase` (see the Blazor client
  section below for its helpers and MudBlazor gotchas). The suite was first written against the
  classic MVC pages; those pages are gone and the tests were ported, keeping their names and the
  bugs they guard against.
- `SalesTests.CompleteSale_ViaCardPayment_ClearsCartAndShowsConfirmation` and `RolesManagerTests`
  exist specifically to catch the two production bugs above if they're ever reintroduced — don't
  remove or weaken them without a good reason.
- **Every page is covered**: `EveryScreenTests` opens each one on a computer and a phone size, in a business with some of
  everything, and fails on a page error, a failed request, a console error, a nameless button or sideways scrolling. A new
  `@page` must be added to its `Screens` list (a test compares the list with the built app). Feature tests by area:
  `SellPageTests`, `BarcodeScannerTests`, `SettingsRecordsTests`, `StaffAccessTests`, `StockScreensTests`, `CustomersAndOrdersTests`, `OutboxTests`,
  `AdminToolsTests`, `NotificationTests`, `LowStockOrderTests`. `BlazorTestBase` has helpers to set up through the API (`ApiCreateProductAsync`, `ApiCreateStaffAsync`,
  `SignInToNewBusinessAsync` for a test that counts rows or changes shared settings) and `GotoInAppAsync`, much quicker than
  a page load.
- Set `E2E_HEADED=1` before `dotnet test` to watch the browser locally instead of running headless
  (also slows actions down via `SlowMo` so it's actually followable).
- The test server's full stdout/stderr (including any unhandled-exception dumps from
  `ExceptionHandlingMiddleware`) is mirrored to `%TEMP%\mercurius-e2e-server.log` on every run —
  check it first when a test fails with no obvious cause from the Playwright error alone.
- Wait for a real DOM signal (a dialog closing, a row or toast appearing, the URL changing to the
  new record) rather than a network response or load state — a response can arrive before the page
  has re-rendered. `BlazorTestBase.CreateProductViaFormAsync` and
  `ShipmentTests.CreateAndApprovePurchaseOrderAsync` show the pattern.
- The bugs below were caught by this suite while it still drove the classic MVC pages. The classic
  views and controllers named in them no longer exist; the model, seeding and validation fixes
  still apply.
- `PurchaseOrderTests` caught a fourth production bug: `PurchaseOrder.OrderNumber` was `[Required]`
  but is always server-generated in `PurchaseOrdersController.Create` *after* `ModelState` is
  already validated — the Create form has no field for it, so it bound to `""`, failed `[Required]`
  before the controller ever ran, and silently re-rendered the Create page with no visible error
  (that view has no validation summary). Creating a Purchase Order via the web UI had likely never
  worked. Fixed by removing `[Required]` from that property (it was never meant to validate
  user input in the first place) — see the `MakePurchaseOrderNumberNullable` migration.
- `ShipmentTests` caught two more, both in the "receive a shipment against a PO" flow — confirmed
  zero `ShipmentArrival` rows existed live, so this feature had never worked either:
  1. `ShipmentArrivalStatuses` was never seeded, and `ShipmentArrival.ShipmentArrivalStatus` is a
     required relationship — same class of bug as `InvoiceStatuses`. Fixed by seeding it in
     `Program.cs` (`Pending`/`Received`/`Delayed`/`Damaged`).
  2. `Views/Shipment/Create.cshtml`'s script called `.trigger('change')` on the pre-selected PO
     dropdown *before* registering the `.on('change', ...)` handler that actually auto-fills the
     supplier — so clicking "Receive" from an approved PO always left the supplier field stuck on
     its placeholder. Fixed by reordering the registration before the trigger.
  3. `ShipmentArrival.PurchaseOrderId` (an `int?`) was decorated with `[StringLength(500)]` — an
     attribute that only applies to strings. The moment it actually held a value, ASP.NET Core's
     validator threw `InvalidCastException` trying to cast the boxed int to a string, taking down
     the whole request. Fixed by removing the attribute.

### FIFO batch pricing (`BatchPricingService`)

`MedicineBatch` rows (created via `MedicineBatchesApiController`, one per stock receipt) each carry their own `UnitCost`/`UnitSalePrice`. A new shipment at a different price is just a new batch queued behind older stock — web checkout (`SalesApiController`) and mobile invoice push (`SyncController.PushInvoices`) call `BatchPricingService.FindFulfillingBatchAsync` to pick, oldest first, the first batch whose `RemainingQuantity` alone covers the full line quantity; if the oldest batch falls short, the *whole* line is priced and drawn from the next batch that can cover it rather than splitting across two batches' ledgers (a deliberate simplification, confirmed with the product owner). Only when *no* single batch covers the line is it priced from the newest batch, which is emptied with the shortfall taken from the other batches oldest first (`BatchPricingService.DeductAsync`), so batches never go negative and still add up to the shelf stock. A refund with restock puts the units back on the line's batch. `InvoiceItem.MedicineBatchId` records which batch a line was actually priced/deducted from, for refund credit and lot-recall tracing. Products with no batches at all (most non-drug items) fall back to `Product.CurrentSalePrice`/`CurrentCostPrice` unchanged — this feature is purely additive. `BatchPricingService.RefreshActivePriceAsync` keeps those flat fields in sync with whichever batch is now the oldest non-depleted one, so every screen that reads them (the Products list, the Sell page, the mobile sync API) keeps working without knowing batches exist.

### Rule for every feature: think offline

Mercurius is installed as an app and must keep working when the connection drops. When you add or change
a feature, decide (and say) how it behaves offline: a counter write goes in `OfflineWriteHandler.Allowed`
and must be safe to resend; a create that opens the new id stays online-only; reads work offline only
after being opened online once; admin/security stays online-only; a shared record that two people can
edit needs a version check (like `Product.DetailsVersion`); sensitive endpoints go in the service worker's
`UNSAVED_API_PREFIXES`; add a `Context.SetOfflineAsync` E2E test for new offline writes.

### Installable offline app (PWA): `service-worker.js`, `SyncService`, the outbox

The web app installs as a Windows (or Android) app from Edge/Chrome (`manifest.webmanifest`; the
Install page `/install`) and keeps working without a connection. Pieces:

- **`Mercurius.Client/wwwroot/service-worker.js`** (registered in `Components/App.razor` as
  `service-worker.js?v=<build>`, the client assembly's module id, so each build installs a new worker).
  There is no static `index.html` in this server-rendered app, so the worker does:
  navigations **network-first** (8 s), falling back to the last saved copy of that page, else any saved
  page (WebAssembly routes by URL, so any saved page boots the right screen), else `offline.html`;
  app files (`_framework`, `_content`, css, js, images, Google Fonts/jsDelivr icons) **cache-first** in a
  per-build cache; API GETs **network-first**, offline answered with the last saved response for that
  exact URL plus an `X-Mercurius-Offline` header (`OfflineDataHandler` turns that into "saved data from
  HH:mm" in the top bar). Never saved: sign-in pages, downloads, and `/api/admin`, `/api/platform`,
  `/api/logs`, `/api/audit-trail`, `/api/downloads`, `/api/products/import`, `/api/auth`, `/api/sync`,
  `/api/roles`, `/api/users`, `/api/notifications`. A request with `X-Mercurius-Offline-Fallback: none` never gets a saved copy
  (`SyncService`'s requests, the till's product search). The `POST /account/logout` clears saved pages
  and data (not the outbox). The template `service-worker.published.js` / `<ServiceWorker>` item were
  removed: they need a `service-worker-assets.js` this hosting model never generates, so live was
  running the empty dev worker.
- **Outbox** (`OfflineStoreService`, IndexedDB `mercurius-offline` v2, store `outbox`): every change made
  offline, in order, each with an id sent as the `Idempotency-Key` header. Kinds so far: `sale`
  (`POST api/sales/offline-sync`, idempotent by SyncId). Statuses: pending / failed (refused: 4xx) /
  conflict (409). Never cleared by signing out. The old `pendingSales` store is moved into it at start.
- **`SyncService`** (client): started by `MainLayout` after first render; sends the outbox in order and
  keeps the till's catalog (`api/sales/offline-catalog`, store `products`) fresh every 10 min. Runs on
  start, on the browser's `online` event, when the app is in front again, every 30 s while anything waits or the
  server is unreachable (else every 2 min), and after each queued change. The connection check is the bell's list
  (`CheckBellAsync`), so there is one request for both. Its requests suppress `SessionExpiredHandler`'s
  redirect: a 401 becomes "Sign in to send N changes" instead of throwing the cashier to the login page.
  4xx → the entry is marked refused with the server's message and the queue moves on; network error,
  timeout, 5xx or 429 → it stops and retries later. `Status` drives `Layout/SyncIndicator.razor` (top bar;
  hidden when online with nothing waiting) and the Outbox page (`/outbox`: retry / discard with a
  confirmation).
- **Till**: a charge gives up after 15 s and saves to the outbox (safe: same SyncId); the product
  search goes straight to the device catalog when the browser reports offline, and never uses the
  worker's saved search results (the device catalog tracks stock taken by offline sales).
- **Pages offline**: `MainLayout` wraps `@Body` in an `ErrorBoundary`; a page whose data can't be
  loaded shows "This page needs a connection" (`#pageError`) instead of breaking the app, and clears on
  navigation. `BlazorTestBase.AssertNoBlazorErrorAsync` checks `#pageError` too, so a throwing page still
  fails a test.
- **Sign-in**: "Keep me signed in" starts ticked (set on the empty GET form only — an unticked checkbox
  posts nothing, so a model default would make it impossible to untick), so queued changes can be sent
  later without signing in again.
- **E2E**: `BlazorOfflineTests` uses `Context.SetOfflineAsync` (which also cuts the service worker off).
  Wait on IndexedDB / Cache API with a polling `EvaluateAsync<bool>` loop — `WaitForFunctionAsync` takes an
  async function's Promise as truthy and returns immediately.

- **Offline writes** (`Services/OfflineWriteHandler.cs`, innermost handler of the page `HttpClient`): a
  change a page makes to an allow-listed endpoint is sent with an `Idempotency-Key`; if the server can't
  be reached (no connection, or no answer in 15 s) or the session expired (401), it is saved to the
  outbox instead and the page gets `202 {"queued":true}` + `X-Mercurius-Queued`, so existing pages carry
  on as if it had worked (`MainLayout` announces "saved on this computer"). Queueable now: refunds,
  stock adjustments and stock changes, received shipments, customers (create/update), suppliers, batches, wholesale
  orders and payments, PO approve/mark-sent, **product edits**, scanned barcodes. NOT queueable (need the answer, or too
  sensitive from a disconnected PC): creating a product or purchase order (the page opens the new id),
  CSV import, photos, users, roles, settings, security, platform admin. A server refusal (4xx) is never
  queued. Any other change made without a connection answers 503 with `OfflineWriteHandler.NeedsConnection` ("This needs a
  connection..."), so a page shows it like any refusal and never has to catch it. `SyncService`'s own requests set `OfflineWriteHandler.Bypass`. A page that uses the id a create
  returns must treat `Id == 0` as "queued" (done for wholesale order + payment).
- **Server idempotency** (`Mercurius/Filters/IdempotencyFilter.cs`, global MVC filter, table
  `IdempotencyRecords`, kept 30 days): a POST/PUT/PATCH/DELETE with an `Idempotency-Key` runs once. The
  key is hashed with the user id. First request claims it (StatusCode 0) and stores its answer (any
  status < 500); a repeat gets the stored answer + `Idempotent-Replayed: true`; a repeat while it's
  running gets 503 + Retry-After; a 5xx/exception releases the key; a claim older than 2 min is treated
  as abandoned. It uses its own DB scope so it can never save/roll back the controller's unit of work.
  Because refusals are replayed too, **retrying a refused outbox entry mints a new key**
  (`SyncService.RetryAsync`).
- **Product edit conflicts**: `Product.DetailsVersion` (raised by `ProductsApiController`'s edits, mobile
  product push and CSV update-existing; NOT by sales/adjustments/receiving, which move `Version`).
  `ProductDetailDto.DetailsVersion` is loaded into the product page and sent back as
  `UpdateProductRequest.BaseDetailsVersion`; a mismatch is `409 {error, currentDetailsVersion,
  currentName, currentCostPrice, currentSalePrice}`. In the outbox that's a "Changed elsewhere" entry
  with **Overwrite with mine** (retargets `baseDetailsVersion` to the current version, new key) or
  **Keep theirs** (discard). An edit made online hits the same check.
- **Offline reading** works for what this browser has already opened online (pages and API GETs are saved
  by the service worker as they're used) and for the till (device catalog). A page or record never opened
  online shows "This page needs a connection". The Products list searches the device catalog offline (name, generic name, SKU, barcode, category; active products, no cost). The Outbox does not yet show pending changes inside the
  lists/records they affect (e.g. an offline customer isn't in the customers list until sent).

**Still to build:** saving the data of recent invoices, customers, suppliers and purchase orders in the background on
the web, so refunds and receiving work offline from a cold start (only the Sell page and the dashboard are saved ahead,
`warmOfflineCache`; the installed app does it, `OfflineDataSync`), and applying queued changes optimistically to the local views.

### Loyverse sync (Settings → Loyverse Sync, `/loyverse-sync`)

Brings a Loyverse shop into Mercurius through Loyverse's REST API (`https://api.loyverse.com/v1.0`, a personal
access token; read-only, nothing is ever written to Loyverse). Permission `CONFIG_LOYVERSE_SYNC`. **Online only**
(admin/settings, and it needs Loyverse's servers), so it's under `/api/admin/` which the offline worker never saves.

- `LoyverseApiController` (`api/admin/loyverse`: settings, token PUT/DELETE, test, sync, status), the work in
  `Services/Loyverse/` (`LoyverseClient` = HTTP + paging + 429 retry; `LoyverseSyncService`; `LoyverseSyncBackgroundService`
  runs a queued job like the CSV import, progress in `LoyverseSyncTracker`, polled by the page).
- **It runs by itself** (`LoyverseAutoSync`): every 5, 15 (default), 30 or 60 minutes, or not (`AutoSyncMinutes`; `PUT api/admin/loyverse/auto-sync`),
  once someone has run the first one. It looks every minute (`Loyverse:AutoSyncCheckSeconds`) for shops whose `LastAttemptUtc` is that long ago, so
  one that came due while the site was asleep starts when somebody opens it. The last error stays in `LastError`: on the page, the
  dashboard widget, and in the bell after an hour without a sync that worked.
- **An automatic sync asks only for what changed** (`updated_at_min` since `SyncedUntilUtc`, less 10 minutes; stock levels then for all stores of
  those items): 3 or 4 requests, about 5 seconds. It reads everything (a minute for DM's shop) once in 24 hours (`LastFullSyncUtc`), when a
  new item turns up, after another token was saved, and whenever someone presses Sync now. So what was changed only in Mercurius stays
  until Loyverse changes that item or until the next full one.
- **Only what differs is saved**, so a sync that brings nothing new writes nothing to the products or the audit trail. An open dashboard
  loads its figures again after one (`BellState.LoyverseSynced`).
- The token lives in `IntegrationSettings` (per tenant + provider), encrypted with the data-protection keys; it is never
  sent back to the browser. `Loyverse:BaseUrl` (config) points elsewhere, `Loyverse:PauseMilliseconds`/`RetryDelaySeconds`
  tune throttling; the E2E suite uses `FakeLoyverseServer` through these.
- **Re-runnable.** Product = Loyverse *variant*; its id is kept as `Product.SyncId`, so a re-run updates name, SKU,
  barcode (one saved here stays while Loyverse has none), category (created by name if new), cost, price and low-stock level where they differ. Items deleted in Loyverse come over
  inactive. **Sales**: one `Invoice` per receipt (`LV-<receipt number>`, SyncId derived from the number so it is
  created once, `SourceChannel = "Loyverse"`), lines keep Loyverse's price/cost and a discounted line keeps what was
  charged in `CustomTotalPrice`; a sale of an unknown product is skipped and counted. Loyverse only serves the last 31
  days of receipts without its paid "Unlimited sales history" plan; the page says so.
- **Refunds**: a `REFUND` receipt becomes an `InvoiceRefund` numbered `LV-<receipt number>` (created once) against the
  imported sale named by `refund_for`, each line matched to a sale line with that much left to refund (by line id, else
  product). Reason "Refunded in Loyverse" (created inactive, so the till doesn't offer it). A refund whose sale isn't here
  is skipped and named in the activity list. The invoice turns Refunded when every line is.
- **Cancelled receipts**: a cancelled sale never imported is ignored; one already imported is reversed (status `Deleted`,
  which the dashboard leaves out; a note says when). A cancelled refund already imported has its lines removed and its
  header kept inactive (the Refunds page lists active ones only). Loyverse only cancels a sale after its refunds are
  cancelled, so refunds are undone first. Re-runs skip what is already reversed.
- **Stock from refunds/cancellations** follows the sales rule with the event's own time (refund `created_at`,
  `cancelled_at`): after the previous stock read it moves stock here with an adjustment ("Refund" linked to the refund
  line, "Loyverse sale cancelled", "Loyverse refund cancelled"); before it, the stock count already had it. So the
  "Loyverse stock sync" adjustment is left with only what none of them explain.
- **Stock, in this order** (so a sale is recorded once, as a sale, never also as an adjustment): receipts are read
  *before* stock levels and the moment stock is read is kept in `IntegrationSettings.StockSyncedUtc`. An imported sale
  that Loyverse received (`created_at`) after the *previous* stock read takes its units out of `CurrentStock`; older
  ones are history only (that count already had them), and before the first stock sync nothing is deducted. Then each
  tracked product is brought to Loyverse's count with an `Adjustment` for whatever is left (deliveries, recounts,
  write-offs done in Loyverse): reason "Migration from Loyverse" / "... (decrease)" on the very first stock sync,
  "Loyverse stock sync" / "... (decrease)" after that. Only items whose stock Loyverse tracks, only when it differs.
  Migration `AddLoyverseStockSyncedUtc` seeds `StockSyncedUtc = LastSyncUtc` for shops that had already synced.
- Verified against the real account: sales (gross, discounts, net, cost, gross profit), stock units and stock cost value
  all equal Loyverse's. Tests: `LoyverseSyncTests` (fake Loyverse). Migrations `AddIntegrationSettings`, `AddNotificationsAndAutoSync` (which
  turned the automatic sync on for shops already connected).

### Claude connection (Settings → Claude connection, `/claude-connection`; the MCP address is `/mcp`)

The owner adds the address to Claude as a custom connector, signs in on Mercurius's own page and presses Allow; Claude can then look things up
and make changes. An API key (`Authorization: Bearer merc_...`) is the other way in. Permission `CONFIG_API_KEYS` (Administrator, Owner and Store Owner by migration `AddApiKeys`). **Online only.**

- **Sign-in** (`ClaudeSignIn`, page `/account/connect-claude` = `ConnectClaude.razor`): OAuth 2.1 with PKCE as Claude's connector docs ask
  (`claude.com/docs/connectors/building/authentication`): the 401 from `/mcp` points at `/.well-known/oauth-protected-resource/mcp`, that at
  `/.well-known/oauth-authorization-server`; `/oauth/token`, `/oauth/register`. Allow makes an `ApiKey` row with `IsSignIn`, listed with the keys and stopped by
  Disconnect. No token is stored: codes (5 min, once), access tokens (1 hour, `merc_at_`) and refresh tokens (90 days, a new one each time) are data-protected
  text holding the row's id. `TokenGeneration` makes each work once; an old refresh token used again after 2 minutes ends the connection.
  **Only Claude can connect**: the return addresses are a fixed list (`ClaudeSignIn.ClientName`: claude.ai/claude.com, and Claude Code's `localhost/callback` on any
  port), so client ids aren't checked or kept and Claude's metadata document isn't fetched. Another client = an address there.
- **Keys** (`ApiKey`, `ApiKeysApiController` at `api/admin/api-keys`): only a SHA-256 hash is stored, the key is shown once. "View only" or "View and
  make changes". A key **acts as the user who made it**, with their current permissions and branch, in their business. Checked on every request
  (`ApiKeyAuthenticationHandler`): revoked, user deactivated, business suspended, or permission taken away = 401. Platform admin rights never carry over.
- **A key works only at `/mcp`**, never on `/api` directly. `ToolApiCaller` runs each tool as one of the app's own API requests inside the process, through
  the whole pipeline (so permissions, validation, tenant filter, stock rules and audit are the API's own). Audit rows have source `Claude` and the key's name as device.
- **Tools** are one table, `ClaudeTools.All` (`Mercurius/Services/Claude/`): name, API endpoint, arguments named like the API's fields. Who may use a tool is read
  from the endpoint's `[Authorize]`, so it isn't written twice. **A new feature Claude should reach = one entry there**; `ClaudeToolsTests` checks every entry
  against the controllers. `EditsFrom` makes a partial edit safe (reads the record, overlays, sends it back); `LongList` cuts reports that return everything.
- Left out on purpose: retail checkout, users, roles, passwords, keys and other services' tokens. Customers' health and tax details are withheld (`CustomerPrivate`).
- Limit: 120 requests a minute per key. Dates are UTC+8 (`DefaultUtcOffsetMinutes`). With Loyverse, the next sync overwrites product edits; Claude is told to say so.
- Like a key, a sign-in outlives a password change; Disconnect or deactivating the user ends it. Migration `AddClaudeSignIn`. Tests: `ClaudeConnectionTests` (E2E), `ClaudeToolsTests`.

### Business types (Settings → Tenants; `BusinessTypes` in Mercurius.Shared, `StarterCatalog`, `TenantBusiness`)

The platform admin picks what a new business is (`Tenant.BusinessType`: `pharmacy`, `retail`, `food`; the API refuses a tenant without
one) and whether it tracks batch numbers and expiry dates (`Tenant.TracksExpiry`; on for pharmacy and food, off for retail). Online only.

- **Starter categories and fields** are created with the tenant, in its transaction (`TenantProvisioningService.AddStarterCatalogAsync`,
  lists in `Mercurius/Models/StarterCatalog.cs`, pharmacy's in `PharmacySeedData`). They are ordinary categories and category fields:
  the business changes them in Settings. Changing the type later never touches existing ones; starters are only added when it has no
  categories. **A new type = one `BusinessTypes` entry plus its starter lists.**
- **Starter refund reasons** (`StarterCatalog.AddRefundReasonsAsync`): a refund can't be made without a reason, so a business with none to
  choose from gets its type's, when it is created and at every start (that is how the older ones got theirs). "Refunded in Loyverse" is
  switched off, so it doesn't count. A list with anything active in it is left alone, and one that was switched off is neither doubled
  nor switched on. Offline: the reasons come with each saved invoice. Tests: `StarterRefundReasonsTests`, `BusinessTypeTests`.
- **Wording** comes from the `BusinessTypeInfo` (tagline, examples, import sample, whether customers have health details). Pages read
  `CurrentUser.Business` / `TracksExpiry` (sent with `api/account/me`, so they work offline too); server code uses
  `TenantBusiness.OfAsync`. Don't write "medicine", "batch" or "expiry" into a shared screen without checking these.
- **With expiry off, batches still exist**: FIFO cost and price depend on them. Only the batch number and expiry date are hidden and not
  asked for ("Deliveries" instead of "Batches"), what a request sends for them is dropped, and the receipt reader isn't asked for them.
  Turning it on again shows what was saved. Cost and profit are the same either way.
- The startup pharmacy seed only runs when the default tenant is a pharmacy. Demo business is always a pharmacy.
- Migration `AddTenantBusinessType` (existing tenants: pharmacy, expiry on). Tests: `BusinessTypeTests` (E2E), `ReceiptPromptTests`.

### Demo business (Platform Admin → Demo business, `DemoBusinessApiController`, `Services/Admin/DemoData/`)

For sales demos: `POST api/platform/demo-business` (platform admins only, online only) provisions a new tenant
through `TenantProvisioningService`, then `DemoBusinessJobs` runs `DemoTenantSeeder` in the background (progress
polled by `DemoBusinessDialog`). The seeder adds a second branch, peso sales targets, roles Pharmacist / Cashier /
Inventory Clerk with their permissions, 6 staff (+ the owner, all on the password entered), ~305 Philippine pharmacy
products (`DemoCatalog`, with category custom fields), suppliers, customers (incl. clinics), and plays N days forward:
supplier POs → received deliveries → FIFO batches, sales from them (same batch rule as `BatchPricingService`), senior
discounts, card/cash, wholesale on credit, refunds with restock, write-offs, expired batches, monthly stock counts
(approved + a current draft), and reorders on each supplier's order days. Stock always equals what the app would
have. One transaction; every row carries the demo tenant's id; refuses a tenant that already has products or a name
that exists. Bulk rows aren't audited (`AuditSuppression`, an AsyncLocal the interceptor checks); one
`DemoDataCreated` audit row is written instead. Test: `DemoBusinessTests`.

### Receiving stock (`StockReceiving`, Shipments → Receive Shipment)

Stock goes **up** through: a shipment recorded as **Received** (this), a manual batch
(`MedicineBatchesApiController`), an inbound adjustment, a CSV import count, or a refund restock.
It goes down through sales (`SaleRecorder`) and outbound adjustments. Before 2026-11 recording a
shipment as Received changed nothing on the shelf, and the purchase-order "Received" buttons only
changed a label — don't reintroduce either.

- `POST api/shipments` with status Received (id 2) **requires** `Items` (product, quantity, unit cost,
  sale price, optional batch number and expiry) and `StockReceiving` then adds each line's quantity to
  the product, starts a `MedicineBatch` at that cost/price (so FIFO pricing queues it behind older
  stock), keeps the line as a `ShipmentArrivalItem`, and — when the shipment is against a purchase
  order — raises each `PurchaseOrderItem.ReceivedQuantity` and moves the order to `ReceivedComplete`
  (every line in full) or `ReceivedIncomplete`. All in one transaction. Any other status (Pending,
  Delayed, Damaged) can't carry items, so it never touches stock.
- A `ReceivedIncomplete` order can be received against again until it is complete
  (`StockReceiving.ReceivablePurchaseOrderStatuses`). The "mark received" buttons are gone from the
  screens; `POST api/purchase-orders/{id}/mark-received` remains only as a label override.
- `ShipmentArrival.SyncId` is picked when the form opens, so a double-click or retry is one shipment.
- **Opening a shipment** (`ShipmentDetails`, `/shipments/{id}`, `GET api/shipments/{id}`, permission `SHIPMENT_VIEW`; from the list, its purchase order,
  an item's History tab and Claude's `get_shipment`): what arrived, with unit cost only for `SHIPMENT_VIEW_COSTPRICE` and sale price only for
  `SHIPMENT_VIEW_SALESPRICE`. Batch number and expiry are kept on the batch, not on the line: `StockReceiving.BatchesByLine` finds them by
  `MedicineBatch.StockReceiptId` (the shipment's id), and for deliveries from before 2027, which don't have it, by the moment they were received. One that was
  taken back (`IsActive = false`) is a 404. Migration `GrantShipmentDetails` gives the three permissions to the owner's roles. Offline: the ones opened online
  before. Tests: `ShipmentDetailsTests` (E2E), `ReceivingTests`.
- Receipt scanning is `POST api/shipments/receipt-scan`: staff choose/capture a JPEG, PNG, or WebP photo (the browser
  shrinks it to 2400 px JPEG first). The photo plus the product list (PO lines, else up to 4000 active products) go to
  the **business's chosen model**, which reads and matches in one step and returns each line's product id, quantity,
  unit cost, batch and expiry (`ReceiptPrompt` in `ClaudeReceiptReader.cs` holds the shared prompt/parsing):
  - **Settings → Receipt reader** (`/receipt-reader`, `ReceiptReaderApiController` at `api/admin/receipt-reader`,
    permission `CONFIG_RECEIPT_READER`, online only). Choice stored per business in `IntegrationSettings` row
    `ReceiptReader` (`Model` column: `claude:<id>`, `gemini:<id>`, `nvidia:<id>` or `google-vision`; list in
    `Mercurius.Shared/Shipments/ReceiptReaderModels.cs`, any other NVIDIA model can be typed). The business's own
    Claude / Gemini / NVIDIA keys are rows `Anthropic` / `Gemini` / `Nvidia` (encrypted, never returned); without one the
    server's `<Row>:ApiKey` is used. Nothing chosen: Claude Haiku 5.5 if a Claude key exists, else Gemini Flash, else
    NVIDIA's default, else Google Vision (`ReceiptReaderSettings`).
  - Users with `CONFIG_RECEIPT_READER` get a "Read with" picker on Receive Shipment to try another model for one photo
    (form field `model`, ignored for others). The answer's `ReadBy` names the model, shown after the suggestions.
  - **Claude** (`ClaudeReceiptReader`, Anthropic C# SDK, JSON schema enforced, 5 MB max). **Gemini** and **NVIDIA NIM**
    (`ChatReceiptReader`, OpenAI-style `POST {Gemini|Nvidia:BaseUrl}/chat/completions`, defaults
    `https://generativelanguage.googleapis.com/v1beta/openai` (Gemini, free tier ~20 photos/day) and `https://integrate.api.nvidia.com/v1`, image as a base64 data URL; NIM can't enforce a schema, so the JSON shape is in
    the prompt and the answer is parsed leniently: fences, `<think>`, numbers as strings). If the chosen model fails and
    **Google Cloud Vision** is configured (`GoogleCloudVision:ApiKey`, 7 MB max), Vision OCR + `ReceiptLineMatcher` is used.
  - Suggestions only; `POST api/shipments` remains the sole stock-changing path. Images are processed in memory and not
    stored by Mercurius. E2E: `ReceiptScanTests` with `FakeAnthropicServer` (also answers NIM's chat completions;
    `Anthropic:BaseUrl`, `Nvidia:BaseUrl`, `Gemini:BaseUrl`). Cost on Haiku 5.5 is about ₱0.30 a receipt, mostly the product list.
- **Receipt names** (`ReceiptName`, `ReceiptNameMemory`, `ReceiptWording`; Settings → Receipt names, `/receipt-names`,
  `ReceiptNamesApiController` at `api/admin/receipt-names`, permission `CONFIG_RECEIPT_NAMES`, online only): how each
  supplier's receipts word our products. Receive Shipment keeps which receipt lines filled each row (`FromReceipt`; staff
  match unmatched lines with a product picker, "Wrong item?" sends a line back) and sends them as
  `CreateShipmentRequest.ReceiptMatches`; saving a Received shipment upserts wording → product per (tenant, supplier),
  a different product replacing the old one. The scan form sends `supplierId`; saved wordings are matched first after
  `ReceiptWording.Normalize` (lower case, HCl→hydrochloride, tab→tablet, "10 MG"→"10mg" ...), overriding the AI
  (`FromSavedName`), and up to 300 of the supplier's go to the AI as examples. With no supplier, a wording is used only
  when every supplier agrees. `receipt_text` is asked for as the description only (no qty/price) so it stays stable.
  Tests: `ReceiptNameTests`, `ReceivingTests`, E2E `ReceiptScanTests.ReceiptName_*`. Migration `AddReceiptNames`.
- A batch with no expiry is stored with `MedicineBatch.NoExpiry` (9999-12-31) and shown as "No expiry".
- Write-offs (outbound adjustments, including a CSV count lower than the system's) also come out of the
  batches, oldest first (`AdjustmentService`), so the batches keep adding up to the stock.

### Usual suppliers (`UsualSuppliers`, `Product.SupplierId`, `ProductCategory.SupplierId`)

- Where an item is usually bought: its own supplier, else its category's (Settings → Product Categories), so a new item has one as soon as it has a
  category. **It is only what lists and orders start with.** Each order and delivery has its own supplier, so an item can come from anybody.
- Saved with the rest of the product or category (`PRODUCTS_EDIT_DETAILS` is enough for an item). In a request null leaves it as it is (older
  apps, queued edits) and 0 clears it. The Loyverse sync never changes it (DM has no suppliers in Loyverse, so they aren't read).
- Used by: the filter and the names in Products (`?supplier=`, 0 = no supplier), "Items" in Suppliers, the low stock list, a new order (takes the first
  item's supplier until one is chosen), Quick order (the draft for that supplier) and Claude's tools. **Read it as `p.SupplierId ?? p.ProductCategory.SupplierId`.**
- Offline: edits queue, and the filter works from the device's catalog. Migration `SetUsualSuppliers` filled in DM's shop
  (`Migrations/Data/UsualSuppliers.cs`). Tests: `UsualSupplierTests` (E2E), `UsualSuppliersTests`.

### Stock added in Loyverse as deliveries (`AddedStock`, `api/added-stock`, `/shipments/added-stock`)

A shop that still runs on Loyverse types its deliveries in there, and the sync can only bring them here as "Loyverse stock sync" adjustments.
On this page somebody says which of those were a delivery. It needs `SHIPMENT_CREATE` and `PURCHASE_ORDERS_APPROVE`. Online only.

- One card per day and usual supplier; what was added up to 3 days before or after can be ticked too. Saving makes a purchase order with its shipment, or a
  shipment of an order that is still open (the supplier's latest one of the two weeks before is suggested, `StockReceiving.UpdatePurchaseOrderAsync`).
- The adjustments then point at the shipment (`Adjustment.ShipmentArrivalId`), which is shown in their place. **Anything that lists adjustments must
  leave those out.** The stock isn't touched, as the adjustment moved it already, and **there is no batch**: Loyverse's sales don't take from batches.
- "Take back" on the order removes the shipment again, and the order too unless it was approved before (`IsMadeHere`). "Not a delivery" puts a recount aside
  (`Adjustment.NotADelivery`). The opening stock ("Migration from Loyverse") is never offered.
- The day comes from the sync's own note ("Loyverse's count changed ..."), read back by `LoyverseSyncService.CountChangedAt`: change them together.
- Who gets an item that two people save at once is decided by the database (`ExecuteUpdateAsync`); the other gets a 409 and a fresh list. Those updates
  pass the audit interceptor by, so the controller writes to the audit trail itself.
- With Loyverse connected, Receive Shipment says to type the delivery into Loyverse: stock received here would be taken off by the next sync.
- Tests: `AddedStockTests` (unit and E2E). Migration `AddUsualSuppliersAndAddedStock`.

### Purchase order drafts and quick add

- **Draft** (`PurchaseOrder.Status`) comes before `PendingApproval`: "Save draft" on the order form needs only a supplier; items may be
  missing or have no quantity yet. A draft can't be approved, sent or received, and is left out of supplier prices and item history.
  "Create order" on it sets `PendingApproval` and today's order date; it can't go back. Only drafts can be discarded (soft delete).
- Editing needs `PURCHASE_ORDERS_EDIT`, **or** `PURCHASE_ORDERS_CREATE` for a draft you started yourself (`MayEdit` in
  `PurchaseOrdersApiController`; the DTOs carry `CanEdit`), so a role that can only create orders can finish its own.
- **Items** are added with one search box, newest on top; an item already on the order gets one more. "Create new item"
  (`QuickProductDialog`, needs `PRODUCTS_CREATE`; cost/markup need their "when adding" permissions) puts a new product straight on it.
- **An item without an SKU** (something a customer asked for that nobody knows yet): only the name is needed there. The server gives a
  temporary SKU (`TemporarySku`, "TEMP-…", changed later under Products) and refuses a name an active product already has. With
  `PURCHASE_ORDERS_ADD_ITEM` but not `PRODUCTS_CREATE` (Staff) the pop-up shows only the name (`POST api/purchase-orders/new-item`); migration
  `AddOrderNewItemPermission` grants it to Administrator, Owner, Store Owner and Staff. The full product form still asks for an SKU.
- **When such an item reaches Loyverse**, the sync links it instead of adding a second product (`LoyverseSyncService.FindAddedHere`: same barcode, or
  same name with a temporary or equal SKU, one match only; it takes the Loyverse id as its `SyncId`). Temporary items left over when the
  sync adds new products are named as a warning in its activity list.
- **Dashboard "Quick order"** (`QuickOrderWidget`, `QuickOrderDialog`, needs `PURCHASE_ORDERS_CREATE`): one item onto a draft
  (`POST api/purchase-orders/{id}/items`) or onto a new draft.
- **"Add low stock items"** (`LowStockDialog`, `GET api/purchase-orders/low-stock`, `LowStockItems`): what sold out, then what sells and is running
  out, all ticked, with how many to order; one button puts them on the order. The bell counts the same items, and the dashboard's Stock watch shows
  the ten most urgent (`LowStock.MostUrgent`: half sold out, half running low); both open a new order with the list (`purchase-orders/new?lowStock=true`).
  **The rules are `LowStock` in Mercurius.Shared, for all of these and Claude alike.**
  *Sold out*: none left, and that since at most 1, 3 (default; the bell and Stock watch too), 6 or 12 months ago, chosen in the pop-up; what never had stock isn't
  listed (half of DM's items at zero). *Running low*: sold in the last 30 days, and either at the item's own warning or gone within 7 days at that pace. Order enough
  for 1 week, 2 weeks (default) or a month, less what is on an order of the last 14 days (with Loyverse, an order here stays open until someone
  records its delivery, "Stock added in Loyverse" below). An order goes to one supplier, so the pop-up opens on what usually comes from the order's supplier,
  or else from the one with the most low items; the others are in its "Usual supplier" list.
  An item that sold out counts the 30 days up to its last sale; with no sale known, 1 is ordered.
- **A generic is one entry** (its generic name on top, its brands below with what each cost last), as customers take whichever brand is there. Stock, sales and
  what is on order are those of all brands together, the warning is the highest one. The brand that sells best is chosen, another can be. See "Generic name and brand".
- Since when an item is sold out: its last sale, or `Product.SoldOutUtc` when later. The Loyverse sync fills that one with the time Loyverse's count last moved, as it only
  gives 31 days of sales; an item it never had stock of (the count "moved" when the item was added) has none. Migration `AddProductSoldOutUtc`.
- The order form's line is `PurchaseOrderLine`, which draws itself again only when it changed: a low stock order can have 200 of them.
- All online only, like creating an order (Stock watch offline: the dashboard's last saved copy).
  Tests: `BlazorPurchaseOrderTests`, `LowStockOrderTests` (E2E), `LowStockTests`.

### Generic name and brand (`GenericNames` in Mercurius.Shared, `GenericNameFields`)

- `Product.GenericName` ("Losartan 50mg", with strength and form) and `BrandName` ("Natrasol"), next to the item's name, which stays Loyverse's. Null: nobody has
  said; "": somebody emptied it. Only shown for businesses with `BusinessTypeInfo.GenericNames` (pharmacies).
- **They come from the item's name** and follow it when it changes, until somebody types something else: `GenericNameFields.FollowName` in the Loyverse sync, the
  CSV import and the product API. In a category with "generic" in its name they are taken out of it ("Losartan 50mg (Natrasol)"). In any category, a brand whose name
  doesn't say what is in it gets that from `KnownBrands`: `Branded` (Atenurix is febuxostat; strength and form are read from the item's name) or `Items`.
- **What is in a brand was looked up** at the Philippine FDA, MIMS Philippines, the makers and Philippine pharmacies. Look one up, never guess: Com-B Forte has
  paracetamol in it, and Bactidol Extra is something else than Bactidol (`Others` stay empty). An addition there is filled in at the next start (`FillInAsync`); a
  correction isn't, as an item with the old text counts as typed: correct it on the item too.
- Some starter categories have a field of their own for it (`GenericNames.CategoryField`), which the product form shows instead; saving keeps it on the item as well.
- `GenericNames.Key` says whether two generic names are the same drug, strength and form, however they are written. Abbreviations and misspellings that the
  shop uses are in `SameWord`; for any other, correct the generic name on the item. Branded items are never counted together, even with a generic name typed.
- **Every box that searches for items finds the brands of a typed generic**: "febuxostat 40" finds Atenurix 40mg. The rule is `GenericSearch` in Mercurius.Shared: each
  typed word begins a word of the item's name, generic name or brand, in any order, or of what else that is called ("vitamin c": ascorbic). The server
  (`ProductTextSearch`) and the device's own catalog (`DeviceCatalog`, offline) both go by it, so **a new box uses those two**, and `<ItemOption>` or `<GenericLine>` to
  show why an item was found. First come the items with the text in their own name, SKU or barcode, then the other brands, then mixtures; Products keeps its own sorting.
- Migration `AddGenericAndBrandName`. Offline: edits queue like the rest of the item, and the search works in Sell, Products, the stock count and adjustments.
  Tests: `GenericNamesTests`, `LowStockTests`, `GenericSearchTests` (unit and E2E), `LowStockOrderTests` and `LoyverseSyncTests` (E2E).

### The product page, partial edits and who sees a cost (`ProductPage`, `ProductForm`, `ProductDraft`)

- **One page** shows and edits a product (`/products/{id}`, also `/products/new`; the old `/products/{id}/edit` opens the same). `ProductForm`
  has the fields and greys out what the person may not change (`LockUnless`). `ProductDraft` holds what was typed next to what was loaded: it
  says what changed and makes the request. Saving stays on the page; leaving with something typed asks first.
- **Permissions** (`ProductAccess` in `Access.cs`): `PRODUCTS_EDIT` is the whole product, cost included. Parts of it for staff:
  `PRODUCTS_EDIT_DETAILS` (name, barcode, category, usual supplier, description, remarks, low stock warning) and `PRODUCTS_EDIT_PRICE` (the sale price only).
  They save through `PUT api/products/{id}/details`, which holds only what changed, so nothing they can't see or change can be cleared.
  `PRODUCTS_SAVE_BARCODE` is less than that: a barcode for an item that has none (Barcode scanners, below).
- **A typed sale price reaches the batches** (`BatchPricingService.RepriceAsync`): the batch being sold and the others at its price get the new
  one, a later delivery at another price keeps its own. On the product alone, the next sale would put the old price back. A full edit does this
  only when `CurrentSalePrice` differs from `BaseSalePrice`, the price that was on the screen; older app builds don't send that one.
- **Cost and markup** are only for `CostAccess.SeesCost` (`PRODUCTS_INDEX_SHOW_COST` or `PRODUCTS_EDIT`). For anyone else the server leaves them
  out of products, batches and purchase orders, and the pages don't show them either, since a device can hold older saved data. **Anything new
  that returns a cost must check it.** An order line by someone who can't see costs gets the item's cost from the server (`HiddenCosts`), or keeps
  the one it had. Received shipments have their own permission (`SHIPMENT_VIEW_COSTPRICE`); reports and history need `PRODUCTS_INDEX_SHOW_COST`.
- With Loyverse connected (`SyncsFromLoyverse`) the page says that its next sync puts Loyverse's name, price and so on back.
- Migration `AddStaffProductPermissions` (`Migrations/Data/StaffProductPermissions.cs`): the owner's roles get all of it. In DM's business there is
  also "Senior Staff" (Staff plus the parts above and "Adjust stock"), given to Ghen, and Staff loses shipments, because those show costs.
- Offline: edits queue. Tests: `ProductAccessTests` (E2E), `ProductDraftTests`, `ProductEditingTests`, `StaffProductPermissionsTests`.

### Barcode scanners (`ScanListener`, `wwwroot/js/barcodeScanner.js`, `ScannedCode`)

A USB or Bluetooth scanner is a keyboard: it types the code within a few ms per character, then usually presses Enter. `barcodeScanner.js` knows it
by that speed (the keys' own `timeStamp`), so a scan is taken **wherever the cursor is** and never stays behind in the box that had it.

- **A page or window that takes scans has a `<ScanListener T="..." Find="..." OnItem="..." />`** (in a window, inside `DialogContent`): Sell, Products,
  the purchase order form, Receive Shipment, New wholesale order, Monthly Stock Count, New Adjustment and the dashboard's Quick order. The window in
  front gets the scan; if it has no listener, the person is asked to close it and nothing is added behind it. A form's box for the barcode itself
  has `data-scan="field"` and gets the code. On every other page the scanner just types.
- Scans are dealt with one after another, however slow the answers. What must not overtake them waits for `Finished` (Charge does).
- **The first 3 characters reach the page** before it is clear who is typing, and are taken out again. `MudAutocomplete` only hears of them when it
  was a person, and keys for a `MudSelect` are held back: it goes to the entry that starts with what is typed, which used to change the supplier.
  Anything else that reacts to a key at once needs the same care.
- **Only the whole code counts** (`ScannedCode`; `WithCode` for the database, `findProductsByCode` in offlineStore.js): the item with that barcode, else
  with that SKU, never a part of one. A 12-digit code and the same one with a 0 in front are one barcode. The product searches take it as `?code=`.
  When several items have it, `SameBarcodeDialog` asks which one.
- `TillCatalog` (Sell, Products, the window below) asks the device's catalog first, so a scan doesn't wait for the connection, and the server only
  about a code the device doesn't know.
- **A barcode no item has yet** opens `UnknownBarcodeDialog`: the person picks the item once and it is saved there (`PUT api/products/{id}/barcode`).
  `PRODUCTS_SAVE_BARCODE` (Staff has it) only gives a barcode to an item without one; replacing it takes `PRODUCTS_EDIT_DETAILS`. Refused when another
  active item has that code. An item has one barcode.
- **The Loyverse sync** keeps a barcode saved here while Loyverse has none for the item, and replaces it with Loyverse's own when it has. So one that is
  removed in Loyverse has to be removed here too. Nothing is sent to Loyverse.
- **Stock count**: a scan puts the item on top with the cursor in its count, and saves what was typed for the item before. A number as long as a
  barcode isn't accepted as a count.
- Offline: Sell, Products, the stock count and adjustments look in the device's catalog, and a barcode saved then waits in the Outbox while this
  device knows it already. The other pages say that the item couldn't be looked up.
- Tests: `BarcodeScannerTests` (E2E; `Infrastructure/BarcodeScanner` types like one. Typing in a test without a `Delay` and Enter right after it is a
  scan, too), `ScannedCodeTests`, `ProductEditingTests`, `LoyverseSyncTests`. Migration `AddSaveBarcodePermission`. Not tried with a real scanner or on
  Android yet.

### Adjust stock and Stock Approvals (`StockChange`, `StockChangesApiController` at `api/stock-changes`, `/stock-approvals`)

- "Adjust stock" on the product page (`ProductStock`, `StockChangeDialog`): the new stock and a reason. With `ADJUSTMENTS_CREATE` or
  `ADJUSTMENTS_APPROVE` it is an `Adjustment` at once. With only `ADJUSTMENTS_REQUEST` (staff) it is a `StockChange`, which moves nothing until someone
  with `ADJUSTMENTS_APPROVE` approves it under Inventory → Stock Approvals; the bell and the approver's phone say that it waits, the bell also tells whoever asked
  what was decided (next section). Approving makes the adjustment, recorded by whoever asked and approved by whoever approved.
- It holds the **difference**, not the new stock, so what was sold while it waited stays sold. The list shows the stock before and after, and says so
  when it moved since. It is decided once (a second decision is 409); whoever asked can take it back.
- The reasons are the business's own, without those the app writes itself (`OwnReasons`: add any new one there), plus a built-in "Stock correction".
- With Loyverse connected the next sync puts Loyverse's count back; the dialog says so.
- Offline: asking is queued, and its `Idempotency-Key` keeps a resend from counting twice. Approving, declining and taking back are online only.
  Migration `AddStockChanges`. Tests: `ProductAccessTests` (E2E), `ProductEditingTests`.

### Notifications: the bell and phones (`Services/Notifications`, `NotificationsApiController` at `api/notifications`)

- **The bell** (`Bell` on the server, `BellState` and `Layout/BellMenu` on the device) lists what waits for this person, by their permissions: stock
  changes, submitted stock counts and purchase orders (of the last 30 days) to approve, a Loyverse sync that has failed for an hour, what is
  running low, and for whoever asked, the answers of the last 3 days. **Nothing is stored**: it is worked out from the records each time, so
  what someone else dealt with is gone from every bell. **Something new in it = a few lines in `Bell.GetAsync`**, looked up only with the permission.
- Open apps ask every 2 minutes with their connection check (`SyncService.CheckBellAsync`), and when it is opened (`fresh=true`). Keep it cheap: what
  takes longer is cached per business (low stock, 15 minutes). The number counts what waits; an answer counts until the bell was opened
  (remembered on the device), what is running low never does. Offline it keeps the last list.
- **On phones** (Web Push; only a stock change that waits for approval, so only for `ADJUSTMENTS_APPROVE`): turned on per device under Account settings →
  Notifications on this device (`DeviceNotifications`, `NotificationSettings`), with a test button. An iPhone only allows it for Mercurius on its
  Home Screen (iOS 16.4). Not in the installed Windows and Android apps.
- `StockChangeAlerts` sends in the background, so whoever asks never waits: the first at once, those of the next 5 minutes together
  (`Notifications:TogetherSeconds`), and nothing when it has been dealt with. `PushClient` talks to the browser makers' services and to no other
  address; `WebPush` is the encryption and signing (RFC 8291, 8292), without a library. The key is made on first use (`App_Data/notification-key.txt`).
- A device (`NotificationDevice`) belongs to who turned it on: signing out, someone else signing in there, a new password or deactivating ends it.
- Another thing worth a phone alert: like `StockChangeAlerts`, saying what the bell says. Only what someone else waits for.
- Tests: `NotificationTests` (E2E with a stand-in push service, `FakePushService`), `BellTests`, `PushTests`. Online only.

### Monthly stock count (Inventory → Monthly Stock Count, `/stock-count`, `StockCountApiController`)

One `StockCountSheet` per tenant per month (`Period` "yyyy-MM"), with one `StockCount` line per product.
**Draft** (staff with `STOCK_COUNT` enter what is on the shelf; each count saves as entered, entering it again
replaces it, so they can stop and come back) → **Submitted** (locked) → **Approved** by a user with
`STOCK_COUNT_APPROVE` (grant it to e.g. a "Store Owner" role in Roles), which only then turns each difference into an
adjustment, reason "Monthly stock count" / "Monthly stock count (decrease)" (created on first use), via
`AdjustmentService`, in one transaction. Or the approver sends it back to Draft with a note.

- The line keeps the system's stock **when the count was saved** (`SystemQuantity`) and its `Difference`; approval
  applies that difference, so sales between counting and approval don't distort it.
- Staff count blind: system stock and differences are only returned to approvers (or once approved).
- Uncounted items keep their stock. `?month=yyyy-MM` opens a month; approvers land on a submitted one.
- Offline: saving/removing a line is in `OfflineWriteHandler.Allowed` (sets a value, safe to resend); search falls
  back to the device catalog. Submit/approve/send back are online only. A queued line for a month that got
  submitted meanwhile is refused (409) and shows in the Outbox. Tests: `StockCountTests`.

### Supplier price comparison (Reports → `/reports/supplier-prices`, `ReportsApiController`)

There is no supplier price list in Mercurius, so a supplier's price for an item is derived from purchasing history:
the unit cost on its latest **Received** shipment line, replaced by a purchase order's `EstimatedUnitCost` when the PO
is newer (shown as "PO <date>"). `GET api/reports/supplier-prices?months=N` (0 = all time) returns every priced item
once; search, category, supplier choice, low-stock and "2+ suppliers" filters, sorting, CSV and print run on the page.
"Last bought" = supplier of the most recent delivery; "saving" = its price minus the cheapest. Permission
`REPORT_SUPPLIER_PRICES`. Offline: read-only, works from the worker's saved copy once opened online.

### Item history and sales reports (`ProductHistoryService`, `SalesReports`, `SalesReportsApiController`)

- **Item page History tab** (`products/{id}?tab=history`, `ProductHistoryTab.razor`, `GET api/products/{id}/history`,
  permission `PRODUCTS_INDEX`): sales (cancelled ones dimmed), refunds, adjustments, received deliveries, purchase
  orders, hand-added batches and edits, newest first, filter by kind and dates, paged 50 at a time. Built from existing
  rows, nothing new is stored. A refund's restock adjustment is folded into the refund; a delivery's batch into the
  delivery. Edits come from `AuditLog` (Product rows), ignoring stock/version/timestamp-only changes (every sale
  updates the product row); cost changes only for `PRODUCTS_INDEX_SHOW_COST`.
- **Reports → Item sales history** (`/reports/item-sales?productId=&range=`) and **Top-selling items**
  (`/reports/top-items`), both `REPORT_SALES` (CSV/Print need `REPORT_SALES_PRINT`). Counted by sale date in the
  viewer's time zone (`from`/`to` + `utcOffsetMinutes`), cancelled (`Deleted`) sales left out, all branches; refunds
  are taken off the sale they belong to, whenever made. Cost/profit only with `PRODUCTS_INDEX_SHOW_COST`.
  Shared bits: `DateRangePresets`, `Layout/ReportDateRange`, `Layout/ReportTile`, `ReportCsv`, `.rep-*` in app.css.
- Offline: read-only GETs, served from the worker's saved copy once opened online. Tests: `ItemHistoryAndSalesReportTests`.

### Dashboard day view (Sales overview widget, `DaySalesSummary.razor`, `GET api/dashboard/day`)

The Sales overview widget opens on today and steps back/forward a day at a time (never past today): net sales,
profit (only with `PRODUCTS_INDEX_SHOW_COST`) and receipts, each against the day before, sales by hour, and the
items sold (only with the "Items sold today" widget permission), then this month / last month. Counted like
Loyverse so DM can compare: net sales = what the day's sales charged after discounts minus refunds *made* that day;
profit = net sales minus cost (refunded cost added back). Checked against the real shop (16 Dec: 107 receipts,
₱11,272.20, profit ₱2,924.62, same items and hourly bars as Loyverse). DM didn't want average sale. Offline: a day
opened online once is served from the saved copy. Test: `DashboardTests.Dashboard_SalesOverview_StepsBackThroughDays`.

### Discounts (Settings → Discounts, `/discounts`; "Add discount" on the Sell page)

- **Setup** (`DiscountsApiController`, permission `CONFIG_DISCOUNTS`, online only): name (unique per business), percentage or
  fixed peso amount (`Discount.IsPercentage`, `Value`), active or not; never deleted. Checks shared by form and server:
  `DiscountRules`. An edit sends the `Version` it loaded; a stale one is refused (409).
- **On a sale** (`TicketDiscountDialog`; anyone who can sell; web till only, not wholesale): on the whole sale (items added
  later get it too) or chosen items; an item has at most one, its own winning over the whole sale's. A fixed amount is taken
  **once** and shared between its lines. `SaleDiscounts.Split` (Mercurius.Shared) does the arithmetic for both ticket and
  server; don't work it out anywhere else. Checkout refuses a discount changed or switched off since (409 with the current
  ones, same as a price change); an offline sale keeps the discount it was given.
- **Stored** on each line: `InvoiceItem.CustomTotalPrice` = what was charged, `DiscountName` = name and rate at the time
  ("Senior (20%)"), `DiscountId`. **Any sales figure must use `CustomTotalPrice ?? SalePrice × Quantity`** (0 is a real
  value: a 100% discount), and a refund gives back that divided by the quantity.
- Loyverse sales carry the discounted amount but no name, so they show as "Discount".
- A discount is a plain percentage off the VAT-inclusive price: Senior/PWD VAT exemption (price ÷ 1.12, then 20% off) isn't handled.
- Offline: `SyncService` keeps `api/sales/discounts` saved along with the till catalog. Migrations `AddDiscounts`,
  `AddInvoiceItemDiscount`. Tests: `DiscountTests`, `SellingTests`.

### VAT (Settings → Tax, `/tax`, `TaxApiController` at `api/admin/tax`, permission `CONFIG_TAX`)

The business is VAT-registered and its prices are VAT-inclusive, so VAT is **display only**: `Vat.Included` (Mercurius.Shared) works it
out of what was charged after discounts and refunds (`net × rate / (100 + rate)`); never add it to a price. `Tenant.VatRate` (12)
and `Tenant.ShowVat` (on) are per business. Item sales and Top-selling items show it on screen, CSV and print; the server sends
`VatRate` in the report and in `api/account/me` for receipts (0 = hidden), so a saved copy opened offline shows it too. Changing the rate restates past dates as well.
Every sale is treated as VATable: VAT-exempt medicines and Senior/PWD sales aren't told apart. The setting is online only.
Migration `AddTenantVat`. Tests: `DiscountTests.Tax_*`, `SellingTests.Vat_*`.

### Cash drawer and GCash (Sales → Cash & GCash, `/gcash`, `GCashLedger`, `GCashApiController` at `api/gcash`)

What the branch's cash drawer and GCash wallet should hold, so the owner can compare it with the real money.

- **Nothing derived is stored.** `GCashLedger.Day` works each balance out live: the account's last **Check** (`GCashEntry`), plus every
  receipt, refund and entry after it. Earlier receipts don't count. GCash = paid by GCash minus cash-ins; drawer = paid in cash minus
  cash-outs. A refund goes back the way the sale was paid. Wholesale is left out. `Invoice.GCashAmount` is the GCash part of a split
  Loyverse receipt (null: `PaymentMethod` says it all).
- **Cash-ins and cash-outs are products** (`Product.GCashKind`: 1 cash-in, 2 cash-out, 3 fee; set on the product form, or recognised by
  name in the Loyverse sync, `GCashItems.FromName`). On the Sell page the amount is typed, the fee comes from the fee table
  (`GCashFeeBrackets`, a fixed fee per amount bracket), one per ticket; a cash-in is paid in cash, a cash-out by GCash. They have no stock,
  cost or discount. **The amount isn't a sale, only the fee is: any new sales figure must read lines through `GCashLedger.SaleLines`.**
- **Entries** (`GCashEntryKinds`; `Account` = GCash or Drawer): `Check` sets the balance (the starting amount, or a new one),
  `Count` only records the difference, `BankDeposit`, `Withdrawal` (owner), `TakenOut` (other), `TopUp` (owner; `FromOther` = paid for
  from the other account, which goes down). None of them touch sales or profit.
- **Who may** (`GCashRules.MayRecord`, enforced by the API): `GCASH` opens the page and counts; `GCASH_SET_BALANCE` sets the amounts;
  `DRAWER_WITHDRAW` records money out of the drawer (staff take it to the bank); `GCASH_OWNER_MONEY` everything else; `GCASH_MANAGE`
  edits fees and cancels entries. Nobody else can cancel, not even who recorded it, and a cancelled entry stays listed
  (`IsActive = false`, `CancelledBy`). Migration `AddGCash` grants all of them to the Administrator, Owner and Store Owner roles, and
  `GCASH` + `DRAWER_WITHDRAW` to roles named Staff.
- **Bank deposits** (`/gcash/deposits`): by month, to compare with the bank. **Dashboard widget** `CashWidget`: both balances, and
  "Set amount" (the same dialog) for `GCASH_SET_BALANCE`. "Get latest" on the page runs the Loyverse sync without `CONFIG_LOYVERSE_SYNC`.
- Offline: entries queue (`POST api/gcash/entries`, once per SyncId, at the time they were made); balances show the last saved copy; fees,
  cancelling and the Loyverse fetch are online only. Tests: `GCashTests` (unit and E2E), `LoyverseSyncTests`.

### Customer receipt (`SaleReceipt` in Mercurius.UI, `mercuriusPrint.printReceipt`)

"Print receipt" is on the empty ticket after a sale (the last sale only) and on the invoice page (not for cancelled sales). It is
built on the device, from the ticket or the invoice, so the till prints offline too (the number is given once the sale is sent).
Printing goes through the browser's print window to whatever printer the device has: DM's is a 58 mm Bluetooth Xprinter (Windows
driver, or a print-service app such as RawBT on Android). The width follows the chosen paper: 46 mm on 58 mm paper, 70 mm on 80 mm.
Business, branch, address and phone come from the tenant and its branch (Settings → Locations). It says it isn't a BIR invoice:
Mercurius isn't registered with the BIR, so don't drop that line. Not available inside the installed Windows app yet.

### Concurrent updates (`IVersioned`, `ConcurrencyRetry`)

`Product`, `MedicineBatch` and `Invoice` carry an int `Version` concurrency token that
`MercuriusDbContext.SaveChanges` raises on every update. If two requests change the same row at once,
the second `SaveChanges` throws `DbUpdateConcurrencyException` instead of overwriting the first (two
tills selling the last unit, a double-clicked refund or wholesale payment).

- Controllers that change stock, batches or payments run through `ConcurrencyRetry.RunAsync`, which
  discards the failed attempt (`IUnitOfWork.DiscardChanges()`) and runs the work again from the top (up
  to 4 attempts) — so the work must be safe to re-run from scratch (check state again, no side effects
  outside the transaction). What still fails reaches `ExceptionHandlingMiddleware` as a 409 with a
  plain message (the Sell page shows it; an offline sale stays queued and retries).
- After **any** failed `SaveChanges` that a caller catches and carries on from, call
  `IUnitOfWork.DiscardChanges()` (a rolled-back transaction already does): the failed entities stay
  tracked and the next save re-attempts them, so one bad row would fail every row after it. The CSV
  import and mobile product push do this.
- Rows loaded and saved within one request never conflict with themselves; only another request's
  write in between does.

### Sign-in, deactivation and rate limits

- Both password sign-ins (web form and `POST api/auth/login`) go through
  `MercuriusSignInManager.CheckPasswordSignInAsync`: wrong passwords count towards the 5-attempt /
  15-minute lockout, and a deactivated user (`MercuriusUser.IsActive = false`) is refused — only after
  the password is right, so "deactivated" can't be used to probe accounts.
- **Usernames without an email** (`SignInNames` in Mercurius.Shared): staff can sign in as `business\username`
  (`pnbmexico\ghen`; `/` works too, any case). `Tenant.SignInName` is the business half, unique across the system, made
  from the business's name when a tenant is created and changed by the platform admin on Settings → Tenants (which renames
  every username in that business; tenants from before have none until it's set). The whole string is the Identity
  `UserName`, `Email` is null: show people with `MercuriusUser.GetSignInName()`, never `Email` alone, and look up what was
  typed with `MercuriusSignInManager.FindUserAsync`. Last names are optional. Online only. Tests: `UsernameSignInTests`.
- Deactivating (or resetting a password) changes the user's security stamp. Browser sessions are
  re-checked against it every 5 minutes; mobile JWTs carry it as the `sstamp` claim and
  `JwtBearer.OnTokenValidated` (Program.cs) rejects a token for an inactive user or a changed stamp.
  Tokens issued before this existed have no stamp claim and are only checked for the user being active.
- `GlobalLimiter` (Program.cs) allows 10 sign-in POSTs per minute per client IP on `/account/login` and
  `/api/auth/login` (loopback exempt, for local runs and the E2E suite). Other endpoints are unlimited;
  the named "fixed"/"sliding" policies defined there are not attached to anything.
- **Temporary passwords** (`MercuriusUser.MustChangePassword`): adding a user (Settings → Users) or an admin
  password reset ticks "ask them to choose their own password" by default. The flag becomes the
  `must_change_password` claim; while it's there `MustChangePasswordMiddleware` answers 403 to every API except
  `api/account/me`, `api/account/change-password` and `api/auth/*`, and `MainLayout` shows only
  `Layout/ForcedPasswordChange` (no sidebar, no outbox sync). Changing the password clears it (web: cookie reissued;
  app: `IAppHost.RenewSignInAsync` signs in again, since the stamp change ends its token). The forms show the temporary
  password and prefill `TemporaryPassword.Default` (DM's choice), which `UsersApiController` accepts despite the password
  rules only while it must be changed. Online only. Tests:
  `StaffPasswordTests`.
- **Password screen background** (Settings → Appearance, `/appearance`, `AppearanceApiController` at
  `api/admin/appearance`, permission `CONFIG_APPEARANCE`, online only): per business, a ready-made background
  (`WelcomeBackgrounds` keys, drawn by `Layout/WelcomeBackdrop`) or its own photo (kept in its `ProductImageStore`
  folder). Stored on `Tenant` (`WelcomeBackground`, `WelcomePhotoFilename`), sent with `api/account/me`. Only behind
  "Choose your own password": the sign-in page can't know the business yet. Tests: `AppearanceTests`.
- **Saved users and PIN** (`SavedSignIns`, `/account/login`; the app's `AppLogin.razor` mirrors it): the sign-in page
  opens on the people who signed in on this device with their password (picture or initials), then PIN or password with
  icons to switch; `?view=form` is the username/password form, also shown when nobody is saved. The web keeps the list in
  the encrypted HttpOnly cookie `.Mercurius.SavedUsers`, the app one token per person in its SQLite settings. **A PIN is
  only accepted with that proof**, never on a device they haven't used their password on. The proof carries the security
  stamp, so a changed password is needed once per device before the PIN works again. `MercuriusUser.PinHash` is hashed,
  then encrypted; `PinFailedCount` is raised before each check (atomic) and at 5 only the password works, which clears it.
  An admin password reset removes the PIN. Set in Account settings with the current password (`PinRules`, 4-6 digits,
  `api/account/pin`); app endpoints `POST api/auth/pin` and `api/auth/saved-users`. Signing in is online only.
- **Staff photos** (`StaffPhotos`, `MercuriusUser.PhotoFilename`, in the business's `ProductImageStore` folder): uploaded by
  the person (Account settings, `api/account/photo`) or an administrator (Settings → Users → Photo, `api/users/{id}/photo`);
  shrunk to 480 px on the device, 512 KB max. Show people with `<PersonAvatar>`. Online only. Tests: `SavedUserSignInTests`.
- Non-development requests outside `/api` are redirected to HTTPS (`/api` is left alone so apps built for
  http:// keep working). The mobile app targets `https://` (`ApiConfig.LiveBaseUrl`) — apps need a new
  release to use it.

### Wholesale module (`WholesaleApiController`, `/wholesale`)

A separate screen from the POS Sell page, with its own permissions: `WHOLESALE_INDEX` (list),
`WHOLESALE_VIEW` (order details), `WHOLESALE_CREATE` (new order), `WHOLESALE_RECORD_PAYMENT`
(record a later payment). `WHOLESALE_DELETE` predates the module and is unused: wholesale orders
are financial records, and refunds go through the usual invoice refund flow.

- **Pricing**: `Product.WholesalePrice` (nullable, set on the product form) is charged per unit.
  A product without one falls back to its retail price, and the order form says so on that line.
  The wholesale price is flat. FIFO batches only carry the retail price, but the line's cost and
  stock still come from the batch it's drawn from.
- **Storage**: a wholesale order is an ordinary `Invoice` with `SourceChannel = "Wholesale"`, a
  `WS-` invoice number and `InvoiceItem.IsWholeSale = true` on every line. So it counts in sales,
  the dashboard and the Invoices list like any other sale. A customer is required.
  `InvoiceItem.WholeSaleId` is a leftover from an older version and is unused (the old
  `BulkPackages` table, and the never-written `ItemMovements` table, were dropped in 2026-12).
- **Credit**: an order can be sold with nothing or part paid up front. Its status follows the
  payment: `Completed` (shown as Paid), `PartiallyPaid` or `DeferredPayment` (shown as Unpaid).
  An optional due date makes an unpaid order show as Overdue once it passes. Recording a payment
  adds to `Invoice.PaidAmount`. There's no separate payment ledger; the audit trail records each
  change.
- **Stock**: deducted exactly like a POS sale, through `SaleRecorder` (FIFO batch,
  product stock, zero-stock audit log), which `SalesApiController` and
  `SyncController.PushInvoices` also use.
- **Web only, for now.** The mobile app (`Mercurius.Mobile`) doesn't sell wholesale.
  `WholesalePrice` isn't in the product sync DTOs, and the Receipts page shows a pulled wholesale
  order as "Earlier sale", because `ReceiptRow.SourceDisplay` doesn't know the `Wholesale`
  channel. Worth revisiting later whether wholesale belongs in the native app too. If it does,
  that means the sync DTOs, local DB schema, an order screen and a new app release.

### Audit trail (`AuditLog`, Settings → Audit Trail)

Every insert/update/delete through EF is recorded automatically by
`Mercurius.Repo/Repositories/Auditing/AuditSaveChangesInterceptor` (registered per-request in
`Program.cs`'s `AddDbContext`) — no controller needs to remember to log. Each row carries who
(user id/email), branch (the mobile device's clinic via `X-Location-Id`, else the user's
`UserCurrentLocation`), source (Web/MobileApp/Api/System), device (mobile `X-Device-*` headers),
IP, user agent, request path, and a request id (`TraceIdentifier`, so all rows from one sale can be
pulled up together), plus a JSON diff of what changed (secrets masked). Updates that change no
values are skipped; `IsActive` true→false is labeled `Deactivated` (this codebase soft-deletes).
Things with no EF write of their own are logged explicitly via `IAuditLogger`: web/Blazor/mobile
sign-in (success, failure, lockout) and sign-out, starting a CSV import or a Loyverse sync by hand, downloading
an app, a database backup or the server's log, and clearing that log (raw SQL and `ExecuteUpdate`/`ExecuteDelete`
bypass the interceptor, so code using them must log explicitly).
`AuditLog` is intentionally *not* `ITenantScoped` (failed sign-ins for unknown emails have no
tenant); `AuditTrailApiController` filters by tenant explicitly. Viewing is gated by the
`ADMIN - Audit Trail` permission, grantable/revocable per role in Roles management. Reads are not
audited.

### The server's log (`Services/Logging`, Settings → Logs)

What went wrong or happened on the server, as the audit trail is about who changed what. Everything written to an `ILogger` ends up in it:
write to one, never to the console or a file, and log every exception that is caught and not passed on.

- **Where it is kept is a setting**, `Logs:Store` in appsettings (read at start): `File` (default: a file a day of JSON lines in `Logs:Folder`, or `logs/` next
  to the app), `Database` (a table `LogEntries` in Mercurius's own database, which the store makes itself, not a migration) or `Sqlite` (`log.sqlite` in that
  folder). `Logs:KeepDays` (30). **Another kind = a class of `ILogStore` and a line in `LogStores`.** A store never writes to an `ILogger` itself.
- `AppLog` saves in the background, twice a second at most, so nobody waits for it. When the store fails, entries go to the files instead.
- **Requests** (`RequestLogMiddleware`): what changed something or took over 3 seconds (Information), what was refused, with the reason the person was
  given (Warning; a 401 is Information), what failed (Error). Reads are `Debug`, off by default. Personal data stays out: no query strings, no bodies.
- **Errors on people's devices** (`DeviceErrors`, `DeviceErrorReporter`): a page or script that breaks is saved on the device and sent to `POST api/device-log`
  once there is a connection; it is listed as "Browser" or "App".
- `RequestId` is the audit trail's `CorrelationId`, so what a request changed can be looked up there.
- `LogStartsAndCrashes` records each start (with the version and where the log is kept) and an error that stops Mercurius.
- The page covers every business, so it needs `ADMIN_SERVER_LOGS` (`Database Administrator` only). Tests: `LogStoreTests`, `RequestLogTests`, `AdminToolsTests`.

### Multi-tenancy: several businesses on one system (`MULTITENANCY_ARCHITECTURE.md`)

One database; every business row is `ITenantScoped` (`TenantId`), filtered by an EF global query filter
(`MercuriusDbContext`). A business (Tenant) has many branches (`Location`); the catalog, customers and
suppliers are shared by its branches, sales/adjustments/shipments record their branch. The platform admin
(`IsPlatformAdmin`, the seed admin) creates businesses under Settings → Tenants (`PlatformAdminApiController`,
`TenantProvisioningService`; the first admin can be given a temporary password).

- **Writes can't cross businesses.** `MercuriusDbContext.CheckTenantReferences` refuses any save where a new or
  changed foreign key on a tenant row points at another tenant's row (`CrossTenantReferenceException`, answered
  400 by `ExceptionHandlingMiddleware`). New tenant rows with `TenantId` 0 (children added through a parent's
  collection) take the current tenant on save. Still check ids from requests with a tenant-filtered lookup for a
  friendly message.
- **Unique numbers are per business**: `(TenantId, InvoiceNumber)`, `(TenantId, SyncId)` on Product, Invoice,
  InvoiceItem, ShipmentArrival (migration `TenantScopedUniqueNumbers`). Two Loyverse shops share receipt numbers.
- **A new tenant's address and contact number** also go on its first branch (address line 1, phone), which is what receipts print.
  After that they are separate: editing the tenant doesn't touch its branches.
- **Branch**: `CurrentLocation.GetIdAsync` only ever returns one of the user's own tenant's branches (falls back
  to its first). The Loyverse sync and CSV import re-check the branch inside the job's tenant and refuse a job
  with no tenant.
- **Suspending a business** (`PUT api/platform/tenants/{id}/active`, Suspend on the tenant dialog): sign-in is
  refused (`MercuriusSignInManager`, after the right password), app tokens fail (`TenantStatus` in
  `OnTokenValidated`), and every user's stamp changes so browser sessions end within 5 minutes. A business with a
  platform admin in it can't be suspended.
- **Product photos** live per business outside wwwroot (`ProductImageStore`: `App_Data/ProductImages/<tenantId>/`,
  config `ProductImages:Path`), served by `ProductImagesController` (`/ProductImages/{tenantId}/{file}`) only to
  that business's users. Old photos in `wwwroot/ProductImages` are moved at startup (`MoveLegacyAsync`).
- **In-memory job state** (CSV import, Loyverse sync) is keyed or checked by tenant (`ImportJobTracker.Get(id, tenant)`).
- **Devices**: outbox entries carry `TenantId` and are only sent/listed while that business is signed in
  (`SyncService.MyOutboxAsync`); the till catalog is cleared when another business signs in on the device.
- Users (`MercuriusUser`) and `AuditLog` are NOT query-filtered: filter by `TenantId` explicitly.
- Tests: `MultiTenancyTests` (E2E, two businesses), `TenantIsolationTests` (unit).

### Repository pattern — controllers never touch `DbContext` directly

`IUnitOfWork` / `IRepository<T>` (in `Mercurius.Repo/Repositories/`) wrap `MercuriusDbContext`; controllers depend on `IUnitOfWork` (scoped per request), never the context. `IRepository<T>` covers standard CRUD/paging. For server-paged list endpoints behind the Blazor tables (server-side sort/filter/paging), the API controllers instead call `IUnitOfWork.Query<T>()` (returns `IQueryable<T>` straight off the `DbSet`) and compose `.Where()`/`.OrderBy()`/`.Skip()`/`.Take()` directly — this is the pattern to follow for any new paged list, mirroring `ProductsApiController.Get` as the reference implementation.

Nothing persists until `IUnitOfWork.SaveChangesAsync()` is called — every `AddAsync`/`UpdateAsync`/`DeleteAsync` call must be paired with an explicit save afterward.

### Database Backups feature is SQLite-only

`DatabaseBackupService` (a `BackgroundService` in `Mercurius/Services/`) takes a daily `VACUUM INTO` snapshot of the SQLite file and prunes anything older than `DatabaseBackup:RetentionDays`, hard-capped at 10 days. It's only registered as a hosted service — and the "Database Backups" sidebar link / page only reachable — when `DatabaseProvider` is `Sqlite`; there's no equivalent under SQL Server (shared hosting typically blocks `BACKUP DATABASE` at the OS level, and hosting providers manage their own backups anyway).

### Authorization is claim-driven from a single registry

`Mercurius.Common.ModuleRegistry` defines every permission as a `Pages.*` string constant, plus a `Modules` array listing all of them. The file lives in `Mercurius.Shared/Security/` (still namespace `Mercurius.Common`, and `Mercurius.Common` references `Mercurius.Shared`, so no `using` changed) so the Blazor client can build its UI from the same names. `Program.cs` turns that array into one ASP.NET Core authorization policy per entry (`options.AddPolicy(module, policy => policy.RequireClaim(...))`) and, at seed time, grants every one of them to each tenant's `Administrator` role except `ModuleRegistry.DatabaseModules` (Database Backups, Server Logs), which reach every tenant's data and belong only to the seeded `Database Administrator` role (`ModuleRegistry.DatabaseAdministratorRole`). Only a platform admin can grant or remove that role on a user (`UsersApiController`), or add those permissions to any role or edit/delete that role (`RolesApiController`); the seed admin (`SeedAdmin:Email`) is given both `Administrator` and `Database Administrator` on every startup; `Mercurius.Client/ClientServices.cs` registers the same policies client-side. Roles are per tenant (`MercuriusRole.TenantId`, see MULTITENANCY_ARCHITECTURE.md §3.4): each tenant has its own `Administrator`/`Manager`/`User` and custom roles, and the role query filter hides other tenants' roles, so role lookups by name resolve to the current tenant's. `Database Administrator` is the one platform role (`TenantId` null). Code that resolves roles without a tenant claim on the request (sign-in, seeding, provisioning a new tenant) must wrap the lookup in `ITenantScopeOverride.UseTenant(...)`, which returns a handle that restores the previous tenant when disposed. Adding a new protected page means: add the constant, add it to `Modules` and to `PermissionTree` (its place in the Roles screen's nested list), gate the API with `[Authorize(Policy = ModuleRegistry.Pages.X)]`, gate the Blazor page the same way, and give it a guarded entry in `Mercurius.Client/Layout/NavMenu.razor`. Deleting a role takes its permission rows with it (their foreign key is `Restrict` like every other, so the role can't go while they exist) and is refused with 409, naming the people, while anyone still has it.

### Blazor client (`Mercurius.Client`, served from the site root)

The web UI is a Blazor WebAssembly app (MudBlazor 9). It replaced the classic MVC site, whose
views, controllers, view components and webpack theme assets have been removed. The host
prerenders each page (`MapRazorComponents<App>().AddInteractiveWebAssemblyRenderMode()` in
`Program.cs`), then WebAssembly takes over. The sign-in, lockout, access-denied and error pages
are server-rendered components in `Mercurius/Components`. `Endpoints/LegacyRedirects.cs`
permanently redirects the old MVC URLs and the app's previous `/app/...` paths to the current
pages; add a rule there if you rename a route.

- **Auth**: no tokens. The browser already sends the Identity cookie to the same-origin `/api/*`
  controllers. Claims flow from server to client through
  `AddAuthenticationStateSerialization`/`AddAuthenticationStateDeserialization`. `CurrentUserState`
  holds the rest (tenant, current branch, branch list, whether backups exist): the server builds it
  while prerendering, and the browser re-fetches it from `api/account/me` when needed (see
  `ICurrentUserProfileSource`). Sign-in happens on `/account/login`.
- **Permissions**: pages use `@attribute [Authorize(Policy = ModuleRegistry.Pages.X)]`, the same
  policy their API enforces. `Routes.razor` shows `AccessDenied` to a signed-in user who lacks one
  (redirecting them to login would just loop). Pages serving two routes with different permissions
  (`/products/new` vs `/products/{id}`, `/purchase-orders/new` vs its `/edit`) check in code instead. Buttons for
  actions the role can't perform are hidden via `user.Can(...)` (`Access.cs`). The UI checks are
  cosmetic; the API is what enforces.
- **Roles without the dashboard** (`HOME_PAGE`, "Open the dashboard"): the page and `api/dashboard` need it, and the
  sidebar link is hidden without it. "/" is where every sign-in lands, so `Home.razor` sends such a user to
  `user.StartPage()` (`Access.cs`: Sell, else the first page the role has, else Settings) instead of "no access". The server does the
  same in Program.cs before preparing the page: a redirect during prerendering ends the request under the layout's running queries.
- **Links**: in-app links are relative (`products/5`) and resolve against `<base href="/">`.
  Anything served by the server itself (images, QR codes, file downloads such as `/Downloads/Windows`,
  `/api/admin/backups/...`, `/api/logs/.../download`) must be an absolute `/...` path with a full
  page load, so the browser fetches it instead of the Blazor router.
- **Buttons show they are working** (`Layout/BusyButton.razor`): use `<BusyButton>` instead of `<MudButton>` for
  any button with an `OnClick`. While the handler runs it shows a spinner and ignores further clicks (so a slow
  save, or a change waiting on the offline timeout, never looks like a dead button, and a double click can't
  send it twice). A page that already tracks `_busy`/`_saving` passes `Busy="_busy"`. Link buttons (`Href`)
  stay `MudButton`. Don't add new `MudButton`s with `OnClick`.
- **Fields are 16 px on phones and tablets** (one rule in app.css): iPhone zooms the page into any field with smaller text, date pickers
  and selects included, and leaves it zoomed. Don't give a field smaller text there.
- **Lists scroll, no pagers** (`Layout/InfiniteScroll.razor`, `Services/InfiniteScrolling.cs`): a server-paged MudTable
  keeps its one-page `LoadPageAsync` and goes through `InfiniteServerData<T>`
  (`ServerData="@((s, t) => _rows.LoadAsync(s, t, LoadPageAsync))"`, 50 rows a page, appended; any other reload starts
  over); a list the page has in full uses `ClientInfinite` (`Items="@(_more.Take(list))"`). Put `<InfiniteScroll>` under
  the table (IntersectionObserver, plus a "Show more" button). Don't add `MudTablePager`. Offline loaders are unchanged.
- **The open ticket** (`SellTicket` in Mercurius.UI) is not in the Sell page, so opening another page keeps it: items, discounts,
  customer and notes, for the person who made it, until it is charged, cleared or untouched for 8 hours. A copy on the device (the browser
  tab's `sessionStorage`, or the app's SQLite) brings it back after a refresh or signing in again, offline too. Anything new on a ticket
  goes in `SellTicket`, or it's lost on leaving. `SaleId` belongs to the ticket exactly as it is: any change renews it, a refresh doesn't, so
  one that is refreshed in the middle of a charge and charged again is still one sale. The payment window can't be closed or left while a
  charge is on its way. Links to the Sell page say `<SaleLinkText />`: "Continue sale" while a ticket waits. Tests: `SellTicketTests`,
  `SellPageTests`.
- **Sell ticket lines** open `TicketItemDialog` when tapped (the -/+/remove buttons on the line don't): SKU,
  barcode, category, stock, the count (-/+ or typed), price per item and line total. Changes only land on Apply;
  Remove takes the line off. Client-only, so it works offline.
- **Refund dialog** (`RefundDialog.razor`): a user with the `CONFIG_REFUND_REASONS` permission can add a reason
  from the dialog ("New reason", or straight away when there are none); others see a note to ask an
  administrator. Adding a reason needs the server's id, so it is online-only (the dialog says so offline); the
  refund itself still queues offline with an existing reason. Covered by `RefundReasonInlineTests`.
- **Refund whole sale** (`POST api/invoice-list/{id}/refund-all`, button on the invoice page; "Refund the rest"
  after a partial refund): everything still unrefunded, as one refund number with one reason, through the same
  `RecordRefundAsync` as a single-line refund (restock onto the sold batch, status re-derived). The client sends the
  quantities it showed; if they no longer equal what's left the server answers 409 and refunds nothing, so it is
  safe to queue offline (it is in `OfflineWriteHandler.Allowed`). Cancelled (`Deleted`) sales can't be refunded either
  way. A refund here of a Loyverse sale isn't sent to Loyverse (the dialog says so); a later Loyverse refund of the
  same lines finds nothing left and is skipped, and the stock sync settles stock to Loyverse's count, so nothing is
  counted twice. Covered by `RefundWholeSaleTests`.
- **Branch switcher** (top of the sidebar): `POST api/account/branch` updates
  `UserCurrentLocation` (only to a branch in the caller's tenant), then the page force-reloads so
  everything re-queries for the new branch.
- **Shared server logic**: `TenantProvisioningService` (creates a tenant, branch and admin in one transaction, so a rejected
  password no longer leaves an orphan tenant) and `AuditLogQuery` (audit trail filters) hold those
  rules — change them there, not in the API controllers that call them.

Gotchas hit while building it:
- **SQLite can't `ORDER BY` a `decimal` column** (`NotSupportedException`); SQL Server can, so it
  only fails locally. Cast the sort key: `OrderBy(p => (double?)p.CurrentSalePrice)`
  (`ProductsApiController`).
- **A `MudDialog`'s `TitleContent` isn't redrawn** when the dialog's own state changes (the title
  renders outside the component). Pass a title to `DialogService.ShowAsync` instead of building
  one after loading.
- **MudBlazor 9 `MudFileUpload`** uses `<CustomContent>` with `context.OpenFilePickerAsync`
  (not `ActivatorContent`), and shows a chip list of chosen files unless given an empty
  `<SelectedTemplate>`.
- **Background jobs have no signed-in user**, so the tenant query filter sees tenant -1 and hides
  everything. The CSV import captures the uploader's tenant and applies it with
  `ITenantScopeOverride.UseTenant(...)` on its own scope; do the same for any new background work.
- **E2E (`Mercurius.E2ETests/Tests`, including `Tests/Blazor`)**: `BlazorTestBase.GotoAppAsync`
  waits for `.page[data-interactive='true']`, which `MainLayout` sets once WebAssembly has taken
  over from the prerendered HTML. Waiting on `article.content` alone is a race: the prerendered
  page is visible but its buttons do nothing yet. It also has helpers for MudBlazor
  fields/selects/autocompletes. Fields that aren't `Immediate` only commit on change/blur, so use
  `FillFieldAsync` (fill, then Tab) rather than a bare `FillAsync`. MudTable's *header* row also
  has class `mud-table-row` — count body rows with `.mud-table-body tr.mud-table-row`. There is no
  self-registration page (the old `/Identity/Account/Register` redirects to sign-in), so the tests
  create a tenant's admin through Platform Admin.

### Names in the Settings lists

Categories, adjustment and refund reasons, suppliers and branches refuse a name already used in the business, any case, switched-off
ones included (`NameTaken` in each controller; names that were already doubled can still be edited). An adjustment reason that has been used can't
switch between adding and removing stock, and the only active branch can't be switched off. The till's category filter reads
`api/sales/categories`, which needs only `NEWSALE_CREATE`.

### Soft delete, not hard delete

"Delete" actions should set `IsActive = false` via `UpdateAsync`, not remove the row via `DeleteAsync` — this is the established convention for master-data APIs (e.g. `SuppliersApiController`, where deactivating is a `PUT` with `IsActive = false`). Some older controllers still hard-delete; when touching them, bring them in line rather than adding new hard-deletes. A model being soft-deletable requires an `IsActive` column — not every entity has one (e.g. `Color`, `Size`, `Location` currently don't).

`IRepository.DeleteAsync` does this by itself: an entity with an `IsActive` column is only deactivated. So "delete the old
rows and add new ones" leaves the old rows behind. Update rows in place, or filter on `IsActive` when reading.
(`UserDashboardLayout.IsActive` means "shown", so replaced rows came back as hidden and emptied the dashboard.)

### Startup seeding

`Program.cs`'s `SeedDataAsync` runs on every startup (idempotent — checks before creating): a one-time split of the old shared roles into per-tenant copies (`TenantRoles.SplitLegacyRolesAsync`, a no-op once done), the platform `Database Administrator` role, each tenant's fixed roles (`Administrator`, `Manager`, `User`), every non-database `ModuleRegistry.Modules` claim on each tenant's `Administrator` (removing any database claim it still has), the database claims on `Database Administrator` (Database Backups, Server Logs), a default `Address`/`ContactInformation`/`Location`, the admin user from `SeedAdmin:Email`/`SeedAdmin:Password` config, pharmacy reference data (`PharmacySeedData`: product categories, per-category custom fields, dosage forms), refund reasons for every tenant that has none to choose from (`StarterCatalog`), and `InvoiceStatuses` (from the `StatusCollection.InvoiceStatus` enum — `Invoice.StatusId`/`InvoiceItem.StatusId` are required FKs to this table; it was missing entirely until this was added, which meant creating any invoice on a freshly created database failed with a FOREIGN KEY constraint violation).

### Legacy artifacts — do not treat as current

The SQL dumps from the app's pre-EF Core versions (`Mercurius.Repo/DbCreateScripts/`, `Mercurius.Repo/Scripts/`) were removed in the 2026-12 cleanup; they are in git history if ever needed. `Properties/PublishProfiles/*.pubxml` and `site1.PublishSettings` are Web Deploy profiles for a site4now.net shared-hosting target.
