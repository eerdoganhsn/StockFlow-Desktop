$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $publishRoot = (New-Item -ItemType Directory -Path artifacts/publish -Force).FullName
    $staging = Join-Path $publishRoot ("win-x64-stage-" + [guid]::NewGuid().ToString('N'))
    $destination = Join-Path $publishRoot 'win-x64'
    & dotnet publish src/StockFlow.Desktop -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $staging
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    foreach ($symbols in [IO.Directory]::EnumerateFiles($staging, '*.pdb', [IO.SearchOption]::AllDirectories)) {
        Remove-Item -LiteralPath $symbols
    }

    & dotnet tool restore --tool-manifest ./dotnet-tools.json
    if ($LASTEXITCODE -ne 0) { throw 'EF Core tool restore failed.' }
    $database = (New-Item -ItemType Directory -Path (Join-Path $staging 'database')).FullName
    & dotnet ef migrations script --idempotent --project src/StockFlow.Infrastructure --configuration Release --output (Join-Path $database 'StockFlow.sql')
    if ($LASTEXITCODE -ne 0) { throw 'Database migration script generation failed.' }
    Copy-Item -LiteralPath scripts/runtime-role.sql -Destination $database
    Copy-Item -LiteralPath docs/INSTALLATION.md,THIRD_PARTY_NOTICES.md -Destination $staging
    & "$PSScriptRoot/copy-third-party-notices.ps1" -PublishDirectory $staging

    $hash = (Get-FileHash -LiteralPath (Join-Path $staging 'StockFlow.Desktop.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  StockFlow.Desktop.exe" | Set-Content -LiteralPath (Join-Path $staging 'StockFlow.Desktop.exe.sha256') -Encoding ascii

    if (Test-Path -LiteralPath $destination) {
        $previous = Get-Item -LiteralPath $destination -Force
        if ($previous.FullName -ne $destination -or ($previous.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The existing publish directory is redirected.'
        }
        $retired = Join-Path $publishRoot ("previous-win-x64-" + [guid]::NewGuid().ToString('N'))
        Move-Item -LiteralPath $previous.FullName -Destination $retired
    }
    Move-Item -LiteralPath $staging -Destination $destination
    Write-Host "Published $destination"
}
finally { Pop-Location }
