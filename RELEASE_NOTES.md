# StockFlow Desktop v1.0.0 — Initial Release

This release delivers the native Windows inventory workflow, from a purchase receipt through warehouse transfers, point of sale, returns, and customer or supplier account statements.

## Highlights

- Searchable catalog, validated CSV/XLSX imports, barcodes, stock movements, and approved stock counts.
- Warehouse reservations, dispatch, and receipt. Stock postings, their history, and related financial records commit together.
- Keyboard-oriented POS with held sales, mixed payment records, and customer search across the active directory.
- Operational receivables and payables, dashboard, printable PDF documents and labels, and Excel and CSV exports.
- Role-based administration, per-user notifications, audited changes, and database backup verification.
- English and Turkish navigation, light and dark themes, and screens that resize with the native Windows window.

## Windows packages and database setup

Run **StockFlow Desktop Setup.exe** or extract the Windows x64 ZIP and start `StockFlow.Desktop.exe` from the extracted directory. Both packages include the .NET runtime, SQL migration and runtime grants scripts, setup instructions, and third-party notices. Prepare SQL Server separately and use a restricted connection in the first-run dialog. The checksums apply to the packaged files. [Installation](docs/INSTALLATION.md) · [Package verification](docs/RELEASE.md)

Existing databases should apply the bundled idempotent migration script under a controlled DBA session before using the new client.

## Verification and limits

The application uses C#, .NET 10, WPF, MVVM, EF Core, and SQL Server. The Release build completed with zero warnings and errors. All 23 tests passed, including 7 SQL Server integration tests and 16 tests in the Windows project covering unit, WPF, and benchmark checks. The ZIP and installed client both launched, and the test installation uninstalled successfully. [Development status](DEVELOPMENT_STATUS.md) · [Performance results](PERFORMANCE_REPORT.md)

PDFs are non-fiscal. Restore is a DBA operation. The release is unsigned, and clean-VM installation and physical scanner, printer, and mixed-DPI checks remain open.
