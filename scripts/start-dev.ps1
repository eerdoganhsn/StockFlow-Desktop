$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & dotnet run --project src/StockFlow.Desktop
    if ($LASTEXITCODE -ne 0) { throw 'StockFlow could not start. Review the per-user application log.' }
}
finally { Pop-Location }
