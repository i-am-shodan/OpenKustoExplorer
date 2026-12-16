[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$runner = Join-Path $PSScriptRoot 'Invoke-StaticAnalysis.ps1'
$directory = Join-Path ([IO.Path]::GetTempPath()) "OpenKustoExplorer-StaticTests-$([guid]::NewGuid().ToString('N'))"
$null = [IO.Directory]::CreateDirectory((Join-Path $directory 'tests/OpenKustoExplorer.BrowserSmoke/node_modules'))
$nodeStub = Join-Path $directory 'node.ps1'
[IO.File]::WriteAllText($nodeStub, '$global:LASTEXITCODE = 0; $analysisState.NodeVersion')
[IO.File]::WriteAllText((Join-Path $directory 'fixture.ps1'), 'Write-Output 1')
$analysisState = [pscustomobject]@{
    Calls = [Collections.Generic.List[object]]::new()
    NodeVersion = '24.22.0'
    ExitCode = 0
    GitExitCode = 0
    Diagnostics = @()
    FailPolicyTests = $false
}
$originalLocation = (Get-Location).Path
$originalExitCode = Get-Variable -Name LASTEXITCODE -Scope Global -ValueOnly -ErrorAction SilentlyContinue

function Assert-True {
    param([bool] $Condition, [string] $Scenario)

    if (-not $Condition) {
        throw "Static analysis script test failed: $Scenario"
    }
}

function Assert-Throws {
    param([scriptblock] $Action, [string] $Message)

    $caught = $false
    try {
        & $Action
    }
    catch {
        Assert-True ($_.Exception.Message.Contains($Message, [StringComparison]::Ordinal)) "Expected '$Message', got '$_'."
        $caught = $true
    }

    Assert-True $caught "Expected error containing '$Message'."
}

function Get-Command {
    [pscustomobject]@{ Source = $nodeStub }
}

function git {
    $global:LASTEXITCODE = $analysisState.GitExitCode
    'fixture.ps1'
}

function npm {
    $analysisState.Calls.Add([pscustomobject]@{ Executable = 'npm'; Arguments = @($args) })
    $global:LASTEXITCODE = $analysisState.ExitCode
}

function dotnet {
    $analysisState.Calls.Add([pscustomobject]@{ Executable = 'dotnet'; Arguments = @($args) })
    $global:LASTEXITCODE = if ($args -contains '--self-test') {
        if ($analysisState.FailPolicyTests) { 9 } else { 0 }
    }
    elseif ($args[0] -eq 'format') { 0 }
    else { $analysisState.ExitCode }
}

function Save-PSResource {
    $analysisState.Calls.Add([pscustomobject]@{ Executable = 'Save-PSResource'; Arguments = @($args) })
}

function Import-Module {
}

function Invoke-ScriptAnalyzer {
    $analysisState.Diagnostics
}

function Invoke-WebRequest {
    param([uri] $Uri, [string] $OutFile)

    $analysisState.Calls.Add([pscustomobject]@{ Executable = 'Invoke-WebRequest'; Uri = $Uri })
    [IO.File]::WriteAllText($OutFile, 'invalid checksum fixture')
}

try {
    & $runner -RepositoryRoot $directory -Check JavaScript
    Assert-True ($analysisState.Calls.Count -eq 1) 'Installed JavaScript tools do not restore dependencies.'
    Assert-True ($analysisState.Calls[0].Arguments -contains 'lint') 'JavaScript runs the lint script.'
    Assert-True ((Get-Location).Path -eq $originalLocation) 'Success restores the working directory.'

    $analysisState.Calls.Clear()
    $analysisState.ExitCode = 9
    Assert-Throws { & $runner -RepositoryRoot $directory -Check JavaScript } 'lint check failed with exit code 9'
    Assert-True ((Get-Location).Path -eq $originalLocation) 'A failed tool restores the working directory.'
    Assert-Throws { & $runner -RepositoryRoot $directory -Check Duplication } 'duplication check failed with exit code 9'

    $analysisState.ExitCode = 0
    $analysisState.NodeVersion = '20.10.0'
    Assert-Throws { & $runner -RepositoryRoot $directory -Check JavaScript } 'requires Node'
    $analysisState.NodeVersion = '24.22.0'

    Remove-Item -LiteralPath (Join-Path $directory 'tests/OpenKustoExplorer.BrowserSmoke/node_modules') -Recurse -Force
    $analysisState.Calls.Clear()
    $analysisState.ExitCode = 9
    Assert-Throws { & $runner -RepositoryRoot $directory -Check JavaScript } 'Could not restore the pinned JavaScript'
    Assert-True ($analysisState.Calls.Count -eq 1 -and $analysisState.Calls[0].Arguments[0] -eq 'ci') 'A failed restore prevents lint execution.'
    Assert-True ((Get-Location).Path -eq $originalLocation) 'A failed restore restores the working directory.'
    $null = [IO.Directory]::CreateDirectory((Join-Path $directory 'tests/OpenKustoExplorer.BrowserSmoke/node_modules'))
    $analysisState.ExitCode = 0

    $analysisState.Calls.Clear()
    & $runner -RepositoryRoot $directory -Check PowerShell
    Assert-True (@($analysisState.Calls | Where-Object Executable -eq 'Save-PSResource').Count -eq 1) 'PowerShell restores its exact tool version when absent.'
    $analysisState.Diagnostics = @([pscustomobject]@{ ScriptName = 'fixture.ps1'; Line = 1; RuleName = 'FixtureRule'; Message = 'Fixture finding' })
    Assert-Throws { & $runner -RepositoryRoot $directory -Check PowerShell } 'PowerShell analysis found 1 issue'
    $analysisState.Diagnostics = @()
    $analysisState.GitExitCode = 9
    Assert-Throws { & $runner -RepositoryRoot $directory -Check PowerShell } 'Could not enumerate PowerShell'
    $analysisState.GitExitCode = 0

    Assert-Throws { & $runner -RepositoryRoot $directory -Check Workflows } 'SHA-256 verification'
    Assert-Throws { & $runner -RepositoryRoot $directory -Check PowerShell -UpdateComplexityBaseline } 'requires the Complexity check'

    $analysisState.Calls.Clear()
    & $runner -RepositoryRoot $directory -Check Complexity
    Assert-True ($analysisState.Calls.Count -eq 3) 'Complexity runs policy tests, formatting, then measurement.'
    Assert-True ($analysisState.Calls[0].Arguments -contains '--self-test') 'Policy tests precede measurement.'
    Assert-True ($analysisState.Calls[2].Arguments -contains '--no-build') 'Measurement uses the exact tooling build that passed tests.'
    Assert-True ($analysisState.Calls[2].Arguments -notcontains '--update-baseline') 'Normal validation never updates the baseline.'

    $analysisState.Calls.Clear()
    & $runner -RepositoryRoot $directory -Check Complexity -UpdateComplexityBaseline
    Assert-True ($analysisState.Calls[2].Arguments -contains '--update-baseline') 'Baseline updates require an explicit switch.'

    $analysisState.ExitCode = 9
    Assert-Throws { & $runner -RepositoryRoot $directory -Check Complexity } 'complexity check failed with exit code 9'
    $analysisState.ExitCode = 0
    $analysisState.FailPolicyTests = $true
    $analysisState.Calls.Clear()
    Assert-Throws { & $runner -RepositoryRoot $directory -Check Complexity } 'policy tests failed'
    Assert-True ($analysisState.Calls.Count -eq 1) 'Failed policy tests prevent measurement.'

    Write-Host 'Static analysis script tests passed.'
}
finally {
    Set-Location $originalLocation
    Remove-Item -LiteralPath $directory -Recurse -Force
    $global:LASTEXITCODE = $originalExitCode
}