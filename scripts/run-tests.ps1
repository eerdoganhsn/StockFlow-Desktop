param([switch]$Sql)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
$before = $env:STOCKFLOW_SQL_TESTS
try {
    if ($Sql) {
        & docker info --format '{{.OSType}}'
        if ($LASTEXITCODE -ne 0) { throw 'A running Docker engine is required for the SQL test.' }
        $env:STOCKFLOW_SQL_TESTS = '1'
    }
    & dotnet test StockFlow.sln
    if ($LASTEXITCODE -ne 0) { throw 'StockFlow tests failed.' }
}
finally {
    $env:STOCKFLOW_SQL_TESTS = $before
    Pop-Location
}
