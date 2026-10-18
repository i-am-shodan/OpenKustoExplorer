[CmdletBinding()]
param(
    [ValidateSet('PowerUser', 'Visual', 'Smoke')]
    [string]$Suite = 'PowerUser',

    [ValidateRange(1024, 65535)]
    [int]$Port = 5216,

    [ValidateRange(1, 100)]
    [int]$Cycles = 5,

    [ValidateRange(0, 10)]
    [int]$WarmupCycles = 1,

    [ValidateRange(0, 100)]
    [int]$RecordEvery = 5,

    [ValidateRange(1, 20)]
    [double]$CpuThrottle = 1,

    [ValidateRange(0.1, 20)]
    [double]$BudgetMultiplier = 1,

    [switch]$EnforceBudgets,

    [switch]$Trace,

    [switch]$Headful,

    [switch]$NoBuild,

    [switch]$InstallDependencies,

    [string]$OutputPath = "artifacts\performance\browser-power-user.json"
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$projectPath = Join-Path $repoRoot "src\OpenKustoExplorer.Web\OpenKustoExplorer.Web.csproj"
$hostPath = Join-Path $repoRoot "src/OpenKustoExplorer.Web/bin/Release/net10.0/OpenKustoExplorer.Web.dll"
$outputFullPath = if ([IO.Path]::IsPathRooted($OutputPath)) {
    $OutputPath
} else {
    Join-Path $repoRoot $OutputPath
}
$artifactDirectory = Split-Path $outputFullPath -Parent
$hostOutputPath = Join-Path $artifactDirectory "power-user-host.stdout.log"
$hostErrorPath = Join-Path $artifactDirectory "power-user-host.stderr.log"
$tracePath = Join-Path $artifactDirectory "browser-power-user-trace.zip"
$baseUrl = "http://127.0.0.1:$Port"
$localRoot = Join-Path ([IO.Path]::GetTempPath()) "OpenKustoExplorer-browser-$([Guid]::NewGuid().ToString('N'))"
$environmentNames = @(
    "ASPNETCORE_ENVIRONMENT",
    "OPEN_KUSTO_EXPLORER_WEB_URL",
    "OPEN_KUSTO_EXPLORER_POWER_USER_OUTPUT",
    "OPEN_KUSTO_EXPLORER_POWER_USER_CYCLES",
    "OPEN_KUSTO_EXPLORER_POWER_USER_WARMUP_CYCLES",
    "OPEN_KUSTO_EXPLORER_POWER_USER_RECORD_EVERY",
    "OPEN_KUSTO_EXPLORER_POWER_USER_CPU_THROTTLE",
    "OPEN_KUSTO_EXPLORER_POWER_USER_TRACE",
    "OPEN_KUSTO_EXPLORER_VISUAL_ARTIFACTS",
    "OPEN_KUSTO_EXPLORER_SMOKE_ARTIFACTS",
    "OPEN_KUSTO_EXPLORER_RESPONSIVENESS_OUTPUT",
    "OPEN_KUSTO_EXPLORER_ENFORCE_PERFORMANCE_BUDGETS",
    "OPEN_KUSTO_EXPLORER_PERFORMANCE_BUDGET_MULTIPLIER",
    "OPEN_KUSTO_EXPLORER_HEADLESS"
)
$originalEnvironment = @{}
foreach ($name in $environmentNames) {
    $originalEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}

$hostProcess = $null
$hostOutput = $null
$hostError = $null
try {
    New-Item -ItemType Directory -Path $artifactDirectory -Force | Out-Null
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
    try {
        $listener.Start()
    } finally {
        $listener.Stop()
    }

    $npm = if ($IsWindows) { 'npm.cmd' } else { 'npm' }
    $npx = if ($IsWindows) { 'npx.cmd' } else { 'npx' }

    Push-Location $PSScriptRoot
    try {
        if ($InstallDependencies) {
            & $npm ci
            if ($LASTEXITCODE -ne 0) {
                throw "npm ci failed with exit code $LASTEXITCODE."
            }

            $engines = if ($Suite -eq 'Visual') { @('chromium', 'webkit') } else { @('chromium') }
            & $npx playwright install @engines
            if ($LASTEXITCODE -ne 0) {
                throw "Playwright browser installation failed with exit code $LASTEXITCODE."
            }
        }
    } finally {
        Pop-Location
    }

    if (-not $NoBuild) {
        & dotnet build $projectPath --configuration Release
        if ($LASTEXITCODE -ne 0) {
            throw "Release Web build failed with exit code $LASTEXITCODE."
        }
    }

    if (-not (Test-Path $hostPath)) {
        throw "The Release host does not exist at '$hostPath'. Run without -NoBuild first."
    }

    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $env:OPEN_KUSTO_EXPLORER_WEB_URL = $baseUrl
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_OUTPUT = $outputFullPath
    $env:OPEN_KUSTO_EXPLORER_VISUAL_ARTIFACTS = $artifactDirectory
    $env:OPEN_KUSTO_EXPLORER_SMOKE_ARTIFACTS = $artifactDirectory
    $env:OPEN_KUSTO_EXPLORER_RESPONSIVENESS_OUTPUT = Join-Path $artifactDirectory 'browser-responsiveness.json'
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_CYCLES = $Cycles.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_WARMUP_CYCLES = $WarmupCycles.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_RECORD_EVERY = $RecordEvery.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_CPU_THROTTLE = $CpuThrottle.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:OPEN_KUSTO_EXPLORER_ENFORCE_PERFORMANCE_BUDGETS = if ($EnforceBudgets) { "1" } else { $null }
    $env:OPEN_KUSTO_EXPLORER_POWER_USER_TRACE = if ($Trace) { $tracePath } else { $null }
    $env:OPEN_KUSTO_EXPLORER_PERFORMANCE_BUDGET_MULTIPLIER = $BudgetMultiplier.ToString([Globalization.CultureInfo]::InvariantCulture)
    $env:OPEN_KUSTO_EXPLORER_HEADLESS = if ($Headful) { "0" } else { "1" }

    $startInfo = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $startInfo.WorkingDirectory = Split-Path $projectPath -Parent
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in @($hostPath, '--urls', $baseUrl, '--OpenKustoExplorer:LocalRoot', $localRoot)) {
        $startInfo.ArgumentList.Add($argument)
    }

    $hostProcess = [Diagnostics.Process]::Start($startInfo)
    $hostOutput = $hostProcess.StandardOutput.ReadToEndAsync()
    $hostError = $hostProcess.StandardError.ReadToEndAsync()

    Push-Location $PSScriptRoot
    try {
        [string[]]$arguments = switch ($Suite) {
            'Visual' { @('run', 'visual') }
            'Smoke' { @('test') }
            default { @('run', 'power-user') }
        }
        & $npm @arguments
        if ($LASTEXITCODE -ne 0) {
            throw "$Suite browser checks failed with exit code $LASTEXITCODE."
        }
    } finally {
        Pop-Location
    }

    Write-Host "$Suite browser artifacts: $artifactDirectory"
    if ($Trace) {
        Write-Host "Playwright trace: $tracePath"
    }
} finally {
    if ($null -ne $hostProcess) {
        if (-not $hostProcess.HasExited) {
            $hostProcess.Kill($true)
        }

        $hostProcess.WaitForExit()
        if ($null -ne $hostOutput) {
            [IO.File]::WriteAllText($hostOutputPath, $hostOutput.GetAwaiter().GetResult())
            [IO.File]::WriteAllText($hostErrorPath, $hostError.GetAwaiter().GetResult())
        }

        $hostProcess.Dispose()
    }

    Remove-Item -LiteralPath $localRoot -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($name in $environmentNames) {
        [Environment]::SetEnvironmentVariable($name, $originalEnvironment[$name])
    }
}