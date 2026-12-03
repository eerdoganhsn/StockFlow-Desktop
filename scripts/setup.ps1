$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 10 SDK is required.' }
    & dotnet --version
    if ($LASTEXITCODE -ne 0) { throw 'Unable to run the .NET SDK.' }
    & dotnet restore StockFlow.sln
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'EF Core tool restore failed.' }
    Write-Host 'Configure SQL Server using docs/INSTALLATION.md.'
}
finally { Pop-Location }
