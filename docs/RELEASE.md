# Build a Windows release

The Windows x64 distribution contains the self-contained WPF client and its files, the idempotent SQL Server migration script, the runtime grants script, and dependency notices. SQL Server is a separately installed prerequisite. [Installation and first run](INSTALLATION.md)

## Build and package locally

Use Windows x64, the .NET 10 SDK, and [Inno Setup 7](https://jrsoftware.org/inno-setup/downloads). Run these commands from the repository root in PowerShell.

```powershell
dotnet build StockFlow.sln -c Release
.\scripts\publish.ps1
.\scripts\package-release.ps1 -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

Point `-CompilerPath` to the installed or portable copy of `ISCC.exe`. If the compiler is unavailable, use `.\scripts\package-release.ps1 -SkipInstaller` to build the ZIP and its checksum. The exact standalone installer compilation command after publishing is:

```powershell
& 'C:\Program Files\Inno Setup 7\ISCC.exe' /DAppVersion=1.0.0 installer\StockFlow.iss
```

| Local output | Purpose |
| --- | --- |
| `artifacts/publish/win-x64/StockFlow.Desktop.exe` | Run the executable with the other files in its publish directory |
| `artifacts/release/StockFlow Desktop Setup.exe` | Per-user Windows installer |
| `artifacts/release/StockFlow-Desktop-1.0.0-win-x64.zip` | Extract and run the complete app directory |
| `artifacts/release/SHA256SUMS.txt` | SHA-256 hashes for the installer and ZIP |
| `artifacts/publish/win-x64/StockFlow.Desktop.exe.sha256` | The packaged executable hash, also included inside the ZIP and installer |

To verify the downloadable assets from the repository root:

```powershell
Push-Location artifacts/release
try {
    Get-Content SHA256SUMS.txt | ForEach-Object {
        $expected, $name = $_ -split '  ', 2
        if ((Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash -ine $expected) {
            throw "Checksum mismatch for $name"
        }
    }
}
finally { Pop-Location }
```

The local 1.0.0 package is unsigned. SHA-256 checks for matching files. Authenticode signing, if adopted, belongs before final checksum generation.

## Verify and prepare release assets

- Run the complete Release suite with the Docker Linux engine and set `STOCKFLOW_PUBLISHED_EXE` to the published executable. The Windows smoke test checks packaged migrations, the first-run prompt, DPAPI persistence, restart, and signed-in workflows. [Testing](TESTING.md)
- Install and uninstall in a clean Windows VM with a prepared disposable SQL Server. Check the first-run prompt, saved profile and shortcuts before distribution.
- Review package contents and notices. The local publish script writes the package runtime inventory and copies supplied dependency notices. [Third-party notices](../THIRD_PARTY_NOTICES.md)

The GitHub release workflow is manually dispatched for an existing version tag. It runs Windows and SQL tests and uploads installer, ZIP and checksums as build artifacts. Its optional draft step creates an unpublished GitHub release. Publication requires a separate owner action. [Publication checklist and commands](../PUBLICATION_CHECKLIST.md)
