$ErrorActionPreference = 'Stop'
if (!$env:STOCKFLOW_SQL) { throw 'Set STOCKFLOW_SQL to the migration account connection string.' }
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & dotnet ef database update --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Infrastructure
    if ($LASTEXITCODE -ne 0) { throw 'StockFlow migration failed.' }
}
finally { Pop-Location }
