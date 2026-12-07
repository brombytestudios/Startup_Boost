<#
.SYNOPSIS
Bindungstest von Startup Boost gegen einen Spielordner (Mono.Cecil, nur lesen). Startet weder Server noch Client.

.DESCRIPTION
1. Jeder Verweis der gebauten DLL auf Unity, BepInEx und Harmony muss sich in den Dateien des Spielordners aufloesen.
2. Annahmen des Buendel-Caches ueber Unity:
   - die fuenf gepatchten Ueberladungen von AssetBundle.LoadFromStream/LoadFromMemory gibt es genau so,
   - keine davon ruft eine andere oeffentliche Ueberladung (sonst wuerde ein Aufruf doppelt behandelt),
   - RecompressAssetBundleAsync, LoadFromFile(string), BuildCompression.LZ4Runtime und die gelesenen Eigenschaften des
     Umpack-Auftrags sind vorhanden.
3. Uebersicht, wie die Mods des Pakets ihre Buendel laden. Async- und CRC-Aufrufe behandelt der Cache nicht; sie sind
   nur ein Hinweis (kein Fehler), solange dort keine grossen LZMA-Buendel liegen.
Exit 1 bei einer Abweichung.

.EXAMPLE
.\Tools\StartupBoost\test\Test-Bindung.ps1
#>
[CmdletBinding()]
param([string]$Game = 'client-pov721', [string]$Dll)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$mod = Split-Path -Parent $here
$root = Split-Path -Parent (Split-Path -Parent $mod)
if (-not $Dll) { $Dll = Join-Path $mod 'dist-1.1.0\Senfdeckel-StartupBoost\StartupBoost.dll' }
$script:bad = 0
function Report([bool]$ok, [string]$text) { if ($ok) { "  ok    $text" } else { $script:bad++; "  FEHL  $text" } }

'== Bindung gegen ' + $Game
$core = Join-Path $root "$Game\BepInEx\core"
$managed = Join-Path $root "$Game\valheim_Data\Managed"
Add-Type -Path (Join-Path $core 'Mono.Cecil.dll')
$res = New-Object Mono.Cecil.DefaultAssemblyResolver
$res.AddSearchDirectory($managed); $res.AddSearchDirectory($core)
$rp = New-Object Mono.Cecil.ReaderParameters; $rp.AssemblyResolver = $res; $rp.InMemory = $true
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Dll, $rp)
"  DLL $((Get-FileHash $Dll -Algorithm SHA256).Hash.Substring(0, 16)), Version $($asm.Name.Version), Verweise: " + (($asm.MainModule.AssemblyReferences | ForEach-Object { $_.Name }) -join ', ')
$refs = 0; $missing = @()
foreach ($m in $asm.MainModule.GetMemberReferences()) {
    $scope = $m.DeclaringType.Scope.Name
    if ($scope -match '^(mscorlib|System|System\.Core)$') { continue }
    $refs++
    $ok = $false
    try { $ok = $null -ne $m.Resolve() } catch { $ok = $false }
    if (-not $ok) { $missing += "$scope : $($m.FullName)" }
}
if ($missing.Count) { $script:bad++; $missing | ForEach-Object { "  FEHLT $_" } } else { "  ok    $refs Verweise auf Unity, BepInEx und Harmony loesen sich auf" }

$abAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'UnityEngine.AssetBundleModule.dll'), $rp)
$ab = $abAsm.MainModule.GetTypes() | Where-Object { $_.FullName -eq 'UnityEngine.AssetBundle' }
function Sig($m) { $m.Name + '(' + (($m.Parameters | ForEach-Object { $_.ParameterType.Name }) -join ',') + ')' }
$pub = @{}
foreach ($m in $ab.Methods | Where-Object { $_.IsPublic -and $_.IsStatic }) { $pub[(Sig $m)] = $m }
$patched = 'LoadFromStream(Stream)', 'LoadFromStream(Stream,UInt32)', 'LoadFromStream(Stream,UInt32,UInt32)', 'LoadFromMemory(Byte[])', 'LoadFromMemory(Byte[],UInt32)'
foreach ($s in $patched) {
    $m = $pub[$s]
    Report ($null -ne $m -and $m.ReturnType.Name -eq 'AssetBundle') "AssetBundle.$s vorhanden, liefert AssetBundle"
    if ($m) {
        $callsPublic = @($m.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.FullName -eq 'UnityEngine.AssetBundle' } |
            ForEach-Object { $_.Operand.Resolve() } | Where-Object { $_ -and $_.IsPublic })
        Report ($callsPublic.Count -eq 0) "AssetBundle.$s ruft keine andere oeffentliche Ueberladung"
    }
}
$allLoads = @($pub.Keys | Where-Object { $_ -match '^LoadFrom(Stream|Memory)\(' } | Sort-Object)
Report (($allLoads -join ' ') -eq (($patched | Sort-Object) -join ' ')) ("alle synchronen Stream-/Memory-Ueberladungen sind abgedeckt: " + ($allLoads -join ' '))
Report ($pub.ContainsKey('LoadFromFile(String)')) 'AssetBundle.LoadFromFile(String) vorhanden (laedt die Kopie)'
Report ($pub.ContainsKey('RecompressAssetBundleAsync(String,String,BuildCompression,UInt32,ThreadPriority)')) 'AssetBundle.RecompressAssetBundleAsync(String,String,BuildCompression,UInt32,ThreadPriority) vorhanden'
$op = $abAsm.MainModule.GetTypes() | Where-Object { $_.FullName -eq 'UnityEngine.AssetBundleRecompressOperation' }
$props = @($op.Properties | ForEach-Object Name)
Report (($props -contains 'success') -and ($props -contains 'result') -and ($props -contains 'humanReadableResult')) 'Umpack-Auftrag hat success, result, humanReadableResult'
$coreAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'UnityEngine.CoreModule.dll'), $rp)
$bc = $coreAsm.MainModule.GetTypes() | Where-Object { $_.FullName -eq 'UnityEngine.BuildCompression' }
Report ($bc -and @($bc.Fields | Where-Object { $_.Name -eq 'LZ4Runtime' -and $_.IsStatic }).Count -eq 1) 'BuildCompression.LZ4Runtime vorhanden'
$src = Get-Content (Join-Path $mod 'src\BundleCache.cs') -Raw
Report ($src -match 'BuildCompression\.LZ4Runtime' -and $src -notmatch 'LoadFromFileAsync|LoadFromStreamAsync|LoadFromMemoryAsync') 'BundleCache.cs packt nach LZ4Runtime um und fasst keine Async-Aufrufe an'
$coreAsm.Dispose(); $abAsm.Dispose(); $asm.Dispose()

'== Ladeaufrufe der Mods in ' + $Game + ' (Hinweis)'
$plugins = Join-Path $root "$Game\BepInEx\plugins"
$rp2 = New-Object Mono.Cecil.ReaderParameters; $rp2.InMemory = $false
$agg = @{}; $special = @()
foreach ($f in Get-ChildItem $plugins -Recurse -Filter '*.dll') {
    try { $a = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($f.FullName, $rp2) } catch { continue }
    $calls = @($a.MainModule.GetMemberReferences() | Where-Object { $_.DeclaringType.FullName -eq 'UnityEngine.AssetBundle' -and $_.Name -like 'LoadFrom*' } |
        ForEach-Object { $_.Name + '(' + (($_.Parameters | ForEach-Object { $_.ParameterType.Name }) -join ',') + ')' })
    foreach ($c in $calls) { if (-not $agg.ContainsKey($c)) { $agg[$c] = 0 }; $agg[$c]++
        if ($c -match 'Async|UInt32') { $special += "$($f.Name): $c" } }
    $a.Dispose()
}
$agg.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { '  {0,3} DLLs  {1}' -f $_.Value, $_.Key }
if ($special.Count) { $special | ForEach-Object { "  hinweis  nicht vom Cache behandelt: $_" } } else { '  kein Mod nutzt Async- oder CRC-Ueberladungen' }

if ($script:bad) { "ERGEBNIS Bindung: $($script:bad) Abweichung(en)"; exit 1 } else { 'ERGEBNIS Bindung: alles in Ordnung'; exit 0 }
