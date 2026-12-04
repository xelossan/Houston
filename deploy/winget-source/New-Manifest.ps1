# Writes the winget manifest for one release. The release workflow attaches the result to the
# GitHub release, from where the package source picks it up (see README.md in this folder).
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $InstallerPath,
    [Parameter(Mandatory)] [string] $OutFile
)

$ErrorActionPreference = 'Stop'

$installer = Get-Item $InstallerPath
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash

# installed for the whole machine: Houston runs with administrator rights, so its executable
# belongs where only administrators can change it
$manifest = @"
PackageIdentifier: xelossan.Houston
PackageVersion: $Version
PackageLocale: en-US
Publisher: xelossan
PackageName: Houston
PackageUrl: https://github.com/xelossan/Houston
License: Not specified
ShortDescription: Runs several Apollo instances side by side, one for every streamed screen.
Moniker: houston
Installers:
  - Architecture: x64
    InstallerType: inno
    Scope: machine
    ElevationRequirement: elevatesSelf
    InstallerUrl: https://github.com/xelossan/Houston/releases/download/v$Version/$($installer.Name)
    InstallerSha256: $hash
    ProductCode: '{5B0E3C8A-6F1D-4C2B-9E7A-2D4F8B1C6A93}_is1'
    UpgradeBehavior: install
ManifestType: singleton
ManifestVersion: 1.6.0
"@

# winget expects LF or CRLF consistently and UTF-8 without a byte order mark
[IO.File]::WriteAllText($OutFile, ($manifest -replace "`r", '') + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "Wrote $OutFile for $Version ($hash)"
