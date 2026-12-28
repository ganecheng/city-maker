param(
    [switch]$NoDeploy,
    [switch]$SkipUi,
    [switch]$SkipMcp,
    [switch]$SkipInstall,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

function Resolve-Dotnet {
    $candidates = @()
    if ($env:DOTNET_EXE) { $candidates += $env:DOTNET_EXE }
    $candidates += "dotnet"
    $candidates += "D:\DevTools\dotnet-sdk\dotnet.exe"
    $candidates += (Join-Path $env:USERPROFILE ".dotnet\dotnet.exe")
    foreach ($candidate in $candidates) {
        $cmd = Get-Command $candidate -ErrorAction SilentlyContinue
        if (-not $cmd) { continue }
        $exe = $cmd.Source
        $sdks = & $exe --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and ($sdks -join "`n") -match "\d+\.\d+") {
            return $exe
        }
    }
    throw "No .NET SDK found. Set DOTNET_EXE to a dotnet.exe that has an SDK (e.g. D:\DevTools\dotnet-sdk\dotnet.exe)."
}

$dotnet = Resolve-Dotnet
Write-Host "Using dotnet: $dotnet"

# 1. In-game mod (C#)
$bridgeProject = Join-Path $root "CS2MCP.Bridge\CS2MCP.Bridge.csproj"
$bridgeArgs = @("build", $bridgeProject, "-c", $Configuration)
if ($NoDeploy) {
    $bridgeArgs += "-p:SkipDeploy=true"
}
& $dotnet @bridgeArgs
if ($LASTEXITCODE -ne 0) { throw "Bridge build failed" }

# 2. UI module (React + TypeScript + webpack -> Mods\CityMaker)
$uiDir = Join-Path $root "ui"
if (-not $SkipUi -and (Test-Path $uiDir)) {
    if (-not $env:CSII_USERDATAPATH) {
        $env:CSII_USERDATAPATH = Join-Path $env:USERPROFILE "AppData\LocalLow\Colossal Order\Cities Skylines II"
    }
    Push-Location $uiDir
    try {
        if (-not $SkipInstall -and -not (Test-Path "node_modules")) {
            npm install --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw "npm install failed in ui/" }
        }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw "UI build failed" }
    }
    finally {
        Pop-Location
    }
}

# 3. CS2MCP MCP server (Node + TypeScript)
$mcpDir = Join-Path $root "mcp-server"
if (-not $SkipMcp) {
    Push-Location $mcpDir
    try {
        if (-not $SkipInstall -and -not (Test-Path "node_modules")) {
            npm install --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw "npm install failed in mcp-server/" }
        }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw "MCP server build failed" }
    }
    finally {
        Pop-Location
    }
}

Write-Host "Build complete."
