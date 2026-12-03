# Compile et lance le banc de test hors matériel (faux PWI4 + ARCO simulé). Lancer build.ps1 avant.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$bin = Join-Path $root 'bin'
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Get-ChildItem 'C:\Program Files (x86)\Microsoft Visual Studio','C:\Program Files\Microsoft Visual Studio' -Recurse -Filter csc.exe -ErrorAction SilentlyContinue |
       Where-Object { $_.FullName -match '\\Roslyn\\csc\.exe$' } | Select-Object -First 1 -ExpandProperty FullName
$out = Join-Path $bin 'PLLDerot.Tests.exe'
& $csc /nologo /noconfig /target:exe /langversion:7.3 "/out:$out" `
    "/reference:$fw\System.dll" "/reference:$fw\System.Core.dll" "/reference:$fw\Microsoft.CSharp.dll" `
    "/reference:$bin\ASCOM.PLLDerot.exe" "/reference:$bin\Newtonsoft.Json.dll" "/reference:$bin\ASCOM.DeviceInterfaces.dll" "/reference:$bin\ASCOM.Exceptions.dll" `
    (Join-Path $root 'tests\Tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'compilation des tests' }
& $out
exit $LASTEXITCODE
