param(
    [switch]$AllMods,
    [switch]$DevMode,
    [switch]$Wait,
    [switch]$KeepSettings,
    [switch]$RestoreOnly,
    [string]$Window = "1600x900"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$gameDir = if ($env:CS2_PATH) { $env:CS2_PATH } else { "C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II" }
$exe = Join-Path $gameDir "Cities2.exe"
$userData = Join-Path $env:USERPROFILE "AppData\LocalLow\Colossal Order\Cities Skylines II"
$backupDir = Join-Path $root ".qwen\dev-run\settings-backup"
$settingsFiles = @("Settings.coc", "launcher-settings.json")

function Write-NoBom([string]$path, [string]$text) {
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding $false))
}

function Get-Cs2Processes {
    $result = @()
    $result += @(Get-Process -Name Cities2 -ErrorAction SilentlyContinue)
    $result += @(Get-Process -Name "Paradox Launcher" -ErrorAction SilentlyContinue)
    return $result
}

function Restore-DevSettings {
    if (-not (Test-Path -LiteralPath $backupDir)) { return $false }
    if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
        Write-Host "WARN: Cities2.exe is running; not restoring settings now (use -RestoreOnly after it closes)"
        return $false
    }
    $manifest = Join-Path $backupDir "files.txt"
    if (Test-Path -LiteralPath $manifest) {
        foreach ($name in @(Get-Content -LiteralPath $manifest)) {
            $name = "$name".Trim()
            if (-not $name) { continue }
            $src = Join-Path $backupDir $name
            if (Test-Path -LiteralPath $src) {
                Copy-Item -LiteralPath $src -Destination (Join-Path $userData $name) -Force
            }
        }
    }
    Remove-Item -LiteralPath $backupDir -Recurse -Force
    Write-Host "user settings restored (display mode, resolution, edge scrolling, graphics)"
    return $true
}

function Save-DevSettings {
    if (Test-Path -LiteralPath $backupDir) {
        Write-Host "found a settings backup from an earlier run; restoring it first"
        [void](Restore-DevSettings)
    }
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
    $present = @()
    foreach ($name in $settingsFiles) {
        $src = Join-Path $userData $name
        if (Test-Path -LiteralPath $src) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $backupDir $name) -Force
            $present += $name
        }
    }
    Set-Content -LiteralPath (Join-Path $backupDir "files.txt") -Value $present -Encoding ASCII
    Write-Host ("saved user settings to " + $backupDir)
}

function Apply-DevProfile([int]$width, [int]$height) {
    $ls = Join-Path $userData "launcher-settings.json"
    if (Test-Path -LiteralPath $ls) {
        $j = Get-Content -LiteralPath $ls -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $j.PSObject.Properties["system"]) {
            $j | Add-Member -NotePropertyName "system" -NotePropertyValue (New-Object PSObject)
        }
        $sys = $j.system
        $sys | Add-Member -NotePropertyName "display_mode" -NotePropertyValue "windowed" -Force
        $sys | Add-Member -NotePropertyName "windowed_resolution" -NotePropertyValue ("{0}x{1}" -f $width, $height) -Force
        $sys | Add-Member -NotePropertyName "vsync" -NotePropertyValue $false -Force
        Write-NoBom $ls ($j | ConvertTo-Json -Depth 8)
    }

    $sc = Join-Path $userData "Settings.coc"
    if (Test-Path -LiteralPath $sc) {
        $t = Get-Content -LiteralPath $sc -Raw -Encoding UTF8
        $t = $t -replace '"masterVolume":\s*[0-9.]+', '"masterVolume": 0'
        $t = $t -replace '"vSync":\s*true', '"vSync": false'
        $t = $t -replace '"displayMode":\s*"[A-Za-z]+"', '"displayMode": "Window"'
        $t = $t -replace '"volumetricCloudsEnabled":\s*true', '"volumetricCloudsEnabled": false'
        $t = $t -replace '"volumetricCloudsShadows":\s*true', '"volumetricCloudsShadows": false'
        $t = $t -replace '"distanceCloudsEnabled":\s*true', '"distanceCloudsEnabled": false'
        $t = $t -replace '"distanceCloudsShadows":\s*true', '"distanceCloudsShadows": false'
        $t = $t -replace '"lodCrossFade":\s*true', '"lodCrossFade": false'
        $t = $t -replace '"levelOfDetail":\s*[0-9.]+', '"levelOfDetail": 1'
        $t = $t -replace '("enabled":\s*)true(,\s*"isAdaptive")', '${1}false$2'
        $t = $t -replace '("enabled":\s*)true(,\s*"nearSampleCount")', '${1}false$2'
        $t = $t -replace '("enabled":\s*)true(,\s*"sampleCount")', '${1}false$2'
        if ($t -match '"edgeScrolling"\s*:') {
            $t = $t -replace '"edgeScrolling"\s*:\s*(true|false)', '"edgeScrolling": false'
        } else {
            $t = $t -replace '(?s)(Gameplay Settings\s*\{\s*)', ('${1}"edgeScrolling": false,' + "`n    ")
        }
        # resolution contains a nested refreshRate object; edit the scalar fields
        # in place instead of replacing the whole block with a non-nested regex.
        $t = $t -replace '("width"\s*:\s*)\d+', ('${1}' + $width)
        $t = $t -replace '("height"\s*:\s*)\d+', ('${1}' + $height)
        Write-NoBom $sc $t
    }
    Write-Host ("dev profile: {0}x{1} window, edge scrolling off, vsync off, clouds/LOD cross-fade/DOF/motion blur/dynamic resolution off" -f $width, $height)
}

