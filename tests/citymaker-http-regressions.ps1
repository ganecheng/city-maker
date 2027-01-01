param(
    [string]$BridgeUrl = 'http://127.0.0.1:8642',
    [int]$TimeoutSec = 90
)

$ErrorActionPreference = 'Stop'
$checks = 0

function Assert([bool]$condition, [string]$message) {
    if (-not $condition) { throw "assertion failed: $message" }
    $script:checks++
}

function Get-Json([string]$path) {
    Invoke-RestMethod -Uri ($BridgeUrl + $path) -TimeoutSec $TimeoutSec
}

function Post-Json([string]$path) {
    Invoke-RestMethod -Method Post -Uri ($BridgeUrl + $path) -TimeoutSec $TimeoutSec
}

function Get-HttpStatus([string]$path, [string]$method = 'GET', [hashtable]$headers = @{}) {
    try {
        $response = Invoke-WebRequest -Uri ($BridgeUrl + $path) -Method $method -Headers $headers -TimeoutSec 10
        return [int]$response.StatusCode
    }
    catch {
        return [int]$_.Exception.Response.StatusCode
    }
}

function Read-LogDelta([string]$logPath, [long]$offset) {
    $share = [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete
    $fs = [System.IO.File]::Open($logPath, 'Open', 'Read', $share)
    try {
        [void]$fs.Seek($offset, 'Begin')
        $reader = [System.IO.StreamReader]::new($fs)
        return $reader.ReadToEnd()
    }
    finally {
        $fs.Dispose()
    }
}

# Sanity: bridge and an active city are required.
[void](Invoke-RestMethod -Uri ($BridgeUrl + '/ping') -TimeoutSec 10)
$state = Get-Json '/state'
Assert ($state.gameMode -eq 'Game') 'integration test must run inside a loaded city'

# Security boundary checks: mutating GET rejected, cross-origin rejected.
Assert ((Get-HttpStatus '/citymaker/start' 'GET') -eq 405) 'GET on mutating endpoint returns 405'
Assert ((Get-HttpStatus '/citymaker/ledger/clear-dirty' 'GET') -eq 405) 'GET on clear-dirty returns 405'
Assert ((Get-HttpStatus '/state' 'GET' @{ Origin = 'http://evil.invalid' }) -eq 403) 'cross-origin request returns 403'
$clearDirty = Post-Json '/citymaker/ledger/clear-dirty'
Assert ($clearDirty.ok -eq $true -and $clearDirty.status.ledgerDirty -eq $false) 'clear-dirty endpoint succeeds when clean'

$logPath = Join-Path $env:USERPROFILE 'AppData\LocalLow\Colossal Order\Cities Skylines II\Logs\city-maker.log'
Assert (Test-Path $logPath) "bridge log not found: $logPath"

# Pause so the second query can reuse the captured city snapshot.
[void](Post-Json '/sim/control?paused=true')
Start-Sleep -Milliseconds 200

# Non-finite query floats are rejected and fall back to a finite config value.
$nanPlan = Get-Json '/plan/city?waterDepth=NaN&maxWaterWidth=Infinity&limit=1'
Assert ($nanPlan.ok -eq $true) 'plan accepts NaN/Infinity query by fallback'
Assert ([double]$nanPlan.parameters.waterDepth -ge 0.05 -and [double]$nanPlan.parameters.waterDepth -le 50) 'waterDepth fallback finite'
Assert ([double]$nanPlan.parameters.maxWaterWidth -ge 20 -and [double]$nanPlan.parameters.maxWaterWidth -le 2000) 'maxWaterWidth fallback finite'

$logOffset = (Get-Item $logPath).Length

# Single-flight: two identical concurrent plan requests should share one job.
$client = [System.Net.Http.HttpClient]::new()
$planUrl = $BridgeUrl + '/plan/city?pieces=true&limit=1'
$task1 = $client.GetStringAsync($planUrl)
$task2 = $client.GetStringAsync($planUrl)
[void][System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($task1, $task2), $TimeoutSec * 1000)
$plan1 = $task1.GetAwaiter().GetResult() | ConvertFrom-Json
$plan2 = $task2.GetAwaiter().GetResult() | ConvertFrom-Json
Assert ($plan1.ok -eq $true -and $plan2.ok -eq $true) 'concurrent plan requests succeed'
Assert ($plan1.pieceTotal -gt 0) 'plan returns pieces'
Assert ($plan1.pieceTotal -eq $plan2.pieceTotal) 'concurrent plans return identical pieceTotal'
Assert ($plan1.grid.xLines -eq $plan2.grid.xLines) 'concurrent plans return identical grid'

# A different query while paused should reuse the paused city snapshot.
$plan3 = Get-Json '/plan/city?pieces=true'
Assert ($plan3.ok -eq $true -and $plan3.pieceTotal -eq $plan1.pieceTotal) 'snapshot-reused plan matches'

$delta = Read-LogDelta $logPath $logOffset
Assert ($delta -match 'plan job finished waiters=2') 'identical concurrent requests coalesced into one job'
Assert ($delta -match 'plan snapshot reused') 'paused query reused city snapshot'

# Planning cancellation: start then immediately stop.
$cancelOffset = (Get-Item $logPath).Length
$start = Post-Json '/citymaker/start'
Assert ($start.ok -eq $true) 'start returns ok'
$stop = Post-Json '/citymaker/stop'
Assert ($stop.ok -eq $true) 'stop during planning returns ok'
$final = $null
for ($i = 0; $i -lt 100; $i++) {
    $status = Get-Json '/citymaker/status'
    if ($status.state -in @('cancelled', 'failed', 'done')) { $final = $status; break }
    Start-Sleep -Milliseconds 100
}
Assert ($null -ne $final) 'planning reaches terminal state after stop'
Assert ($final.state -eq 'cancelled') 'stop during planning yields cancelled state'
$cancelDelta = Read-LogDelta $logPath $cancelOffset
Assert ($cancelDelta -match 'plan job cancelled') 'cancelled plan job logged'

# Recovery path: corrupt config without .bak is quarantined and defaults restored.
$configDir = Join-Path $env:USERPROFILE 'AppData\LocalLow\Colossal Order\Cities Skylines II\ModsData\CityMaker'
$configPath = Join-Path $configDir 'config.json'
$bakPath = $configPath + '.bak'
$origConfig = if (Test-Path $configPath) { [System.IO.File]::ReadAllBytes($configPath) } else { $null }
$origBak = if (Test-Path $bakPath) { [System.IO.File]::ReadAllBytes($bakPath) } else { $null }
$existingCorrupt = @(Get-ChildItem -Path $configDir -Filter 'config.json.corrupt*' -ErrorAction SilentlyContinue | ForEach-Object Name)
try {
    if (Test-Path $bakPath) { Remove-Item $bakPath -Force }
    [System.IO.File]::WriteAllText($configPath, '{ broken config')
    $recoveredPlan = Get-Json '/plan/city?limit=1'
    Assert ($recoveredPlan.ok -eq $true) 'plan still works with quarantined config'
    Assert (Test-Path $configPath) 'default config is written after quarantine'
    $newCorrupt = @(Get-ChildItem -Path $configDir -Filter 'config.json.corrupt*' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notin $existingCorrupt })
    Assert ($newCorrupt.Count -ge 1) 'corrupt config quarantined as .corrupt file'
    $statusAfter = Get-Json '/citymaker/status'
    Assert (-not [string]::IsNullOrEmpty($statusAfter.configIssue)) 'configIssue surfaced in status'
}
finally {
    if ($null -ne $origConfig) { [System.IO.File]::WriteAllBytes($configPath, $origConfig) }
    elseif (Test-Path $configPath) { Remove-Item $configPath -Force }
    if ($null -ne $origBak) { [System.IO.File]::WriteAllBytes($bakPath, $origBak) }
    elseif (Test-Path $bakPath) { Remove-Item $bakPath -Force }
    foreach ($name in @(Get-ChildItem -Path $configDir -Filter 'config.json.corrupt*' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notin $existingCorrupt } | ForEach-Object Name)) {
        Remove-Item (Join-Path $configDir $name) -Force -ErrorAction SilentlyContinue
    }
}

# Recovery path: a valid config load clears the previous configIssue.
$afterRestorePlan = Get-Json '/plan/city?limit=1'
Assert ($afterRestorePlan.ok -eq $true) 'plan works after restoring config'
$clearedStatus = Get-Json '/citymaker/status'
Assert ([string]::IsNullOrEmpty($clearedStatus.configIssue)) 'configIssue clears after valid config load'

[void](Post-Json '/sim/control?paused=false')
Write-Output "$checks city-maker HTTP integration checks passed."
