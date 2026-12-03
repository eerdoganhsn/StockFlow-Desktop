$ErrorActionPreference = 'Stop'
if (!$env:STOCKFLOW_SQL -or !$env:STOCKFLOW_ADMIN_EMAIL -or !$env:STOCKFLOW_ADMIN_PASSWORD) {
    throw 'Set STOCKFLOW_SQL, STOCKFLOW_ADMIN_EMAIL and STOCKFLOW_ADMIN_PASSWORD in the current shell.'
}
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & dotnet run --project src/StockFlow.Desktop -- --bootstrap
    if ($LASTEXITCODE -ne 0) { throw 'Administrator provisioning failed. Check migration and account configuration.' }
}
finally { Pop-Location }
