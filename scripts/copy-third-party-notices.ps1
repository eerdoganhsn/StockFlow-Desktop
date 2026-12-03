param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$project = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/StockFlow.Desktop'
$restore = Get-Content -Raw -LiteralPath (Join-Path $project 'obj/project.assets.json') | ConvertFrom-Json
$dependencies = Get-Content -Raw -LiteralPath (Join-Path $PublishDirectory 'StockFlow.Desktop.deps.json') | ConvertFrom-Json
$noticeRoot = (New-Item -ItemType Directory -Path (Join-Path $PublishDirectory 'third-party')).FullName
$inventory = foreach ($entry in $dependencies.libraries.PSObject.Properties) {
    if ($entry.Value.type -notin @('package', 'runtimepack')) { continue }
    $package = $entry.Name -replace '^runtimepack\.', ''
    $relative = $package.ToLowerInvariant()
    $folder = $restore.packageFolders.PSObject.Properties.Name |
        ForEach-Object { Join-Path $_ $relative } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        Select-Object -First 1
    if (!$folder) { throw "Cannot locate the restored package $package." }
    $specification = [IO.Directory]::GetFiles($folder, '*.nuspec') | Select-Object -First 1
    [xml]$spec = Get-Content -Raw -LiteralPath $specification
    $metadata = $spec.package.metadata
    $destination = Join-Path $noticeRoot $relative
    foreach ($file in [IO.Directory]::EnumerateFiles($folder, '*', [IO.SearchOption]::AllDirectories)) {
        $name = [IO.Path]::GetFileName($file)
        $local = $file.Substring($folder.Length + 1)
        if ($name -notmatch '^(LICENSE|NOTICE|COPYING|COPYRIGHT|THIRD.?PARTY)' -and $local -notlike 'ExternalDependencyLicenses*') { continue }
        $target = Join-Path $destination $local
        New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $file -Destination $target
    }
    if ($metadata.license.type -eq 'file' -and !(Test-Path -LiteralPath (Join-Path $destination $metadata.license.InnerText))) {
        throw "The declared license file for $package is missing from the notices."
    }
    "$package | $($metadata.license.InnerText) | $($metadata.licenseUrl) | $($metadata.copyright) | $($metadata.authors) | $($metadata.projectUrl) | $($metadata.repository.url) | $($metadata.repository.commit)"
}
@(
    'Runtime dependency inventory. Package-supplied notices retain their original names and contents.'
    'Package/version | License | License URL | Copyright | Authors | Project | Source | Commit'
    $inventory
) | Set-Content -LiteralPath (Join-Path $noticeRoot 'DEPENDENCIES.txt') -Encoding utf8
