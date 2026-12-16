[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$validator = Join-Path $PSScriptRoot 'Validate-Changes.ps1'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$include = 'src/OpenKustoExplorer.Presentation/Workbench/MainWindowViewModel.cs'
$testFilter = 'FullyQualifiedName~TabSearch|FullyQualifiedName~TabGroups'
$validationState = [pscustomobject]@{
    Calls = [Collections.Generic.List[object]]::new()
    FailVerb = ''
}
$originalLocation = (Get-Location).Path
$originalExitCode = Get-Variable -Name LASTEXITCODE -Scope Global -ValueOnly -ErrorAction SilentlyContinue

function Assert-True {
    param([bool] $Condition, [string] $Scenario)

    if (-not $Condition) {
        throw "Validation script test failed: $Scenario"
    }
}

function Assert-Throws {
    param([scriptblock] $Action, [string] $Message)

    $caught = $false
    try {
        & $Action
    }
    catch {
        Assert-True ($_.Exception.Message.Contains($Message, [StringComparison]::Ordinal)) "Expected error containing '$Message', got '$_'."
        $caught = $true
    }

    Assert-True $caught "Expected error containing '$Message'."
}

function dotnet {
    $validationState.Calls.Add([pscustomobject]@{ Executable = 'dotnet'; Arguments = @($args) })
    $global:LASTEXITCODE = if ($args[0] -eq $validationState.FailVerb) { 9 } else { 0 }
}

function git {
    $validationState.Calls.Add([pscustomobject]@{ Executable = 'git'; Arguments = @($args) })
    $global:LASTEXITCODE = 0
}

function pwsh {
    $validationState.Calls.Add([pscustomobject]@{ Executable = 'pwsh'; Arguments = @($args) })
    $global:LASTEXITCODE = 0
}

try {
    $fast = @(& $validator -Project Presentation -Filter $testFilter -Include $include -Plan)
    $tests = @($fast | Where-Object { $_.Executable -eq 'dotnet' -and $_.Arguments[0] -eq 'test' })
    Assert-True ($tests.Count -eq 2) 'Fast mode runs the selected project and architecture tests.'
    Assert-True ($tests[0].Arguments -contains $testFilter) 'The complete filter remains one argument.'
    Assert-True ($tests[1].Arguments -notcontains '--filter') 'Architecture tests cannot be filtered.'
    Assert-True ($tests[0].Arguments -contains 'RunConfiguration.TreatNoTestsAsError=true') 'An empty test selection is an error.'
    Assert-True (@($fast | Where-Object { $_.Arguments -contains 'publish' }).Count -eq 0) 'Fast mode never publishes.'
    Assert-True ($validationState.Calls.Count -eq 0) 'Plan mode does not execute checks.'

    foreach ($test in $tests) {
        $prior = @($fast | Select-Object -First ([Array]::IndexOf($fast, $test)))
        $build = @($prior | Where-Object {
            $_.Executable -eq 'dotnet' -and $_.Arguments[0] -eq 'build' -and $_.Arguments[1] -eq $test.Arguments[1]
        })
        Assert-True ($build.Count -eq 1) 'Every no-build test has a preceding build of the same project.'
        Assert-True ($build[0].Arguments -contains 'Release') 'Build and tests use the requested configuration.'
    }

    $format = @($fast | Where-Object { $_.Arguments[0] -eq 'format' })
    Assert-True ($format.Count -eq 2) 'Fast mode checks changed-file formatting in the selected project graphs.'
    Assert-True ($format[0].Arguments -contains [IO.Path]::GetFullPath($include, $repositoryRoot)) 'Formatting uses absolute source paths independent of project location.'

    $lowercase = @(& $validator -Project presentation -Include AGENTS.md -Plan)
    Assert-True (@($lowercase | Where-Object { $_.Name -ceq 'Build Presentation' }).Count -eq 1) 'Project names resolve canonically on case-sensitive filesystems.'

    $deduplicated = @(& $validator -Project Architecture, Architecture -Include AGENTS.md -Configuration Debug -Plan)
    $deduplicatedTests = @($deduplicated | Where-Object { $_.Arguments[0] -eq 'test' })
    Assert-True ($deduplicatedTests.Count -eq 1) 'Architecture is not duplicated.'
    Assert-True ($deduplicatedTests[0].Arguments -contains 'Debug') 'Debug configuration is propagated.'

    $full = @(& $validator -Mode Full -Plan)
    $fullTests = @($full | Where-Object { $_.Executable -eq 'dotnet' -and $_.Arguments[0] -eq 'test' })
    Assert-True ($fullTests.Count -eq 1 -and $fullTests[0].Arguments[1] -eq 'OpenKustoExplorer.slnx') 'Full mode runs the solution.'
    Assert-True ($fullTests[0].Arguments -notcontains '--filter') 'Full mode remains unfiltered.'
    Assert-True (@($full | Where-Object { $_.Name -eq 'Coverage gate' }).Count -eq 1) 'Full mode includes the existing coverage gate.'
    Assert-True (@($full | Where-Object { $_.Arguments -contains 'publish' }).Count -eq 0) 'Full mode does not publish app artifacts.'
    Assert-True (@($full | Where-Object Name -eq 'Static analysis').Count -eq 1) 'Full mode includes static analysis.'

    $static = @(& $validator -Mode Static -Plan)
    foreach ($analysis in @('PowerShell', 'JavaScript', 'Workflows', 'Duplication', 'Complexity')) {
        Assert-True (@($static | Where-Object { $_.Arguments -contains $analysis }).Count -eq 1) "Static mode includes $analysis."
    }

    Assert-True (@($static | Where-Object { $_.Arguments[0] -in @('build', 'publish', 'test') }).Count -eq 0) 'Static mode never builds, publishes, or launches applications.'
    Assert-True (@($static | Where-Object Name -eq 'WebAssembly workload restore').Count -eq 0) 'Local static analysis does not install or update machine workloads.'
    Assert-True ($validationState.Calls.Count -eq 0) 'Static planning does not execute tools or downloads.'

    Assert-Throws { & $validator -Plan } 'Fast mode requires -Project'
    Assert-Throws { & $validator -Mode Full -Filter Example -Plan } 'Full mode does not accept'
    Assert-Throws { & $validator -Mode Static -Project Domain -Plan } 'Static mode does not accept'
    Assert-Throws { & $validator -Project Architecture -Filter Example -Plan } 'architecture tests always run unfiltered'
    Assert-Throws { & $validator -Project Domain -Include ../outside.cs -Plan } 'Included files must be inside'

    $null = & $validator -Project Domain -Include AGENTS.md
    Assert-True (@($validationState.Calls | Where-Object { $_.Arguments[0] -eq 'test' }).Count -eq 2) 'Execution runs both test projects.'
    Assert-True ((Get-Location).Path -eq $originalLocation) 'Execution restores the working directory.'

    $validationState.Calls.Clear()
    $validationState.FailVerb = 'build'
    Assert-Throws { & $validator -Project Domain -Include AGENTS.md } 'Build Domain failed with exit code 9'
    Assert-True (@($validationState.Calls | Where-Object { $_.Arguments[0] -eq 'test' }).Count -eq 0) 'A failed build prevents stale test execution.'
    Assert-True ((Get-Location).Path -eq $originalLocation) 'Failure restores the working directory.'

    Write-Host 'Validation script tests passed.'
}
finally {
    $global:LASTEXITCODE = $originalExitCode
}
