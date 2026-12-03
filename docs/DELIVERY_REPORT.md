# StockFlow Desktop delivery report

## 1. Completed features

Native WPF covers authentication, users and grants, catalog and partners, stock and warehouses, transfers, counts, purchasing, POS and sales orders, returns, payments, account balances, reports, documents, notifications, audit, company settings, and backup verification. Product, customer, supplier, and opening-stock imports have templates, row validation, and atomic posting. Code 128, EAN-13 and QR output is available as PNG or printable PDF labels.

## 2. Incomplete and unverified work

- Database restore uses the documented DBA workflow. The desktop performs backup and backup verification. Scheduling and retention belong to the SQL Server operator.
- Report and document files use the configured data and fixed layouts. Numbering uses a date prefix and unique order ID. Configurable numbering and receipt templates are future work.
- The desktop includes English and Turkish navigation and workflow controls. Some validation text, report headers, and platform dialogs still appear in English.
- Import previews cap files at 1,000 data rows. Standard grids page from SQL. Some aggregate reports retrieve a bounded result set before paging on the desktop.
- Setup compilation and local install/uninstall are part of the 1.0.0 release checks. Clean-machine acceptance, physical scanner and printer checks, and mixed-DPI monitor changes remain separate. The screenshot gallery includes three viewport sizes. [Development status](../DEVELOPMENT_STATUS.md)

## 3. Architecture

WPF and CommunityToolkit.Mvvm handle presentation and commands. The domain handles quantity, cost and monetary rules. Application contracts describe validation and role policy. Infrastructure owns the SQL transactions, database migrations, reports, exports and audit log. [Architecture and diagrams](ARCHITECTURE.md)

## 4. Database schema

SQL Server stores catalog, partners, warehouse balances, stock movements, trades, postings, account entries, users and grants, counts, transfers, operation keys, notifications, and audit events. Foreign keys, uniqueness constraints, indexed lookups and an inventory quantity check are in the migrations. [Database details](DATABASE.md)

## 5. Main business workflows

A receipt posts both received stock and the supplier payable. A sale posts stock reductions and customer activity in the same transaction. Transfers reserve source inventory, dispatch it into transit, and post receipt to the destination. Counts snapshot inventory versions and post discrepancies after review. Returns allocate value from the original invoice line or receipt line and validate the remaining returnable quantity. [Demo walkthrough](DEMO.md)

## 6. Inventory concurrency

SQL Server transaction-owned application locks serialize workflow writes across processes. Inventory row versions, retry bounds, database constraints, and persistent operation keys protect stock and prevent duplicate effects. Costs use warehouse-level weighted average with historical sale snapshots. [Inventory engine](INVENTORY_ENGINE.md) · [Concurrency](CONCURRENCY.md)

## 7. Financial ledger

Immutable signed account entries link to their postings and order. Balances remain partitioned by partner and currency. Returns and refunds produce distinct entries. The financial model is a receivables and payables subledger. [Financial ledger](FINANCIAL_LEDGER.md)

## 8. Security measures

Password hashing uses ASP.NET Core Identity. Application workflows reload permissions, honor account lockout and session expiry, and check account activation. The client stores a user-entered SQL connection with Windows DPAPI. The supplied runtime role applies table-level permissions and separates routine client access from deployment and recovery. [Security boundaries](SECURITY.md)

## 9–10. Build and test results

See [development status](../DEVELOPMENT_STATUS.md) for the final run. SQL Server tests use disposable SQL Server 2022 containers. WPF smoke verification opens the native application and uses the view model against a restricted SQL login.

## 11. Demo credentials

`admin@stockflow.local`, `warehouse@stockflow.local`, `sales@stockflow.local`, `accountant@stockflow.local`, and `viewer@stockflow.local` use the password supplied in `STOCKFLOW_DEMO_PASSWORD` when seeding a fresh demo database. [Demo instructions](DEMO.md)

## 12. Database configuration

Configure a SQL Server 2022 instance or a compatible local server. For Docker Compose development, the default loopback port is 14333. Run the EF migrations as an administrator, grant the runtime role, then connect WPF using the mapped restricted principal. [Installation and recovery](INSTALLATION.md)

## 13. Development startup

```powershell
dotnet restore StockFlow.sln
dotnet tool restore
dotnet build StockFlow.sln
dotnet run --project src/StockFlow.Desktop
```

Complete database provisioning before signing in. [Configuration instructions](INSTALLATION.md)

## 14. Executable

The self-contained x64 release is under `artifacts/publish/win-x64`. Keep the publish directory together when running or packaging `StockFlow.Desktop.exe`.

## 15. Installer

`installer/StockFlow.iss` is the installer source. The release packaging script uses Inno Setup to write `artifacts/release/StockFlow Desktop Setup.exe` alongside the portable ZIP and SHA-256 manifest. [Exact compilation command](RELEASE.md)

## 16. GitHub readiness

A dedicated local repository is initialized. Build and release workflows, README, architecture diagrams, test commands, and real application screenshots are in place. Review software licensing and the staged file list before the first public push. GitHub Actions and release artifacts can be verified after the owner pushes to GitHub.

## 17. Known operating limits

The SQL client identity can operate within all of its database grants. Application roles assume controlled access to that identity. The global write lock trades throughput for a simple transaction boundary. Fiscal documents, tax filing and external card settlement belong to external integrations. Demo seed data is for a disposable database.

## 18. Recommended improvements

1. Repeat installer acceptance on a clean Windows VM, including first-run setup and uninstall.
2. Validate remaining Turkish strings, high-DPI behavior, printer layouts, and physical barcode input.
3. Measure SQL lock contention with realistic workload volumes before tuning transaction scope.
4. Add a service boundary if distinct workstations require server-side separation of database privileges.
