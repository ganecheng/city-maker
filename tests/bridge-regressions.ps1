$ErrorActionPreference = 'Stop'
$taskRepo = Split-Path -Parent $PSScriptRoot

function Find-GameManagedDll([string]$name) {
    $roots = @(
        $env:CS2_PATH,
        $env:CSII_INSTALLATIONPATH,
        'C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II',
        'C:\SteamLibrary\steamapps\common\Cities Skylines II',
        'D:\Steam\steamapps\common\Cities Skylines II',
        'D:\SteamLibrary\steamapps\common\Cities Skylines II',
        'E:\Steam\steamapps\common\Cities Skylines II',
        'E:\SteamLibrary\steamapps\common\Cities Skylines II'
    )
    foreach ($root in $roots) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $candidate = Join-Path $root "Cities2_Data\Managed\$name"
        if (Test-Path $candidate) { return $candidate }
    }
    throw "Cannot find $name. Set CS2_PATH to the Cities: Skylines II install folder."
}

$newtonsoft = Find-GameManagedDll 'Newtonsoft.Json.dll'

Add-Type -Path @(
    (Join-Path $taskRepo 'CS2MCP.Bridge/GridPlanValidation.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/CityPlanLimits.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/CityMakerServiceTypes.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/AtomicFile.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/LedgerDirtyMarker.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/BridgeRequest.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/CityPlanResult.cs'),
    (Join-Path $PSScriptRoot 'GridPlanValidationTests.cs'),
    (Join-Path $PSScriptRoot 'P0RegressionTests.cs')
) -ReferencedAssemblies @(
    $newtonsoft,
    'netstandard.dll',
    'System.Runtime.dll',
    'System.Collections.dll',
    'System.Text.Encoding.Extensions.dll',
    'System.Threading.dll',
    'System.Threading.Thread.dll',
    'System.Threading.Tasks.dll',
    'System.Private.CoreLib.dll'
)

$taskChecks = [CS2MCP.GridPlanValidationTests]::Run()
$p0Checks = [CS2MCP.P0RegressionTests]::Run()
Write-Output "$taskChecks grid planning regression checks passed."
Write-Output "$p0Checks P0 regression checks passed."
