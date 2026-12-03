# Testing

```powershell
dotnet build StockFlow.sln -c Release
dotnet test StockFlow.sln -c Release

# Complete release verification on Windows with the Docker Linux engine
$env:STOCKFLOW_SQL_TESTS = '1'
$env:STOCKFLOW_WPF_SMOKE = '1'
$env:STOCKFLOW_BENCHMARK = '1'
$env:STOCKFLOW_PUBLISHED_EXE = (Resolve-Path 'artifacts/publish/win-x64/StockFlow.Desktop.exe').Path
dotnet test StockFlow.sln -c Release
```

The opt-in SQL suite starts a fresh SQL Server 2022 Testcontainers instance with a random password. It covers migrations, sign-in, duplicate codes, competing sales, partial payments, receipts, return idempotency, rollback, transfer reservations, movement posting, and stale stock counts. No shared database is required.

Build the published executable first when setting `STOCKFLOW_PUBLISHED_EXE`. The Windows test starts its own container and seeds a fresh demo. It applies the packaged SQL script twice when present, checks the published executable's first-run prompt and DPAPI profile reload, and exercises signed-in workflows in a WPF window with a restricted runtime login. Set `STOCKFLOW_SCREENSHOTS` to a folder to capture the running WPF client. Hardware scanner, printer, and mixed-DPI checks are separate. StockFlow's hosted workflow separates Windows unit tests from Linux SQL integration tests. The opt-in Windows and benchmark checks use a Windows host with the Linux Docker engine.

See [development status](../DEVELOPMENT_STATUS.md) for actual results.
