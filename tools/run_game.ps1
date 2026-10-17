# One-command dev entry point for the Grand Strategy project.
#
#   tools\run_game.ps1            launch the Godot map prototype
#   tools\run_game.ps1 map        regenerate + validate the map data
#   tools\run_game.ps1 check      validate existing map data
#   tools\run_game.ps1 test       run the C# simulation tests
#   tools\run_game.ps1 all        map + test + launch
#
# Godot is located from $env:GODOT_BIN, then tools\bin\, then PATH.

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('game', 'map', 'check', 'test', 'all')]
    [string]$Task = 'game',

    [string]$Python = '',
    [string]$Godot = '',
    [switch]$Shot,
    [string]$ShotPath = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Resolve-Python {
    param([string]$Explicit)
    if ($Explicit) { return $Explicit }
    $candidates = @()
    if ($env:GS_PYTHON) { $candidates += $env:GS_PYTHON }
    $candidates += (Get-Command python -ErrorAction SilentlyContinue).Source
    $candidates += (Get-Command python3 -ErrorAction SilentlyContinue).Source
    foreach ($candidate in $candidates) {
        if (-not $candidate) { continue }
        $probe = & $candidate -c "import numpy, PIL; print('ok')" 2>&1
        if ($LASTEXITCODE -eq 0 -and ($probe -join ' ') -match 'ok') { return $candidate }
    }
    throw "No Python with numpy + Pillow found. Set `$env:GS_PYTHON or pass -Python <path>."
}

function Resolve-Godot {
    param([string]$Explicit)
    if ($Explicit) { return $Explicit }
    if ($env:GODOT_BIN) { return $env:GODOT_BIN }
    $local = Get-ChildItem -Path (Join-Path $root 'tools\bin') -Recurse -Filter 'Godot_v*_console.exe' -ErrorAction SilentlyContinue
    if ($local) {
        # Prefer the plain build; the .NET/mono build is only needed once C# is wired into the engine.
        $plain = $local | Where-Object { $_.FullName -notmatch 'mono' } |
            Sort-Object FullName -Descending | Select-Object -First 1
        if ($plain) { return $plain.FullName }
        return ($local | Sort-Object FullName -Descending | Select-Object -First 1).FullName
    }
    $onPath = Get-Command godot -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    throw "Godot not found. Put it under tools\bin\, add it to PATH, or set `$env:GODOT_BIN."
}

function Invoke-MapBuild {
    $py = Resolve-Python -Explicit $Python
    Write-Host '[1/2] building map data ...' -ForegroundColor Cyan
    & $py 'tools\mapgen\build_map.py'
    if ($LASTEXITCODE -ne 0) { throw 'map generation failed' }
    Write-Host '[2/2] validating map data ...' -ForegroundColor Cyan
    & $py 'tools\mapgen\validate_map.py'
    if ($LASTEXITCODE -ne 0) { throw 'map validation failed' }
}

function Invoke-MapCheck {
    $py = Resolve-Python -Explicit $Python
    & $py 'tools\mapgen\validate_map.py'
    if ($LASTEXITCODE -ne 0) { throw 'map validation failed' }
}

function Invoke-Tests {
    Write-Host 'running simulation tests ...' -ForegroundColor Cyan
    dotnet test --nologo
    if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}

function Invoke-Game {
    $exe = Resolve-Godot -Explicit $Godot
    $argList = @('--path', $root, '--rendering-driver', 'opengl3')
    $userArgs = @()
    if ($Shot) {
        if (-not $ShotPath) {
            $ShotPath = Join-Path $root 'docs\screenshots\phase1_world.png'
        }
        $userArgs += "--screenshot=$ShotPath"
        $userArgs += '--shot-delay=10'
    }
    if ($userArgs.Count -gt 0) { $argList += '--'; $argList += $userArgs }
    Write-Host "launching $exe" -ForegroundColor Cyan
    & $exe @argList
}

switch ($Task) {
    'map' { Invoke-MapBuild }
    'check' { Invoke-MapCheck }
    'test' { Invoke-Tests }
    'all' { Invoke-MapBuild; Invoke-Tests; Invoke-Game }
    default { Invoke-Game }
}
