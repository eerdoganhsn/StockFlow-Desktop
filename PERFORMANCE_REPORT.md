# StockFlow Desktop performance and reliability assessment

Measured on Windows on 2026-12-03. The native client used .NET 10.0.15 in a Release build on a host reporting 20 logical processors. SQL Server 2022 ran in the local Docker Desktop Linux engine with 7.59 GB assigned to the engine. The before and after benchmarks ran separately from the complete test suite.

## Benchmark database

Each run created and migrated a fresh `StockFlowBenchmark_<unique suffix>` database in its own disposable SQL Server container. The normal demo database was untouched. The harness verified the following counts before any timed writes.

| Record | Actual count |
| --- | ---: |
| Products | 10,000 |
| Customers | 5,000 |
| Suppliers | 1,000 |
| Warehouses | 20 |
| Completed credit sales | 50,000 |
| Posted stock movements | 100,000 |

The fixture uses fictional depots, retail and supplier accounts, and repeatable product codes. Each SKU starts with 25 units at five different depots and records a one-unit sale at each depot. The 100,000 movements consist of 50,000 initial adjustments and 50,000 sales. The setup creates linked orders, order lines, postings, posting lines, ledger entries, operation keys, and audit entries in one fixture transaction. It uses decimal stock and currency values and reconciles inventory against movements and ledger/posting values against posted lines. Sales dates span 60 UTC calendar days. The initial 24-unit balances at each product/warehouse pair provide enough for all timed writes without overselling.

Fixture creation uses set-based SQL to make the run practical. Every timed sale and transfer uses the normal application workflows under a separately created restricted runtime account. Migration, bootstrap, seed, and restricted account setup took 13.34 s in the original baseline and 13.80 s in the final run, excluding container startup. Testcontainers removes the server and its databases after the run.

## Actual measurements

Times are wall-clock milliseconds. The parenthetical values show each run's minimum and maximum. SQL command counts are median asynchronous EF commands during each timed workload. Startup runs in another process, so its commands and allocations are outside the test interceptor.

| Workload | Samples per build | Before median (range), ms | After median (range), ms | SQL commands before → after |
| --- | ---: | ---: | ---: | ---: |
| Launch executable to native main window | 5 | 1,240.15 (1,157.91–3,995.86) | 1,424.06 (1,201.41–1,615.21) | — |
| Login using the restricted SQL connection | 7 | 58.68 (56.75–74.83) | 86.34 (67.23–94.67) | 3 → 4 |
| Dashboard desktop view-model refresh | 7 | 480.98 (471.53–493.79) | 267.56 (256.72–292.70) | 33 → 20 |
| Product substring search, first 50 rows | 7 | 21.75 (20.39–23.04) | 20.73 (19.68–21.96) | 3 → 2 |
| Exact barcode hit | 7 | 2.77 (2.26–3.81) | 2.24 (1.92–3.06) | 3 → 2 |
| Inventory filter by warehouse and product name | 7 | 30.81 (28.08–32.33) | 28.93 (28.50–33.26) | 3 → 2 |
| Seven-day detailed sale report, 5,652 rows | 7 | 80.03 (70.32–91.25) | 78.61 (67.99–86.04) | 3 → 2 |
| Generate and save 10,000-product Excel workbook | 5 | 411.61 (203.59–476.40) | 480.72 (409.58–563.40) | 0 → 0 |
| Generate and save one receipt PDF | 5 | 5.42 (4.67–6.08) | 4.00 (3.77–6.36) | 0 → 0 |
| Complete a 20-line sale with one payment | 7 | 189.41 (180.16–196.94) | 135.31 (125.32–163.75) | 73 → 15 |
| Create, approve, dispatch, and receive a 20-line stock transfer | 7 | 558.09 (520.50–597.63) | 409.02 (356.24–415.12) | 240 → 49 |

The point-of-sale comparison used a separate baseline taken immediately before the customer picker change, after the other optimizations were in place.

| POS workload | Samples per build | Before median (range), ms | After median (range), ms | SQL commands before → after |
| --- | ---: | ---: | ---: | ---: |
| Refresh products, warehouse stock, and customer choices | 7 | 27.12 (23.83–30.58) | 16.46 (15.36–16.81) | 10 → 10 |
| Find the 5,000th customer by exact account code | 7 | — | 14.47 (14.27–17.44) | — → 2 |

Except for startup, each operation had one untimed warm-up. Startup polls for the native window every 250 ms and includes process startup. The optimized startup performs a real SQL permission probe before showing the window. Earlier Windows process and disk caches were uncontrolled. The benchmark does not isolate the overhead of the new probe from startup variance.

Login is the identity workflow measured separately from dashboard initialization. Dashboard includes the same query and view-model update path used by WPF but excludes on-screen rendering time. The report measure ends after producing its export table. Excel and PDF receive prepared data and include local serialization and the final file move. Sales completion starts with a prepared draft. The transfer covers all four workflow steps.

## Implemented optimizations

