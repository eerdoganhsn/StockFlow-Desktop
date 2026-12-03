# StockFlow Desktop

**Enterprise Inventory, Warehouse & Business Management System**

[![C#](https://img.shields.io/badge/C%23-language-512BD4)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/WPF-native_desktop-0078D4)](https://learn.microsoft.com/dotnet/desktop/wpf/)
[![SQL Server](https://img.shields.io/badge/SQL_Server-2022-CC2927)](https://www.microsoft.com/sql-server)
[![EF Core](https://img.shields.io/badge/EF_Core-10-512BD4)](https://learn.microsoft.com/ef/core/)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D4)](docs/INSTALLATION.md)
[![Build and test](https://github.com/eerdoganhsn/StockFlow-Desktop/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/eerdoganhsn/StockFlow-Desktop/actions/workflows/ci.yml)

## Project overview

StockFlow models the work of a small distributor or retailer. Receive stock, reserve and transfer inventory between depots, complete a sale, and reconcile the stock and account entries from the same operation. The project uses WPF and SQL Server so the desktop client, database transactions, and concurrency behavior can be evaluated together.

![StockFlow dashboard showing product, stock and sales figures from fictional demo data](screenshots/dashboard.png)

## Key features

- Product catalog, categories, brands, units, barcodes, customer and supplier accounts, and validated CSV/XLSX imports.
- Warehouse inventory, adjustment history, transfers with reservation and receipt, and stock counts with an approval step.
- Purchase orders with partial receipt. Keyboard-driven POS with barcode/SKU scanning, searchable customers, held sales, recorded payments, and returns against original postings.
- Customer and supplier balances, dashboards and reports, Excel and CSV export, non-fiscal PDF documents, and printable barcode labels.
- Role-based authorization, account lockout, per-user notifications, audit history, and SQL Server backup verification.
- English and Turkish navigation, light and dark themes, and resizable WPF screens.

## Application screenshots

| Product catalog | Point of sale |
| --- | --- |
| ![Product catalog with searchable inventory records](screenshots/products.png) | ![Point of sale with a cart in Turkish and dark mode](screenshots/pos-turkish-dark.png) |

The screenshots were captured from running WPF windows using fictional records. [See the full screenshot gallery](screenshots/README.md).

## Technology stack

| Layer | Technologies and responsibility |
| --- | --- |
| Desktop | .NET 10, WPF/XAML, CommunityToolkit.Mvvm, LiveCharts2, Generic Host, and Serilog |
| Application | Workflow inputs, FluentValidation, authorization and role policies |
| Domain | Decimal quantities, weighted-average cost, money rounding, and inventory rules |
| Infrastructure | EF Core, SQL Server, migrations, reports, ClosedXML, QuestPDF, and ZXing.Net |
| Verification and distribution | xUnit, Testcontainers for SQL Server, native WPF smoke tests, Inno Setup, and GitHub Actions |

## Software architecture

```mermaid
flowchart LR
    UI["WPF views and view models"] --> WF["Workflow services"]
    WF --> APP["Application contracts and permissions"]
    APP --> DOMAIN["Domain inventory and money rules"]
    WF --> EF["EF Core context factory"]
    EF --> SQL[("SQL Server")]
    WF --> DOCS["Reports, PDF, Excel and labels"]
```

The UI sends commands to the workflow layer. The workflow resolves the current account and permissions, opens an operation-scoped SQL context, applies domain rules, and commits changes. [Architecture and module boundaries](docs/ARCHITECTURE.md).

## Repository structure

| Path | Contents |
| --- | --- |
| `src/StockFlow.Domain` | Inventory and financial rules |
| `src/StockFlow.Application` | Workflow inputs, validation, and permissions |
| `src/StockFlow.Infrastructure` | SQL Server persistence, migrations, reporting, and workflow services |
| `src/StockFlow.Desktop` | WPF presentation and dependency injection |
| `tests/` | Unit tests, SQL Server integration tests, WPF smoke checks, and benchmarks |
| `scripts/` and `installer/` | Database grants, build helpers, and Windows packaging |
| `docs/` and `screenshots/` | Technical documentation and native application captures |

## Database design

```mermaid
erDiagram
    PRODUCT ||--o{ INVENTORY : stocked_as
    WAREHOUSE ||--o{ INVENTORY : contains
    PRODUCT ||--o{ STOCK_MOVEMENT : records
    WAREHOUSE ||--o{ STOCK_MOVEMENT : records
    PARTNER ||--o{ TRADE_ORDER : trades
    WAREHOUSE ||--o{ TRADE_ORDER : fulfills
    TRADE_ORDER ||--o{ TRADE_LINE : includes
    TRADE_ORDER ||--o{ POSTING : posts
    POSTING ||--o{ POSTING_LINE : includes
    TRADE_LINE ||--o{ POSTING_LINE : posted_as
    POSTING ||--|| LEDGER_ENTRY : creates
    PARTNER ||--o{ ACCOUNT_DOCUMENT : receives
```

The inventory key is a product and warehouse pair. Stock movements, postings, account entries, operation keys, and audit history are append-only through the runtime workflows. [Database schema and constraints](docs/DATABASE.md).

## Inventory management

Inventory tracks on-hand and reserved quantities and weighted-average unit cost per product and warehouse. Receipts and transfers post movements. Stock counts record a snapshot and require approval before discrepancies change inventory. [Inventory engine](docs/INVENTORY_ENGINE.md).

## Sales and purchasing workflows

A purchase order supports partial receipts. At the point of sale, staff can scan a barcode or SKU, find customers, hold a draft, and record payment on completion. Returns reference the original posting and preserve its quantities and values. [Purchasing and sales diagrams](docs/ARCHITECTURE.md).

## Concurrency and transaction safety

```mermaid
flowchart TD
    A["Sale, receipt, transfer or stock adjustment"] --> B["Open transaction and acquire SQL application lock"]
    B --> C["Check current permissions and stored operation key"]
    C --> D["Validate stock and apply decimal quantity and cost rules"]
    D --> E["Write balances, history, ledger entries when applicable, key and audit event"]
    E --> F["Commit together"]
```

SQL Server serializes workflow writes with a transaction-owned application lock. Inventory row versions detect conflicts, bounded retries handle transient write conflicts, and stored operation keys prevent a replay from producing a duplicate effect. Reservations reduce available stock before dispatch. [Inventory engine](docs/INVENTORY_ENGINE.md) · [Concurrency strategy](docs/CONCURRENCY.md).

## Financial management

The ledger is an operational receivables and payables subledger. Posted sales and purchase receipts add obligations. Payments and returns reduce them. Corrections append linked reversals. Statements group entries by partner and currency, and sale postings preserve the cost snapshot used for gross profit. [Financial ledger design](docs/FINANCIAL_LEDGER.md).

## Authentication and authorization

StockFlow uses ASP.NET Core Identity’s versioned password hasher, account lockout, and expiring sessions. Workflow services check current role grants and session identity at the point of use. The desktop’s shared SQL principal remains a separate trust boundary. [Security controls](docs/SECURITY.md).

## Installation and prerequisites

Use Windows x64 build 19041 or later and access to a prepared SQL Server database. The self-contained installer and ZIP carry the .NET runtime. A source build requires the .NET 10 SDK.

## Database configuration

1. Install SQL Server 2022 Express, use an existing SQL Server, or start the fictional demo's SQL Server 2022 Developer container with Docker Desktop's Linux engine. The development Compose service uses loopback port 14333. StockFlow Setup installs the client and leaves database hosting to the chosen SQL Server.
2. Create the database and apply the migrations. Windows packages include `database/StockFlow.sql` and `database/runtime-role.sql`. Map a restricted SQL login to the runtime role, then bootstrap the first StockFlow application account or seed a separate demo database.
3. Run **StockFlow Desktop Setup.exe** or extract the complete Windows x64 ZIP and launch `StockFlow.Desktop.exe` from its folder. At first run, enter the encrypted connection configuration for the restricted SQL login. The client saves it with Windows DPAPI. Sign in with the StockFlow application account.

[Installation and SQL Server setup](docs/INSTALLATION.md) · [Windows package and installer build](docs/RELEASE.md)

## Getting started

For a development walkthrough, start the supplied SQL Server container, configure the restricted database role, and seed the fictional demo. Then run the desktop client from the repository root or launch the packaged executable. [Demo walkthrough](docs/DEMO.md).

```powershell
dotnet run --project src/StockFlow.Desktop
```

## Demo accounts

Seed a fresh database named `StockFlowDemo` with `--seed-demo`. Use the private password you assigned to `STOCKFLOW_DEMO_PASSWORD` when seeding. All five fictional demo accounts use that password.

| Account | Role |
| --- | --- |
| `admin@stockflow.local` | SuperAdmin |
| `warehouse@stockflow.local` | WarehouseManager |
| `sales@stockflow.local` | SalesClerk |
| `accountant@stockflow.local` | Accountant |
| `viewer@stockflow.local` | Viewer |

Follow the [demo walkthrough](docs/DEMO.md) for a receipt, transfer, POS sale, return, and customer statement.

## Build instructions

From the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet tool restore --tool-manifest ./dotnet-tools.json
dotnet restore StockFlow.sln
dotnet build StockFlow.sln -c Release
```

## Automated testing

```powershell
dotnet test StockFlow.sln -c Release

# Complete local suite with Docker Desktop's Linux engine available
$env:STOCKFLOW_SQL_TESTS = '1'
$env:STOCKFLOW_WPF_SMOKE = '1'
$env:STOCKFLOW_BENCHMARK = '1'
$env:STOCKFLOW_PUBLISHED_EXE = (Resolve-Path 'artifacts/publish/win-x64/StockFlow.Desktop.exe').Path
dotnet test StockFlow.sln -c Release
```

The full local verification run passed **23 tests** with SQL, WPF, and benchmark checks enabled. The [development status](DEVELOPMENT_STATUS.md) records the Release build, executable startup, database configuration path, and artifact verification. Hosted Windows CI runs the regular unit tests. Linux CI runs the disposable SQL integration suite. The opt-in WPF and benchmark checks require Windows with a Docker Linux engine. [Testing instructions](docs/TESTING.md).

## Windows publishing

Build the self-contained Windows x64 payload and installer from PowerShell:

```powershell
.\scripts\publish.ps1
.\scripts\package-release.ps1 -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

The executable lives in `artifacts/publish/win-x64/`. The setup, portable ZIP, and SHA-256 manifest live in `artifacts/release/`. Use `-SkipInstaller` with the packaging script for a ZIP-only build. [Build, test and package details](docs/RELEASE.md).

## Performance

Benchmarks used separate disposable databases with 10,000 products, 5,000 customers, 1,000 suppliers, 20 warehouses, 50,000 completed sales, and 100,000 stock movements.

| Median workload | Baseline | Optimized |
| --- | ---: | ---: |
| Dashboard view-model refresh | 481 ms | 268 ms |
| Complete a 20-line sale | 189 ms | 135 ms |
| Create through receive a 20-line transfer | 558 ms | 409 ms |
| Refresh the POS catalog and customer choices | 27.12 ms | 16.46 ms |

The transfer went from 240 to 49 SQL commands. Startup and Excel serialization took longer in the final benchmark, while Excel managed allocation fell from 102.71 MiB to 56.40 MiB. [Full benchmark method, ranges, and results](PERFORMANCE_REPORT.md).

## Documentation

| Topic | References |
| --- | --- |
| Run the app | [Installation](docs/INSTALLATION.md) · [User guide](docs/USER_GUIDE.md) · [Demo](docs/DEMO.md) |
| Design | [Architecture](docs/ARCHITECTURE.md) · [Database](docs/DATABASE.md) · [Inventory](docs/INVENTORY_ENGINE.md) · [Concurrency](docs/CONCURRENCY.md) · [Financial ledger](docs/FINANCIAL_LEDGER.md) |
| Verification | [Testing](docs/TESTING.md) · [Development status](DEVELOPMENT_STATUS.md) · [Security assessment](SECURITY_REPORT.md) · [Performance assessment](PERFORMANCE_REPORT.md) |
| Distribution | [Windows releases](docs/RELEASE.md) · [1.0.0 release notes](RELEASE_NOTES.md) · [Publication checklist](PUBLICATION_CHECKLIST.md) · [Third-party notices](THIRD_PARTY_NOTICES.md) |

## Known limitations

- The desktop uses a shared SQL runtime identity. Direct access with that credential sits outside the WPF role boundary. Database restore is a DBA operation.
- The global write lock prioritizes consistency and limits parallel posting throughput. Some non-POS pickers have a 2,000-result cap.
- The application records payments and account activity. PDFs are non-fiscal, and full double-entry or statutory accounting falls outside its scope.
- Some validation and report strings still appear in English. Physical scanner and printer checks, mixed-DPI monitor changes, and clean-machine acceptance are separate from the automated tests.

## Roadmap

- Validate installation on a clean Windows VM and exercise mixed-DPI monitors, barcode scanners, and receipt printers.
- Expand searchable pickers beyond POS and finish translating remaining validation and report text.
- Evaluate a service boundary for deployments that need stronger isolation between workstations.

## Author

Hasan Erdoğan. [GitHub profile](https://github.com/eerdoganhsn).

## License status

The project source license is pending the repository owner's decision. Third-party terms apply independently. [Third-party notices](THIRD_PARTY_NOTICES.md).
