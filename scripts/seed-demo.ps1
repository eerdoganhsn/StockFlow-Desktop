$ErrorActionPreference = 'Stop'
if (!$env:STOCKFLOW_SQL -or !$env:STOCKFLOW_DEMO_PASSWORD) {
    throw 'Set STOCKFLOW_SQL and STOCKFLOW_DEMO_PASSWORD in the current shell.'
}
Add-Type -AssemblyName System.Data
$database = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($env:STOCKFLOW_SQL).InitialCatalog
if ($database -notmatch '(?i)demo') { throw 'Use a separate database containing Demo in its name.' }
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & dotnet run --project src/StockFlow.Desktop -- --seed-demo
    if ($LASTEXITCODE -ne 0) { throw 'Demo seeding failed. Migrate a fresh demo database first.' }
}
finally { Pop-Location }
