param([string]$CompilerPath, [switch]$SkipInstaller)

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    [xml]$project = Get-Content -Raw -LiteralPath src/StockFlow.Desktop/StockFlow.Desktop.csproj
    $version = $project.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Set a three-part desktop version before packaging.' }
    $publish = (Resolve-Path -LiteralPath artifacts/publish/win-x64).Path
    $application = Get-Item -LiteralPath (Join-Path $publish 'StockFlow.Desktop.exe')
    if ($application.VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Publish the current version before packaging.' }
    $release = (New-Item -ItemType Directory -Path artifacts/release -Force).FullName
    $zip = Join-Path $release "StockFlow-Desktop-$version-win-x64.zip"
    $temporary = Join-Path $release ([guid]::NewGuid().ToString('N') + '.tmp')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($publish, $temporary, [IO.Compression.CompressionLevel]::Optimal, $false)
        Move-Item -LiteralPath $temporary -Destination $zip -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
    $files = @($zip)
    if (!$SkipInstaller) {
        if (!$CompilerPath) {
            $CompilerPath = @(
                (Join-Path (Get-Location) 'artifacts/tools/InnoSetup/ISCC.exe')
                "$env:ProgramFiles/Inno Setup 7/ISCC.exe"
                "${env:ProgramFiles(x86)}/Inno Setup 7/ISCC.exe"
                "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe"
                (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
            ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
        }
        if (!$CompilerPath) { throw 'Install Inno Setup or supply -CompilerPath. Use -SkipInstaller to package only the ZIP.' }
        & $CompilerPath /Qp "/DAppVersion=$version" installer/StockFlow.iss
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
        $files += Join-Path $release 'StockFlow Desktop Setup.exe'
    }
    $checksums = $files | ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $([IO.Path]::GetFileName($_))"
    }
    [IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS.txt'), ($checksums -join [char]10) + [char]10, [Text.Encoding]::ASCII)
    Write-Host "Packaged $release"
}
finally { Pop-Location }
