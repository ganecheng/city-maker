param(
    [switch]$AllMods,
    [switch]$DevMode,
    [switch]$Wait,
    [string]$Window = "1600x900"
)

$ErrorActionPreference = "Stop"
$gameDir = if ($env:CS2_PATH) { $env:CS2_PATH } else { "C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II" }
$exe = Join-Path $gameDir "Cities2.exe"
if (-not (Test-Path $exe)) {
    throw "Cities2.exe not found: $exe (set CS2_PATH to the game install folder)"
}
if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
    Write-Host "STOP: Cities2.exe is already running"
    exit 2
}
if (-not (Get-Process -Name steam -ErrorAction SilentlyContinue)) {
    Write-Host "WARN: Steam is not running; the game may fail to initialize Steam services"
}

$flags = @()
if (-not $AllMods) {
    # Only local mods (Mods folder); Paradox mods are disabled. The trailing '-' in
    # -disableCodeModding- is intentional (same trick as Placemaker's runner).
    $flags += "-disableModding"
    $flags += "-disableCodeModding-"
}
$flags += "-noSplash"
if ($Window -match '^(\d+)x(\d+)$') {
    $flags += "-screen-fullscreen"
    $flags += "0"
    $flags += "-screen-width"
    $flags += $Matches[1]
    $flags += "-screen-height"
    $flags += $Matches[2]
}
if ($DevMode) {
    $flags += "-developerMode"
}

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exe
$psi.Arguments = ($flags -join " ")
$psi.WorkingDirectory = $gameDir
$psi.UseShellExecute = $false
$psi.EnvironmentVariables["SteamAppId"] = "949230"
$psi.EnvironmentVariables["SteamGameId"] = "949230"

$p = [System.Diagnostics.Process]::Start($psi)
Write-Host "started Cities2.exe PID $($p.Id): $($psi.Arguments)"
if ($Wait) {
    $p.WaitForExit()
    Write-Host "game closed (exit $($p.ExitCode))"
}
