# Compile le driver puis produit dist\PLLDerot-Setup-1.0.exe (installateur autonome, un seul fichier).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
& (Join-Path $root 'build.ps1')

$bin  = Join-Path $root 'bin'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$fw  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Get-ChildItem 'C:\Program Files (x86)\Microsoft Visual Studio','C:\Program Files\Microsoft Visual Studio' -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
       Where-Object { $_.FullName -match '\\Roslyn\\csc\.exe$' } | Select-Object -First 1 -ExpandProperty FullName

# Fichiers embarqués : le serveur, sa config et ses bibliothèques (pas les tests).
$payload = Get-ChildItem $bin -File | Where-Object { $_.Name -notlike 'PLLDerot.Tests*' } |
           ForEach-Object { "/resource:`"$($_.FullName)`",payload/$($_.Name)" }

$out = Join-Path $dist 'PLLDerot-Setup-1.0.exe'
& $csc /nologo /noconfig /target:winexe /platform:anycpu /optimize+ /langversion:7.3 `
    "/win32manifest:$(Join-Path $root 'setup\admin.manifest')" `
    "/reference:$fw\System.dll" "/reference:$fw\System.Core.dll" "/reference:$fw\System.Drawing.dll" "/reference:$fw\System.Windows.Forms.dll" `
    @payload "/out:$out" (Join-Path $root 'setup\Setup.cs')
if ($LASTEXITCODE -ne 0) { throw 'Échec de compilation de l''installateur' }
Write-Host "OK -> $out" -ForegroundColor Green
