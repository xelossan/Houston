# The elevated half of install.ps1: replaces Houston.exe, adds a Start menu shortcut, starts Houston.
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $Destination
)

$ErrorActionPreference = 'Stop'
Start-Transcript -Path (Join-Path $env:TEMP 'houston-install.log') -Force | Out-Null
try {
    # the Apollo instances keep running while Houston is replaced; the new Houston takes them over
    Get-Process Houston -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $Destination 'Houston.exe') } | Stop-Process -Force
    Start-Sleep -Milliseconds 500

    New-Item -ItemType Directory -Force $Destination | Out-Null
    Copy-Item $Source (Join-Path $Destination 'Houston.exe') -Force

    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Houston.lnk'))
    $link.TargetPath = Join-Path $Destination 'Houston.exe'
    $link.Description = 'Runs additional Apollo instances, one for every streamed screen'
    $link.Save()

    Start-Process (Join-Path $Destination 'Houston.exe')
}
catch {
    Write-Output $_
    exit 1
}
finally {
    Stop-Transcript | Out-Null
}
