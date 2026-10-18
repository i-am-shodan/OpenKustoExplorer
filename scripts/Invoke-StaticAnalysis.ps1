#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('PowerShell', 'JavaScript', 'Workflows', 'Duplication', 'Complexity')]
    [string[]] $Check = @('PowerShell', 'JavaScript', 'Workflows', 'Duplication', 'Complexity'),

    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot),

    [switch] $UpdateComplexityBaseline
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not (Get-Variable -Name LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue)) {
    $global:LASTEXITCODE = 0
}

$repositoryPath = [IO.Path]::GetFullPath($RepositoryRoot)
$toolRoot = Join-Path $repositoryPath 'artifacts/static-analysis/tools'
if ($UpdateComplexityBaseline -and $Check -notcontains 'Complexity') {
    throw 'Updating the complexity baseline requires the Complexity check.'
}

function Invoke-NpmCheck {
    param([string] $ScriptName)

    $nodePath = (Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $nodeVersion = [version](& $nodePath -p 'process.versions.node')
    if ($LASTEXITCODE -ne 0 -or -not (
        ($nodeVersion.Major -eq 20 -and $nodeVersion.Minor -ge 19) -or
        ($nodeVersion.Major -eq 22 -and $nodeVersion.Minor -ge 13) -or
        $nodeVersion.Major -ge 24)) {
        throw 'Static analysis requires Node 20.19+, 22.13+, or 24+. CI uses Node 24.'
    }

    Push-Location (Join-Path $repositoryPath 'tests/OpenKustoExplorer.BrowserSmoke')
    try {
        if (-not (Test-Path -LiteralPath 'node_modules' -PathType Container)) {
            & npm ci --ignore-scripts --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) {
                throw 'Could not restore the pinned JavaScript analysis tools.'
            }
        }

        & npm run $ScriptName
        if ($LASTEXITCODE -ne 0) {
            throw "The $ScriptName check failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }
}

function Get-ActionlintPath {
    $version = '1.7.12'
    $platform = if ($IsWindows) { 'windows' } elseif ($IsLinux) { 'linux' } elseif ($IsMacOS) { 'darwin' }
    $architecture = switch ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
        'X64' { 'amd64' }
        'Arm64' { 'arm64' }
        default { throw 'actionlint requires an x64 or arm64 host.' }
    }
    if (-not $platform) {
        throw 'actionlint requires Windows, Linux, or macOS.'
    }

    $directory = Join-Path $toolRoot "actionlint/$version/$platform-$architecture"
    $executable = Join-Path $directory $(if ($IsWindows) { 'actionlint.exe' } else { 'actionlint' })
    if (Test-Path -LiteralPath $executable -PathType Leaf) {
        return $executable
    }

    $null = [IO.Directory]::CreateDirectory($directory)
    $extension = if ($IsWindows) { 'zip' } else { 'tar.gz' }
    $assetName = "actionlint_${version}_${platform}_$architecture.$extension"
    $archivePath = Join-Path $directory $assetName
    $checksumPath = Join-Path $directory 'checksums.txt'
    $releaseUrl = "https://github.com/rhysd/actionlint/releases/download/v$version"
    Invoke-WebRequest -Uri "$releaseUrl/$assetName" -OutFile $archivePath
    Invoke-WebRequest -Uri "$releaseUrl/actionlint_${version}_checksums.txt" -OutFile $checksumPath
    $checksumMatch = [regex]::Match(
        [IO.File]::ReadAllText($checksumPath),
        '(?m)^([a-fA-F0-9]{64})\s+\*?' + [regex]::Escape($assetName) + '\r?$')
    if (-not $checksumMatch.Success -or
        (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $checksumMatch.Groups[1].Value) {
        throw "The actionlint $version download failed SHA-256 verification."
    }

    if ($IsWindows) {
        Expand-Archive -LiteralPath $archivePath -DestinationPath $directory -Force
    }
    else {
        & tar -xzf $archivePath -C $directory actionlint
        if ($LASTEXITCODE -ne 0) {
            throw 'Could not extract actionlint.'
        }
    }

    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw 'The actionlint download did not contain the expected executable.'
    }

    return $executable
}

if ($Check -contains 'PowerShell') {
    $version = '1.25.0'
    $modulePath = Join-Path $toolRoot "PSScriptAnalyzer/$version/PSScriptAnalyzer.psd1"
    if (-not (Test-Path -LiteralPath $modulePath -PathType Leaf)) {
        $null = [IO.Directory]::CreateDirectory($toolRoot)
        Save-PSResource -Name PSScriptAnalyzer -Version $version -Repository PSGallery `
            -Path $toolRoot -TrustRepository -AcceptLicense -Quiet
    }

    Import-Module $modulePath -Force
    $files = @(& git -C $repositoryPath ls-files --cached --others --exclude-standard -- '*.ps1' '*.psm1' '*.psd1')
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not enumerate PowerShell files.'
    }

    $diagnostics = @(
        $files | Sort-Object -Unique | ForEach-Object {
            $path = Join-Path $repositoryPath $_
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                Invoke-ScriptAnalyzer -Path $path -Settings (Join-Path $PSScriptRoot 'PSScriptAnalyzerSettings.psd1')
            }
        }
    )
    if ($diagnostics.Count -gt 0) {
        $diagnostics | Format-Table ScriptName, Line, RuleName, Message -AutoSize -Wrap | Out-Host
        throw "PowerShell analysis found $($diagnostics.Count) issue(s)."
    }

    Write-Host "PSScriptAnalyzer $version passed."
}

if ($Check -contains 'JavaScript') {
    Invoke-NpmCheck -ScriptName lint
}

if ($Check -contains 'Workflows') {
    $actionlintPath = Get-ActionlintPath
    Push-Location $repositoryPath
    try {
        & $actionlintPath '-oneline' '-shellcheck=' '-pyflakes='
        if ($LASTEXITCODE -ne 0) {
            throw "Workflow analysis failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }

    Write-Host 'actionlint 1.7.12 passed.'
}

if ($Check -contains 'Duplication') {
    Invoke-NpmCheck -ScriptName duplication
}

if ($Check -contains 'Complexity') {
    $metricsProject = Join-Path $PSScriptRoot 'CodeMetrics/CodeMetrics.csproj'
    & dotnet run --project $metricsProject --configuration Release -- --self-test
    if ($LASTEXITCODE -ne 0) {
        throw 'The complexity policy tests failed.'
    }

    & dotnet format $metricsProject --verify-no-changes --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw 'The complexity tool formatting check failed.'
    }

    $arguments = @(
        'run', '--project', $metricsProject, '--configuration', 'Release', '--no-build', '--no-restore', '--',
        $repositoryPath,
        (Join-Path $repositoryPath 'code-complexity-baseline.json'),
        (Join-Path $repositoryPath 'artifacts/static-analysis/complexity')
    )
    if ($UpdateComplexityBaseline) {
        $arguments += '--update-baseline'
    }

    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "The complexity check failed with exit code $LASTEXITCODE."
    }
}