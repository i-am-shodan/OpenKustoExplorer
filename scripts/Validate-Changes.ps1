<#
.SYNOPSIS
Runs focused checks on current sources, or the full managed validation gates.
.EXAMPLE
./scripts/Validate-Changes.ps1 -Project Presentation -Filter FullyQualifiedName~MainWindowViewModelTests
.EXAMPLE
./scripts/Validate-Changes.ps1 -Mode Full -Plan
#>
[CmdletBinding()]
param(
    [ValidateSet('Fast', 'Full', 'Static')]
    [string] $Mode = 'Fast',

    [ValidateSet('Application', 'Architecture', 'Domain', 'Graph', 'Infrastructure', 'Local', 'Presentation', 'Web')]
    [string[]] $Project = @(),

    [string] $Filter,

    [string[]] $Include = @(),

    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',

    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot),

    [switch] $Plan
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($Mode -eq 'Fast' -and $Project.Count -eq 0) {
    throw 'Fast mode requires -Project, for example: -Project Presentation -Filter FullyQualifiedName~MainWindowViewModelTests.'
}

if ($Mode -in @('Full', 'Static') -and ($Project.Count -gt 0 -or $Filter -or $Include.Count -gt 0)) {
    throw "$Mode mode does not accept -Project, -Filter, or -Include; its checks must remain unfiltered."
}

if ($Filter -and @($Project | Where-Object { $_ -ne 'Architecture' }).Count -eq 0) {
    throw 'Select a non-Architecture project for -Filter; architecture tests always run unfiltered.'
}

$repositoryPath = [IO.Path]::GetFullPath($RepositoryRoot)
$solutionPath = Join-Path $repositoryPath 'OpenKustoExplorer.slnx'
if (-not (Test-Path -LiteralPath $solutionPath -PathType Leaf)) {
    throw "Solution not found: $solutionPath"
}

$checks = [Collections.Generic.List[object]]::new()

function Add-Check {
    param(
        [string] $Name,
        [string] $Executable,
        [string[]] $Arguments
    )

    $checks.Add([pscustomobject]@{
        Name = $Name
        Executable = $Executable
        Arguments = $Arguments
    })
}

Add-Check 'Whitespace' 'git' @('diff', '--check')

