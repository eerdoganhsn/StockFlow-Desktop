# Development status

Updated 2026-12-03 for the local StockFlow Desktop 1.0.0 publication candidate.

## Release verification

| Check | Observed result |
| --- | --- |
| Release build | `dotnet build StockFlow.sln -c Release` succeeded with 0 warnings and 0 errors. |
| Complete Release suite | 23 passed, 0 failed, 0 skipped. The Windows unit project passed 16 tests including WPF and the benchmark. The SQL integration project passed 7 tests against disposable SQL Server. |
| Database schema | EF Core found no pending model changes. The packaged idempotent script applied twice to a new disposable demo database. The posting relationship migration defers its backfill SQL until the newly added column exists. |
| Demo and workflows | The SQL and WPF suite seeded and signed into fictional demo accounts, exercised all 31 navigation routes, and verified purchasing, warehouse, sale, return, ledger, reporting, export, audit, and restart behavior. The restored database test used a separate container database. |
| Published executable | Self-contained Windows x64 version 1.0.0. It opened the native sign-in window on Windows using a restricted SQL login. A separate fresh profile opened Database connection, rejected the administrator principal, persisted the verified runtime connection using DPAPI, and reopened sign-in after restart. |
| Installer and ZIP | Inno Setup 7.1.1 compiled the per-user installer. The extracted ZIP and the installed payload both opened the native first-run dialog on the test host. The test installation uninstalled successfully. |
| Artifact integrity | The apphost was verified as x64. SHA-256 hashes matched the installer, ZIP, and executable. PDBs were excluded from the distribution, and supplied package notices were included. |
| GitHub workflow validation | Both workflows passed actionlint 1.7.12. The Windows build and unit tests, Linux disposable SQL tests, and manually dispatched release workflow remain to be run on GitHub. |
| Dependencies | The direct and transitive NuGet vulnerability scan found no reported advisories from the configured feed. The release review found purposeful uses for direct package references. |

## Local release artifacts

- `artifacts/publish/win-x64/StockFlow.Desktop.exe` in the complete self-contained publish directory
- `artifacts/release/StockFlow Desktop Setup.exe`
- `artifacts/release/StockFlow-Desktop-1.0.0-win-x64.zip`
- `artifacts/release/SHA256SUMS.txt` and `artifacts/publish/win-x64/StockFlow.Desktop.exe.sha256`

The setup and ZIP contain the migration script, runtime SQL grants, installation guide, and packaged third-party notices. The files are unsigned. Raw test output, build output, and package tooling remain local. [Release instructions](docs/RELEASE.md) · [Publication checklist](PUBLICATION_CHECKLIST.md)

## Native Windows UI review

The screenshot gallery shows all 31 navigation views, notifications, search, and dialogs from seeded WPF windows. It includes both themes at 1366×768, 1920×1080, and 2560×1440 client sizes, along with a 911×512 compact POS view. The largest viewport extended beyond the host monitor. The application declares per-monitor DPI awareness. [Screenshot gallery](screenshots/README.md)

## Performance and security assessment

The disposable benchmark held 10,000 products, 5,000 customers, 1,000 suppliers, 20 warehouses, 50,000 completed sales, and 100,000 stock movements. Median dashboard refresh improved from 481 ms to 268 ms, a 20-line sale from 189 ms to 135 ms, and a 20-line transfer from 558 ms to 409 ms. The transfer dropped from 240 SQL commands to 49. The POS comparison verified the 5,000th customer and measured a refresh improvement from 27.12 ms to 16.46 ms. [Performance report](PERFORMANCE_REPORT.md)

The runtime connection is scope-checked before sign-in. Spreadsheet handling is bounded, and CSV formula-like text is guarded. The desktop's shared database identity remains the primary security boundary. [Security report](SECURITY_REPORT.md)

## Remaining acceptance

Clean-VM installation and hosted GitHub workflows require separate runs. Physical scanners, printers, and mixed-DPI monitor changes still need hardware checks. Some non-POS pickers cap results at 2,000 and some Turkish validation and report text remains in English. Database restore and backup scheduling belong to the DBA. The project source license and publication await the owner's decision.

The [historical acceptance report](TEST_REPORT.md) records the earlier 30-scenario audit.
