# Builds Houston and installs it to Program Files, then starts it. Windows asks once for
# administrator rights, for copying the file; Houston is then started from that elevated step.
#   tools\install.ps1 [-Destination <folder>]
param([string] $Destination = (Join-Path $env:ProgramFiles 'Houston'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'out\install'

dotnet publish (Join-Path $root 'src\Houston') -c Release -r win-x64 --no-self-contained `
    -p:PublishSingleFile=true -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$elevated = Join-Path $PSScriptRoot 'install-elevated.ps1'
$arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$elevated`" -Source `"$out\Houston.exe`" -Destination `"$Destination`""
$process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList $arguments
if ($process.ExitCode -ne 0) {
    Write-Error "Installing failed (exit code $($process.ExitCode)). See $env:TEMP\houston-install.log"
}

Write-Host "Installed to $Destination"