- **Dashboard.** The selected date range still provides the full snapshot. Month-to-date cards now fetch only the trade totals they need. Active, low, and empty product counts use one grouped stock query. The recent-movements index supports the timestamp and ID order and includes the columns used by the highlights. Median dashboard latency fell by 44%, and commands fell by 39%.
- **Batched sales and transfers.** Multi-line operations preload products, unit definitions, inventory, and existing stock notices as needed. They reuse the same tracked entities, stock calculations, notifications, row versions, and transaction boundaries. The one-line path keeps its direct lookups. Median sale completion fell by 29%, and a full transfer fell by 27%. Both issued about 80% fewer commands.
- **Session and permission reads.** Each workflow fetches the active user and session timeout in one SQL statement and still checks current grants. Login does its usual password verification outside the global write lock, with a transactional account recheck. The final isolated login measurement was slower than the original baseline and used one additional SQL statement. The benchmark did not measure simultaneous login and posting throughput.
- **Exports.** Product export projects just the columns it writes. Excel uses bulk cell insertion while preserving typed decimals and dates. Median process-wide managed allocation during workbook generation fell from 102.71 MiB to 56.40 MiB. The final median elapsed time increased and timing ranges overlap. Median allocations increased from 5.72 to 7.54 MiB for the sale and from 15.39 to 18.87 MiB for the transfer. Those figures measure allocation volume rather than retained memory or peak working set.
- **POS customer selection.** Refresh loads up to 100 default names plus the active selection. The F4 lookup can find active customers across the entire directory by name or account code. Median refresh fell by 39%, and managed allocation went from 1.84 MiB to 0.91 MiB. The fixture test found and selected the 5,000th account, refreshed the POS, and resumed a held order for that customer.

## Additional review and remaining limits

| Area | Assessment |
| --- | --- |
| EF Core and context lifetime | The factory creates an operation-scoped context and disposes it with `await using`. Read paths generally use no tracking or scalar projections. Tracked preloads stay within a single write operation. SQL retry paths create a fresh context. |
| Indexes and pagination | Catalog keys, order dates, posting kinds, and inventory composite keys have indexes. The new covering index needs the normal DBA migration on existing databases. Stable 50-row pages fetch one extra row to detect a next page. Large offsets still involve SQL Server walking skipped rows. The benchmark measured early pages. |
| Remaining N+1 paths | Receiving, return, stocktaking, and import previews retain some per-line validation and lookups. The measured hot-path optimization covered sale completion and all transfer steps. |
| Search | Product and inventory pages keep substring behavior. Debounced WPF searches cancel superseded reads, and exact barcode/SKU lookup can use existing keys. Name and SKU substring filters can scan at larger volumes. Some non-POS choices, including the Sales Orders creation dialog and report filters, still cap results at 2,000. |
| WPF responsiveness | Database operations are asynchronous. Spreadsheet parsing, image normalization, and file generation run on background work where called by WPF. Grids virtualize rows and columns and use recycling. Dispatcher work still includes view-model projection, binding changes, and chart updates. No UI trace or input-latency profile was collected. |
| Export capacity | Detailed exports retain the 10,000-row limit, with a 1,500-row PDF limit. XLSX and PDF construct documents in memory. The benchmark covers a max-size product workbook and a receipt, rather than a max-size PDF or parallel export load. |
| Memory and lifetime | Streams, workbooks, containers, contexts, and transactions have explicit disposal scopes. The main window stops its idle timer and detaches the view-model event handler on close. Search delay and read cancellation sources are disposed. The benchmark records allocation volume and does not establish long-duration native or managed retention behavior. |
| Write scalability and recovery | SQL Server serializes stock-affecting writes using a transaction-owned application lock. That protects cross-record invariants and bounds parallel posting throughput. Existing concurrency, rollback, idempotency, corrective history, and recovery tests use separate disposable servers. No production-like WAN, concurrent workstation throughput, sustained load, or hardware scanner workload was benchmarked. |

## Reproduction

Start the local Linux Docker engine and run from the repository root on Windows. The opt-in test only provisions its own Testcontainers SQL instance.

```powershell
$env:STOCKFLOW_BENCHMARK = '1'
$env:STOCKFLOW_PUBLISHED_EXE = Join-Path (Get-Location) 'src/StockFlow.Desktop/bin/Release/net10.0-windows10.0.19041.0/StockFlow.Desktop.exe'
$env:STOCKFLOW_BENCHMARK_OUTPUT = Join-Path (Get-Location) 'artifacts/benchmark-local.txt'
New-Item -ItemType Directory -Path artifacts -Force | Out-Null
dotnet test tests/StockFlow.UnitTests/StockFlow.UnitTests.csproj -c Release --filter FullyQualifiedName~Benchmark_disposable_database
```

The [benchmark harness](tests/StockFlow.UnitTests/PerformanceBenchmark.cs) and [fixture SQL](tests/StockFlow.UnitTests/BenchmarkSeed.sql) contain the parameters, validation, and timed calls. For security controls and deployment limitations, see [the security assessment](SECURITY_REPORT.md).
