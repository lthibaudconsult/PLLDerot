# Installe le driver dans Common Files\ASCOM\Rotator\PLLDerot et l'enregistre (droits administrateur requis).
# Usage :  clic droit > Exécuter avec PowerShell      ou     .\install.ps1 -Uninstall
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $a = "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`""
    if ($Uninstall) { $a += ' -Uninstall' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $a
    exit
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path ${env:CommonProgramFiles(x86)} 'ASCOM\Rotator\PLLDerot'
$exe  = Join-Path $dest 'ASCOM.PLLDerot.exe'

Get-Process ASCOM.PLLDerot -ErrorAction SilentlyContinue | Stop-Process -Force

if ($Uninstall) {
    if (Test-Path $exe) { Start-Process $exe -ArgumentList '/unregister' -Wait }
    Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'Driver désinstallé.' -ForegroundColor Green
} else {
    if (-not (Test-Path (Join-Path $root 'bin\ASCOM.PLLDerot.exe'))) { throw 'Compilez d''abord avec build.ps1' }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item (Join-Path $root 'bin\*') $dest -Force
    Start-Process $exe -ArgumentList '/register' -Wait
    Write-Host "Driver installé dans $dest" -ForegroundColor Green
}
Read-Host 'Entrée pour fermer'
