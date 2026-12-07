<#
.SYNOPSIS
Baut das Plugin "Startup Boost" nach Tools\StartupBoost\<Dist>\Senfdeckel-StartupBoost\ und prueft es auf Wunsch offline.

.DESCRIPTION
- Kompiliert mit dem in Windows enthaltenen csc.exe (.NET Framework 4, C# 5), wie die anderen eigenen Plugins.
- Referenzen (nur lesen): BepInEx.dll und 0Harmony.dll aus <Game>\BepInEx\core, UnityEngine aus <Game>\valheim_Data\Managed
  (seit 1.1.0 auch UnityEngine.AssetBundleModule fuer den Buendel-Cache). Keine Abhaengigkeit zu Valheim, Jotunn oder Mods.
- Ausgabe: <Dist>\Senfdeckel-StartupBoost\StartupBoost.dll und <Dist>\Senfdeckel-StartupBoost.sha256.txt. Standard ist
  dist-1.1.0. Der Ordner dist\ ist die eingefrorene 1.0.0 (C1B3C526..., steckt in Version 2.0.0, Build-Installer liest sie
  von dort) und wird von diesem Skript nicht mehr beschrieben.
- -Test: baut test\*.cs nach test\bin\ und prueft Config Batch (Dateien mit/ohne Buendelung bytegleich), Type Name Cache
  (gegen das echte AccessTools.TypeByName, mit den Assemblies aus <Game>) und den Buendel-Cache (Format, Schluessel, Ablage,
  Entscheidung je Ladeaufruf; dazu die echten Buendel aus den Mod-DLLs von <Game> und, falls vorhanden, echte LZ4-Kopien aus
  dem Prototyp-Lauf). Danach der Bindungstest test\Test-Bindung.ps1. Ausgabe in test\bin\test-last.txt.
  Startet weder Server noch Client.
- -NoBuild: nicht neu kompilieren (csc baut nicht bitgleich; so bleibt der gepruefte SHA256 erhalten).
- -InstallTo: kopiert die DLL nach <Ziel>\BepInEx\plugins\Senfdeckel-StartupBoost\. Nur Testkopien client-*/server-*
  im Projektordner, nie client-pov721, server-pov721 oder server. -Remove nimmt sie dort wieder heraus.
  Gehoert zu Server und Spielern nach BepInEx\plugins\Senfdeckel-StartupBoost\.

.EXAMPLE
.\Tools\StartupBoost\Build-StartupBoost.ps1 -Test
.\Tools\StartupBoost\Build-StartupBoost.ps1 -NoBuild -Test
#>
[CmdletBinding()]
param([switch]$Test, [switch]$NoBuild, [string]$InstallTo, [switch]$Remove, [string]$Game = 'client-pov721', [string]$Dist = 'dist-1.1.0')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $here)
$src = Join-Path $here 'src'
if ($Dist -notmatch '^dist-[0-9A-Za-z.\-]+$') { throw "Ausgabeordner '$Dist' nicht erlaubt: dist\ ist die eingefrorene 1.0.0, neue Versionen bauen nach dist-<Version>." }
$out = Join-Path $here "$Dist\Senfdeckel-StartupBoost"
$dll = Join-Path $out 'StartupBoost.dll'