if ($Mode -eq 'Static') {
    foreach ($script in @('Test-ValidationScripts.ps1', 'Test-StaticAnalysisScripts.ps1')) {
        Add-Check $script 'pwsh' @('-NoProfile', '-File', "scripts/$script")
    }

    Add-Check 'Restore solution' 'dotnet' @('restore', 'OpenKustoExplorer.slnx')
    foreach ($analysis in @('PowerShell', 'JavaScript', 'Workflows', 'Duplication', 'Complexity')) {
        Add-Check "$analysis analysis" 'pwsh' @(
            '-NoProfile', '-File', 'scripts/Invoke-StaticAnalysis.ps1', '-Check', $analysis
        )
    }
}
elseif ($Mode -eq 'Full') {
    foreach ($script in @(
        'Test-ValidationScripts.ps1',
        'Test-StaticAnalysisScripts.ps1',
        'Test-ReleaseVersionScripts.ps1',
        'Test-CodeCoverageScripts.ps1',
        'Test-MacOSApplicationBundle.ps1'
    )) {
        Add-Check $script 'pwsh' @('-NoProfile', '-File', "scripts/$script")
    }

    Add-Check 'WebAssembly workload restore' 'dotnet' @(
        'workload', 'restore', 'src/OpenKustoExplorer.Browser/OpenKustoExplorer.Browser.csproj'
    )
    Add-Check 'Restore solution' 'dotnet' @('restore', 'OpenKustoExplorer.slnx')
    Add-Check 'Static analysis' 'pwsh' @('-NoProfile', '-File', 'scripts/Invoke-StaticAnalysis.ps1')
    Add-Check 'Formatting' 'dotnet' @('format', 'OpenKustoExplorer.slnx', '--verify-no-changes', '--no-restore')
    Add-Check 'Build solution' 'dotnet' @(
        'build', 'OpenKustoExplorer.slnx', '--configuration', $Configuration, '--no-restore', '-warnaserror'
    )
    Add-Check 'All managed tests' 'dotnet' @(
        'test', 'OpenKustoExplorer.slnx', '--configuration', $Configuration, '--no-build', '--no-restore',
        '--logger', 'console;verbosity=minimal'
    )
    Add-Check 'Coverage gate' 'pwsh' @(
        '-NoProfile', '-File', 'scripts/Measure-CodeCoverage.ps1', '-Configuration', $Configuration,
        '-UseExistingBuild', '-MinimumLineRate', '75'
    )
}
else {
    $changedFiles = @($Include)
    if ($changedFiles.Count -eq 0) {
        $tracked = @(& git -C $repositoryPath -c core.quotepath=false diff --name-only --diff-filter=ACMRTUXB HEAD --)
        if ($LASTEXITCODE -ne 0) {
            throw 'Could not discover tracked changes; supply -Include explicitly.'
        }

        $untracked = @(& git -C $repositoryPath -c core.quotepath=false ls-files --others --exclude-standard)
        if ($LASTEXITCODE -ne 0) {
            throw 'Could not discover untracked changes; supply -Include explicitly.'
        }

        $changedFiles = @($tracked) + @($untracked)
    }

    $formatFiles = @(
        foreach ($file in $changedFiles) {
            $absolutePath = [IO.Path]::GetFullPath($file, $repositoryPath)
            $relativePath = [IO.Path]::GetRelativePath($repositoryPath, $absolutePath).Replace('\', '/')
            if ($relativePath -eq '..' -or $relativePath.StartsWith('../', [StringComparison]::Ordinal)) {
                throw "Included files must be inside the repository: $file"
            }

            if ([IO.Path]::GetExtension($absolutePath) -eq '.cs' -and (Test-Path -LiteralPath $absolutePath -PathType Leaf)) {
                $absolutePath
            }
        }
    ) | Sort-Object -Unique

    $projects = @(@($Project) + @('Architecture') | ForEach-Object {
        [Globalization.CultureInfo]::InvariantCulture.TextInfo.ToTitleCase($_.ToLowerInvariant())
    } | Select-Object -Unique)
    foreach ($name in $projects) {
        $testProject = "tests/OpenKustoExplorer.$name.Tests/OpenKustoExplorer.$name.Tests.csproj"
        if (-not (Test-Path -LiteralPath (Join-Path $repositoryPath $testProject) -PathType Leaf)) {
            throw "Test project not found: $testProject"
        }

        Add-Check "Restore $name" 'dotnet' @('restore', $testProject)
        if (@($formatFiles).Count -gt 0) {
            Add-Check "Formatting $name" 'dotnet' (@(
                'format', $testProject, '--verify-no-changes', '--no-restore', '--include'
            ) + @($formatFiles))
        }

        Add-Check "Build $name" 'dotnet' @(
            'build', $testProject, '--configuration', $Configuration, '--no-restore', '-warnaserror'
        )
        $testArguments = @(
            'test', $testProject, '--configuration', $Configuration, '--no-build', '--no-restore',
            '--logger', 'console;verbosity=minimal'
        )
        if ($Filter -and $name -ne 'Architecture') {
            $testArguments += @('--filter', $Filter)
        }

        $testArguments += @('--', 'RunConfiguration.TreatNoTestsAsError=true')
        Add-Check "Tests $name" 'dotnet' $testArguments
    }
}

if ($Plan) {
    return $checks.ToArray()
}

Push-Location $repositoryPath
try {
    foreach ($check in $checks) {
        Write-Host "==> $($check.Name)"
        $executable = $check.Executable
        $arguments = $check.Arguments
        & $executable @arguments
        if ($LASTEXITCODE -ne 0) {
            throw "$($check.Name) failed with exit code $LASTEXITCODE. Remaining checks were not run."
        }
    }

    Write-Host "$Mode validation passed. Browser smoke and Native AOT publication/execution are separate explicit checks."
}
finally {
    Pop-Location
}
