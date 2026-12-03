# Compile ASCOM.PLLDerot.exe avec le compilateur Roslyn des Build Tools Visual Studio
# (aucun SDK .NET nécessaire). Cible : .NET Framework 4.8.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$lib  = Join-Path $root 'lib'
$bin  = Join-Path $root 'bin'
$fw   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'

# Compilateur : Build Tools VS (n'importe quelle version) puis repli sur csc .NET Framework (C# 5, insuffisant).
$csc = Get-ChildItem 'C:\Program Files (x86)\Microsoft Visual Studio','C:\Program Files\Microsoft Visual Studio' -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
       Where-Object { $_.FullName -match '\\Roslyn\\csc\.exe$' } | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { throw "Compilateur Roslyn introuvable : installez 'Build Tools for Visual Studio' (charge de travail .NET desktop)." }

# Bibliothèques ASCOM + Newtonsoft : copiées depuis le driver PrimaLuceLab extrait si lib\ est vide.
New-Item -ItemType Directory -Force $lib, $bin | Out-Null
$needed = 'ASCOM.DeviceInterfaces.dll','ASCOM.Utilities.dll','ASCOM.Exceptions.dll','ASCOM.Astrometry.dll','ASCOM.Attributes.dll','Newtonsoft.Json.dll'
$src = Join-Path (Split-Path -Parent $root) '_analyse\ascom\{app}'
foreach ($n in $needed) {
    if (-not (Test-Path (Join-Path $lib $n))) {
        if (-not (Test-Path (Join-Path $src $n))) { throw "Bibliothèque manquante : $n (placez-la dans $lib)" }
        Copy-Item (Join-Path $src $n) $lib
    }
}

$refs = @("$fw\System.dll","$fw\System.Core.dll","$fw\System.Drawing.dll","$fw\System.Windows.Forms.dll",
          "$lib\ASCOM.DeviceInterfaces.dll","$lib\ASCOM.Utilities.dll","$lib\ASCOM.Exceptions.dll","$lib\Newtonsoft.Json.dll") |
        ForEach-Object { "/reference:`"$_`"" }
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { "`"$($_.FullName)`"" }
$out = Join-Path $bin 'ASCOM.PLLDerot.exe'

& $csc /nologo /noconfig /target:winexe /platform:anycpu /optimize+ /langversion:7.3 /nowarn:1701,1702 `
    "/out:$out" @refs @sources
if ($LASTEXITCODE -ne 0) { throw "Échec de compilation" }

foreach ($n in $needed) { Copy-Item (Join-Path $lib $n) $bin -Force }
Copy-Item (Join-Path $root 'src\app.config') (Join-Path $bin 'ASCOM.PLLDerot.exe.config') -Force
Write-Host "OK -> $out" -ForegroundColor Green