if ($InstallTo) {
    $t = (Resolve-Path $InstallTo).Path.TrimEnd('\')
    if ($t -notmatch '^C:\\Valheim\\(client|server)-[^\\]+$' -or $t -match '\\(client|server)-pov721$') { throw "Nur Testkopien client-*/server-* (nicht pov721): $t" }
    $dest = Join-Path $t 'BepInEx\plugins\Senfdeckel-StartupBoost'
    if ($Remove) {
        if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
        Write-Host "Entfernt aus $t"
        return
    }
    if (-not (Test-Path $dll)) { throw "$dll fehlt (erst bauen)." }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item $dll $dest -Force
    Write-Host ('Eingespielt nach {0}: {1}' -f $dest, (Get-FileHash (Join-Path $dest 'StartupBoost.dll') -Algorithm SHA256).Hash)
    return
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4) nicht gefunden.' }

$gameDir = Join-Path $root $Game
$core = Join-Path $gameDir 'BepInEx\core'
foreach ($n in 'BepInEx.dll', '0Harmony.dll', 'Mono.Cecil.dll') { if (-not (Test-Path (Join-Path $core $n))) { throw "$n fehlt in $core." } }
$managed = Join-Path $gameDir 'valheim_Data\Managed'
$need = 'UnityEngine.dll', 'UnityEngine.CoreModule.dll', 'UnityEngine.AssetBundleModule.dll'
foreach ($n in $need) { if (-not (Test-Path (Join-Path $managed $n))) { throw "$n fehlt in $managed." } }
$gameRefs = ($need + 'netstandard.dll') | ForEach-Object { Join-Path $managed $_ } | Where-Object { Test-Path $_ }
$refArgs = @(("/r:" + (Join-Path $core 'BepInEx.dll')), ("/r:" + (Join-Path $core '0Harmony.dll')), '/r:System.dll', '/r:System.Core.dll') +
           ($gameRefs | ForEach-Object { "/r:$_" })

if ($NoBuild) {
    if (-not (Test-Path $dll)) { throw "$dll fehlt (ohne -NoBuild bauen)." }
    Write-Host ('Ohne Neubau, vorhandene DLL: {0}' -f (Get-FileHash $dll -Algorithm SHA256).Hash)
} else {
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    New-Item -ItemType Directory -Force $out | Out-Null
    $srcFiles = @(Get-ChildItem $src -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
    $cscOut = & $csc /nologo /target:library /platform:anycpu /optimize+ /codepage:65001 /warnaserror+ /nowarn:1701,1702 ("/out:" + $dll) @refArgs @srcFiles
    if ($LASTEXITCODE -ne 0) { $cscOut | ForEach-Object { Write-Host $_ }; throw 'Kompilieren fehlgeschlagen.' }
    Copy-Item (Join-Path $here 'NOTICE.txt') $out -Force
    $lines = foreach ($f in Get-ChildItem $out -File) { '{0}  {1}  {2} Byte' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash, $f.Name, $f.Length }
    $lines | Set-Content (Join-Path $here "$Dist\Senfdeckel-StartupBoost.sha256.txt") -Encoding ASCII
    $lines | ForEach-Object { Write-Host $_ }
    Write-Host "Gebaut: $out (gegen $Game)"
}

if ($Test) {
    $bin = Join-Path $here 'test\bin'
    New-Item -ItemType Directory -Force $bin | Out-Null
    $exe = Join-Path $bin 'StartupBoostTest.exe'
    $testFiles = @(Get-ChildItem (Join-Path $here 'test') -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
    $cscOut = & $csc /nologo /target:exe /platform:x64 /codepage:65001 /nowarn:1701,1702 ("/out:" + $exe) @refArgs ("/r:" + (Join-Path $core 'Mono.Cecil.dll')) ("/r:" + $dll) @testFiles
    if ($LASTEXITCODE -ne 0) { $cscOut | ForEach-Object { Write-Host $_ }; throw 'Test kompilieren fehlgeschlagen.' }
    '<?xml version="1.0"?><configuration><runtime><loadFromRemoteSources enabled="true"/><gcAllowVeryLargeObjects enabled="true"/></runtime></configuration>' |
        Set-Content ($exe + '.config') -Encoding ASCII
    $workDir = Join-Path $bin 'work'
    $asmDirs = @((Join-Path $gameDir 'BepInEx\plugins'), $managed)
    foreach ($d in $asmDirs) { if (-not (Test-Path $d)) { throw "$d fehlt (Typtest braucht $Game)." } }
    $env:STARTUPBOOST_TEST_PLUGINS = $asmDirs[0]
    $copies = Join-Path $root '_papierkorb\20261206\client-ladezeit\BepInEx\cache\SenfdeckelBundleCache'
    $env:STARTUPBOOST_TEST_COPIES = $(if (Test-Path $copies) { $copies } else { '' })
    $log = Join-Path $bin 'test-last.txt'
    & $exe $dll $core $workDir @asmDirs *> $log
    $code = $LASTEXITCODE
    Get-Content $log | Where-Object { $_ -match 'FALSCH|Faelle|Ausnahme|Original:|gepatchtes|Typtest|echte|hinweis' } | ForEach-Object { Write-Host $_ }
    if ($code -ne 0) { throw "Offline-Test: Fehler (Exit $code), Ausgabe in $log" }
    Write-Host "Offline-Test bestanden ($log)"
    & (Join-Path $here 'test\Test-Bindung.ps1') -Game $Game -Dll $dll
    if ($LASTEXITCODE -ne 0) { throw 'Bindungstest: Abweichung.' }
}
