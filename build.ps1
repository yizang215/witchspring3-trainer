param(
    [switch]$Install,
    [string]$GameDir = ''
)
$ErrorActionPreference = 'Stop'

function Find-WS3Dir {
    $roots = New-Object System.Collections.Generic.List[string]
    foreach ($key in @(
        'HKCU:\Software\Valve\Steam',
        'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam',
        'HKLM:\SOFTWARE\Valve\Steam'
    )) {
        if (Test-Path $key) {
            $props = Get-ItemProperty $key -ErrorAction SilentlyContinue
            foreach ($p in @($props.SteamPath, $props.InstallPath)) {
                if ($p -and (Test-Path $p) -and (-not $roots.Contains($p))) { $roots.Add($p) }
            }
        }
    }
    foreach ($d in @('C:', 'D:', 'E:', 'F:', 'G:')) {
        foreach ($sub in @('Steam', 'steam', 'Program Files (x86)\Steam', 'Program Files\Steam')) {
            $cand = "$d\$sub"
            if ((Test-Path $cand -ErrorAction SilentlyContinue) -and (-not $roots.Contains($cand))) { $roots.Add($cand) }
        }
    }
    $libs = New-Object System.Collections.Generic.List[string]
    foreach ($r in $roots) {
        if (-not $libs.Contains($r)) { $libs.Add($r) }
        $vdf = Join-Path $r 'steamapps\libraryfolders.vdf'
        if (Test-Path $vdf) {
            $txt = Get-Content $vdf -Raw -Encoding UTF8
            foreach ($m in [regex]::Matches($txt, '"path"\s*"([^"]+)"')) {
                $lib = $m.Groups[1].Value -replace '\\\\', '\'
                if ((Test-Path $lib) -and (-not $libs.Contains($lib))) { $libs.Add($lib) }
            }
        }
    }
    foreach ($lib in $libs) {
        $cand = Join-Path $lib 'steamapps\common\WitchSpring3'
        if (Test-Path (Join-Path $cand 'WitchSpring3 ReFine.exe')) { return $cand }
    }
    return $null
}

$game = if ($GameDir) { $GameDir } else { Find-WS3Dir }
if (-not $game -or -not (Test-Path (Join-Path $game 'WitchSpring3 ReFine.exe'))) {
    throw '未能自动定位 WitchSpring3 目录，请通过 -GameDir 指定。'
}

$managed = Join-Path $game 'WitchSpring3 ReFine_Data\Managed'
$core = Join-Path $game 'BepInEx\core'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = Join-Path $PSScriptRoot 'src\WS3Trainer.cs'
$dist = Join-Path $PSScriptRoot 'dist'
$out = Join-Path $dist 'WS3Trainer.dll'

New-Item -ItemType Directory -Force -Path $dist | Out-Null

$refs = @(
    (Join-Path $managed 'Assembly-CSharp.dll'),
    (Join-Path $managed 'UnityEngine.dll'),
    (Join-Path $managed 'UnityEngine.CoreModule.dll'),
    (Join-Path $managed 'UnityEngine.IMGUIModule.dll'),
    (Join-Path $managed 'UnityEngine.InputLegacyModule.dll'),
    (Join-Path $managed 'UnityEngine.TextRenderingModule.dll'),
    (Join-Path $managed 'UnityEngine.UI.dll'),
    (Join-Path $managed 'netstandard.dll'),
    (Join-Path $core 'BepInEx.dll'),
    (Join-Path $core '0Harmony.dll')
)
foreach ($r in $refs) {
    if (-not (Test-Path $r)) { throw "missing reference: $r (ensure BepInEx 5 is installed)" }
}

$argList = @('/nologo', '/target:library', '/platform:x64', '/optimize+', '/warn:2', "/out:$out", '/langversion:5')
foreach ($r in $refs) { $argList += "/r:$r" }
$argList += $src

& $csc $argList
if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }
Write-Host "BUILD OK -> $out ($((Get-Item $out).Length) bytes)"

if ($Install) {
    $plugins = Join-Path $game 'BepInEx\plugins'
    New-Item -ItemType Directory -Force -Path $plugins | Out-Null
    $old = Join-Path $plugins 'WitchSpring3GUIMod.dll'
    if (Test-Path $old) {
        Move-Item -Force $old "$old.disabled"
        Write-Host 'old mod disabled -> WitchSpring3GUIMod.dll.disabled'
    }
    Copy-Item -Force $out (Join-Path $plugins 'WS3Trainer.dll')
    Write-Host "installed -> $(Join-Path $plugins 'WS3Trainer.dll')"
}
