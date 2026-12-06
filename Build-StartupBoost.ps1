<#
.SYNOPSIS
Baut das Plugin "Startup Boost" nach Tools\StartupBoost\dist\Senfdeckel-StartupBoost\ und prueft es auf Wunsch offline.

.DESCRIPTION
- Kompiliert mit dem in Windows enthaltenen csc.exe (.NET Framework 4, C# 5), wie die anderen eigenen Plugins.
- Referenzen: BepInEx.dll und 0Harmony.dll aus dem BepInExPack in downloads\ (Version laut Tools\mods.json), UnityEngine
  aus server\valheim_server_Data\Managed. Keine Abhaengigkeit zu Valheim, Jotunn oder anderen Mods.
- -Test: baut test\StartupBoostTest.cs nach test\bin\ und prueft Config Batch (Dateien mit/ohne Buendelung bytegleich) und
  Type Name Cache (gegen das echte AccessTools.TypeByName, mit den Assemblies aus client-ladezeit). Ausgabe in
  test\bin\test-last.txt.
- -NoBuild: nicht neu kompilieren (csc baut nicht bitgleich; so bleibt der gepruefte SHA256 erhalten).
- -InstallTo: kopiert die DLL nach <Ziel>\BepInEx\plugins\Senfdeckel-StartupBoost\. Nur Testkopien *-ladezeit*.
  -Remove nimmt sie dort wieder heraus.
- Ergebnis: dist\Senfdeckel-StartupBoost\StartupBoost.dll und dist\Senfdeckel-StartupBoost.sha256.txt.
  Gehoert zu Server und Spielern nach BepInEx\plugins\Senfdeckel-StartupBoost\.

.EXAMPLE
.\Tools\StartupBoost\Build-StartupBoost.ps1 -Test
#>
[CmdletBinding()]
param([switch]$Test, [switch]$NoBuild, [string]$InstallTo, [switch]$Remove)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $here)
$src = Join-Path $here 'src'
$out = Join-Path $here 'dist\Senfdeckel-StartupBoost'
$dll = Join-Path $out 'StartupBoost.dll'

if ($InstallTo) {
    $t = (Resolve-Path $InstallTo).Path.TrimEnd('\')
    if ($t -notmatch '^C:\\Valheim\\(client|server)-ladezeit[^\\]*$') { throw "Nur Testkopien *-ladezeit*: $t" }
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

$mods = Get-Content (Join-Path $root 'Tools\mods.json') -Raw | ConvertFrom-Json
$bep = $mods.packages | Where-Object { $_.kind -eq 'bepinex' } | Select-Object -First 1
$core = Join-Path $root ("downloads\{0}-{1}-{2}\extracted\BepInExPack_Valheim\BepInEx\core" -f $bep.namespace, $bep.name, $bep.version)
foreach ($n in 'BepInEx.dll', '0Harmony.dll') { if (-not (Test-Path (Join-Path $core $n))) { throw "$n fehlt in $core. Erst Tools\Install-Mods.ps1 -DownloadOnly." } }
$managed = Join-Path $root 'server\valheim_server_Data\Managed'
$gameRefs = 'UnityEngine.dll', 'UnityEngine.CoreModule.dll', 'netstandard.dll' | ForEach-Object { Join-Path $managed $_ } | Where-Object { Test-Path $_ }
if (-not ($gameRefs | Where-Object { $_ -like '*\UnityEngine.CoreModule.dll' })) { throw "UnityEngine.CoreModule.dll fehlt in $managed." }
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
    $lines = foreach ($f in Get-ChildItem $out -File) { '{0}  {1}  {2} Byte' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash, $f.Name, $f.Length }
    $lines | Set-Content (Join-Path $here 'dist\Senfdeckel-StartupBoost.sha256.txt') -Encoding ASCII
    $lines | ForEach-Object { Write-Host $_ }
    Write-Host "Gebaut: $out (gegen BepInEx $($bep.version))"
}

if ($Test) {
    $bin = Join-Path $here 'test\bin'
    New-Item -ItemType Directory -Force $bin | Out-Null
    $exe = Join-Path $bin 'StartupBoostTest.exe'
    $testFiles = @(Get-ChildItem (Join-Path $here 'test') -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName)
    $cscOut = & $csc /nologo /target:exe /platform:x64 /codepage:65001 /nowarn:1701,1702 ("/out:" + $exe) @refArgs ("/r:" + $dll) @testFiles
    if ($LASTEXITCODE -ne 0) { $cscOut | ForEach-Object { Write-Host $_ }; throw 'Test kompilieren fehlgeschlagen.' }
    '<?xml version="1.0"?><configuration><runtime><loadFromRemoteSources enabled="true"/></runtime></configuration>' |
        Set-Content ($exe + '.config') -Encoding ASCII
    $workDir = Join-Path $bin 'work'
    $cli = Join-Path $root 'client-ladezeit'
    $asmDirs = @((Join-Path $cli 'BepInEx\plugins'), (Join-Path $cli 'valheim_Data\Managed'))
    foreach ($d in $asmDirs) { if (-not (Test-Path $d)) { throw "$d fehlt (Typtest braucht client-ladezeit)." } }
    $log = Join-Path $bin 'test-last.txt'
    & $exe $dll $core $workDir @asmDirs *> $log
    $code = $LASTEXITCODE
    Get-Content $log | Where-Object { $_ -match 'FALSCH|Faelle|Ausnahme|Original:|gepatchtes|Typtest' } | ForEach-Object { Write-Host $_ }
    if ($code -ne 0) { throw "Offline-Test: Fehler (Exit $code), Ausgabe in $log" }
    Write-Host "Offline-Test bestanden ($log)"
}