function Ensure-Steam {
    if (Get-Process -Name steam -ErrorAction SilentlyContinue) { return }
    $steamExe = if ($env:STEAM_EXE) { $env:STEAM_EXE } else { "C:\Program Files (x86)\Steam\steam.exe" }
    if (-not (Test-Path -LiteralPath $steamExe)) {
        throw "Steam is not running and steam.exe was not found: $steamExe"
    }
    $steamDir = Split-Path -Parent $steamExe
    $consoleLog = Join-Path $steamDir "logs\console_log.txt"
    $connLog = Join-Path $steamDir "logs\connection_log.txt"
    $startedAt = (Get-Date).AddSeconds(-3)
    Write-Host "Steam is not running; starting it..."
    Start-Process -FilePath $steamExe -ArgumentList "-silent" | Out-Null
    $deadline = (Get-Date).AddSeconds(240)
    $ready = $false
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 3
        try {
            $startupSeen = $false
            if (Test-Path -LiteralPath $consoleLog) {
                $tail = Get-Content -LiteralPath $consoleLog -Tail 200 -ErrorAction Stop | Out-String
                $ms = [regex]::Matches($tail, '\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] System startup time')
                if ($ms.Count -gt 0) {
                    $t = [datetime]::ParseExact($ms[$ms.Count - 1].Groups[1].Value, 'yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
                    $startupSeen = $t -ge $startedAt
                }
            }
            $loggedOn = $false
            if (Test-Path -LiteralPath $connLog) {
                $ctail = Get-Content -LiteralPath $connLog -Tail 200 -ErrorAction Stop | Out-String
                $cm = [regex]::Matches($ctail, '\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] \[Logged On,')
                if ($cm.Count -gt 0) {
                    $t2 = [datetime]::ParseExact($cm[$cm.Count - 1].Groups[1].Value, 'yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
                    $loggedOn = $t2 -ge $startedAt
                }
            }
            if ($startupSeen -and $loggedOn) {
                $ready = $true
                break
            }
        } catch {
            # Steam may hold its logs briefly while writing; retry on the next tick.
        }
    }
    if ($ready) {
        Start-Sleep -Seconds 2
        Write-Host "Steam is ready (logged on)"
    } else {
        Write-Host "WARN: Steam readiness was not confirmed within 240s; launching the game anyway"
    }
}

if ($RestoreOnly) {
    if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
        Write-Host "STOP: Cities2.exe is running; close it before restoring settings"
        exit 2
    }
    if (-not (Restore-DevSettings)) { Write-Host "no settings backup found" }
    exit 0
}

if (-not (Test-Path -LiteralPath $exe)) {
    throw "Cities2.exe not found: $exe (set CS2_PATH to the game install folder)"
}
$foreign = @(Get-Cs2Processes)
if ($foreign.Count -gt 0) {
    $names = ($foreign | ForEach-Object { "{0} PID {1}" -f $_.ProcessName, $_.Id }) -join ", "
    Write-Host "STOP: CS2 is already running or the Paradox launcher is open ($names); not touching your session"
    exit 2
}
if ($Window -notmatch '^(\d+)x(\d+)$') {
    throw "Window must be WxH, e.g. 1600x900"
}
$w = [int]$Matches[1]
$h = [int]$Matches[2]

$profileActive = $false
$launched = $false
$p = $null
try {
    if (-not $KeepSettings) {
        Save-DevSettings
        Apply-DevProfile $w $h
        $profileActive = $true
    } else {
        Write-Host "KeepSettings: using the user's own display/graphics settings"
    }

    Ensure-Steam

    $flags = @()
    if (-not $AllMods) {
        # Only local mods (Mods folder); Paradox mods are disabled. The trailing '-' in
        # -disableCodeModding- is intentional (same trick as Placemaker's runner).
        $flags += "-disableModding"
        $flags += "-disableCodeModding-"
    }
    $flags += "-noSplash"
    $flags += "-screen-fullscreen"
    $flags += "0"
    $flags += "-screen-width"
    $flags += "$w"
    $flags += "-screen-height"
    $flags += "$h"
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
    $launched = $true
    Write-Host "started Cities2.exe PID $($p.Id): $($psi.Arguments)"
    if ($Wait) {
        $p.WaitForExit()
        Write-Host "game closed (exit $($p.ExitCode))"
        $runDir = Join-Path $root ".qwen\dev-run\last-exit"
        New-Item -ItemType Directory -Force -Path $runDir | Out-Null
        foreach ($log in @((Join-Path $userData "Player.log"), (Join-Path $userData "Logs\city-maker.log"))) {
            if (Test-Path -LiteralPath $log) {
                Copy-Item -LiteralPath $log -Destination (Join-Path $runDir (Split-Path -Leaf $log)) -Force
            }
        }
    } else {
        Write-Host "note: dev settings profile stays active until the game closes; afterwards run:"
        Write-Host "  powershell -ExecutionPolicy Bypass -File scripts\launch-game.ps1 -RestoreOnly"
    }
} finally {
    if ($profileActive -and ($Wait -or -not $launched)) {
        if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
            Write-Host "WARN: Cities2.exe is still running; settings backup kept at $backupDir"
        } else {
            [void](Restore-DevSettings)
        }
    }
}
