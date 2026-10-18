[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string[]] $ReportPath,

    [string] $RepositoryRoot = (Split-Path -Parent $PSScriptRoot),

    [string] $OutputDirectory,

    [string] $ThresholdsPath,

    [ValidateRange(0, 1000)]
    [int] $TopUncoveredCount = 25,

    [string[]] $ExpectedProject = @(),

    [ValidateRange(-1, 100)]
    [decimal] $MinimumLineRate = -1,

    [ValidateRange(-1, 100)]
    [decimal] $MinimumBranchRate = -1,

    [hashtable] $MinimumProjectLineRate = @{},

    [hashtable] $MinimumProjectBranchRate = @{}
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$pathComparison = if ([OperatingSystem]::IsWindows()) {
    [StringComparison]::OrdinalIgnoreCase
}
else {
    [StringComparison]::Ordinal
}
$pathComparer = if ([OperatingSystem]::IsWindows()) {
    [StringComparer]::OrdinalIgnoreCase
}
else {
    [StringComparer]::Ordinal
}

function Get-NormalizedPath {
    param(
        [Parameter(Mandatory)]
        [string] $Path
    )

    return [IO.Path]::GetFullPath($Path).TrimEnd(
        [IO.Path]::DirectorySeparatorChar,
        [IO.Path]::AltDirectorySeparatorChar)
}

function Test-ChildPath {
    param(
        [Parameter(Mandatory)]
        [string] $Path,

        [Parameter(Mandatory)]
        [string] $ParentPath
    )

    if ($Path.Equals($ParentPath, $pathComparison)) {
        return $true
    }

    $prefix = $ParentPath + [IO.Path]::DirectorySeparatorChar
    return $Path.StartsWith($prefix, $pathComparison)
}

function Resolve-SourceFile {
    param(
        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [string[]] $SourceRoots,

        [Parameter(Mandatory)]
        [string] $FileName,

        [Parameter(Mandatory)]
        [string] $SourceDirectory
    )

    $normalizedFileName = $FileName.Replace(
        '\',
        [IO.Path]::DirectorySeparatorChar).Replace(
            '/',
            [IO.Path]::DirectorySeparatorChar)
    $candidates = [Collections.Generic.List[string]]::new()
    if ([IO.Path]::IsPathRooted($normalizedFileName)) {
        $candidates.Add($normalizedFileName)
    }

    foreach ($sourceRoot in $SourceRoots) {
        $normalizedSourceRoot = $sourceRoot.Replace(
            '\',
            [IO.Path]::DirectorySeparatorChar).Replace(
                '/',
                [IO.Path]::DirectorySeparatorChar)
        if (-not [IO.Path]::IsPathRooted($normalizedSourceRoot)) {
            $normalizedSourceRoot = Join-Path $SourceDirectory $normalizedSourceRoot
        }

        $candidates.Add((Join-Path $normalizedSourceRoot $normalizedFileName))
    }

    foreach ($candidate in $candidates) {
        try {
            $fullPath = Get-NormalizedPath -Path $candidate
        }
        catch {
            continue
        }

        $isProductionSource = Test-ChildPath -Path $fullPath -ParentPath $SourceDirectory
        $isCSharp = [IO.Path]::GetExtension($fullPath).Equals(
            '.cs',
            [StringComparison]::OrdinalIgnoreCase)
        $isPhysicalFile = Test-Path -LiteralPath $fullPath -PathType Leaf
        if ($isProductionSource -and $isCSharp -and $isPhysicalFile) {
            return $fullPath
        }
    }

    return $null
}

$repositoryPath = Get-NormalizedPath -Path $RepositoryRoot
if ($ThresholdsPath) {
    $policyPath = [IO.Path]::GetFullPath($ThresholdsPath, $repositoryPath)
    $policy = Get-Content -LiteralPath $policyPath -Raw | ConvertFrom-Json -AsHashtable
    foreach ($name in @('MinimumLineRate', 'MinimumBranchRate', 'Projects')) {
        if (-not $policy.ContainsKey($name)) {
            throw "Coverage policy is missing $name."
        }
    }

    foreach ($name in @('MinimumLineRate', 'MinimumBranchRate')) {
        $rate = [decimal] $policy[$name]
        if ($rate -lt 0 -or $rate -gt 100) {
            throw "Invalid coverage policy ${name}: $rate"
        }
    }

    if ($MinimumLineRate -lt 0) { $MinimumLineRate = [decimal] $policy.MinimumLineRate }
    if ($MinimumBranchRate -lt 0) { $MinimumBranchRate = [decimal] $policy.MinimumBranchRate }
    $MinimumProjectLineRate = $MinimumProjectLineRate.Clone()
    $MinimumProjectBranchRate = $MinimumProjectBranchRate.Clone()
    foreach ($entry in $policy.Projects.GetEnumerator()) {
        if (-not $entry.Value.ContainsKey('Line') -or -not $entry.Value.ContainsKey('Branch')) {
            throw "Coverage policy requires line and branch floors for $($entry.Key)."
        }

        if (-not $MinimumProjectLineRate.ContainsKey($entry.Key)) {
            $MinimumProjectLineRate[$entry.Key] = $entry.Value.Line
        }

        if (-not $MinimumProjectBranchRate.ContainsKey($entry.Key)) {
            $MinimumProjectBranchRate[$entry.Key] = $entry.Value.Branch
        }
    }
}

$sourceDirectory = Get-NormalizedPath -Path (Join-Path $repositoryPath 'src')
if (-not (Test-Path -LiteralPath $sourceDirectory -PathType Container)) {
    throw "Production source directory not found: $sourceDirectory"
}

$reportFiles = [Collections.Generic.List[IO.FileInfo]]::new()
foreach ($path in $ReportPath) {
    $resolvedPaths = @(Resolve-Path -Path $path -ErrorAction SilentlyContinue)
    if ($resolvedPaths.Count -eq 0) {
        throw "Coverage report path did not match any files: $path"
    }

    foreach ($resolvedPath in $resolvedPaths) {
        $item = Get-Item -LiteralPath $resolvedPath.Path
        if (-not $item.PSIsContainer) {
            $reportFiles.Add($item)
        }
    }
}

$reports = @($reportFiles | Sort-Object FullName -Unique)
if ($reports.Count -eq 0) {
    throw 'No coverage reports were provided.'
}

$lineMap = [Collections.Generic.Dictionary[string, object]]::new($pathComparer)
foreach ($report in $reports) {
    [xml] $coverage = Get-Content -LiteralPath $report.FullName -Raw
    $sourceRoots = @(
        $coverage.SelectNodes('/coverage/sources/source') |
            ForEach-Object { $_.InnerText.Trim() } |
            Where-Object { $_ }
    )

    foreach ($package in @($coverage.coverage.packages.package)) {
        foreach ($class in @($package.classes.class)) {
            $sourceFile = Resolve-SourceFile `
                -SourceRoots $sourceRoots `
                -FileName ([string] $class.filename) `
                -SourceDirectory $sourceDirectory
            if ($null -eq $sourceFile) {
                continue
            }

            $relativePath = [IO.Path]::GetRelativePath($sourceDirectory, $sourceFile).Replace('\', '/')
            $project = $relativePath.Split('/')[0]
            foreach ($line in @($class.SelectNodes('./lines/line'))) {
                $lineNumber = [int] $line.number
                $key = "$sourceFile|$lineNumber"
                $covered = [int] $line.hits -gt 0
                if ($lineMap.ContainsKey($key)) {
                    if ($covered) {
                        $lineMap[$key].Covered = $true
                    }
                }
                else {
                    $lineMap.Add($key, [pscustomobject] @{
                        Project = $project
                        RelativePath = $relativePath
                        Line = $lineNumber
                        Covered = $covered
                    })
                }
            }
        }
    }
}

$lines = @($lineMap.Values)
if ($lines.Count -eq 0) {
    throw 'Coverage reports contained no executable lines for physical source files under src.'
}

$branchMap = [Collections.Generic.Dictionary[string, object]]::new($pathComparer)
$branchReportCount = 0
foreach ($report in $reports) {
    $branchReportPath = Join-Path $report.DirectoryName 'coverage.opencover.xml'
    if (-not (Test-Path -LiteralPath $branchReportPath -PathType Leaf)) {
        continue
    }

    $branchReportCount++
    [xml] $branchCoverage = Get-Content -LiteralPath $branchReportPath -Raw
    foreach ($module in $branchCoverage.SelectNodes('/CoverageSession/Modules/Module')) {
        $sourceFiles = @{}
        foreach ($file in $module.SelectNodes('./Files/File')) {
            $sourceFiles[[string] $file.uid] = Resolve-SourceFile `
                -SourceRoots @() `
                -FileName ([string] $file.fullPath) `
                -SourceDirectory $sourceDirectory
        }

        foreach ($method in $module.SelectNodes('./Classes/Class/Methods/Method')) {
            $methodName = $method.SelectSingleNode('./Name').InnerText
            foreach ($branch in $method.SelectNodes('./BranchPoints/BranchPoint')) {
                $fileId = $branch.GetAttribute('fileid')
                if (-not $fileId) {
                    $fileReference = $method.SelectSingleNode('./FileRef')
                    if ($null -ne $fileReference) {
                        $fileId = $fileReference.GetAttribute('uid')
                    }
                }

                $sourceFile = $sourceFiles[$fileId]
                if (-not $sourceFile) {
                    continue
                }

                $relativePath = [IO.Path]::GetRelativePath($sourceDirectory, $sourceFile).Replace('\', '/')
                $key = "$sourceFile|$methodName|$($branch.sl)|$($branch.offset)|$($branch.path)|$($branch.GetAttribute('offsetend'))"
                $covered = [long] $branch.vc -gt 0
                if ($branchMap.ContainsKey($key)) {
                    if ($covered) {
                        $branchMap[$key].Covered = $true
                    }
                }
                else {
                    $branchMap.Add($key, [pscustomobject] @{
                        Project = $relativePath.Split('/')[0]
                        Covered = $covered
                    })
                }
            }
        }
    }
}

if (($MinimumBranchRate -ge 0 -or $MinimumProjectBranchRate.Count -gt 0) -and
    $branchReportCount -ne $reports.Count) {
    throw 'Branch coverage gates require an OpenCover report beside every Cobertura report.'
}

$branches = @($branchMap.Values)
$coveredBranches = @($branches | Where-Object Covered).Count
$validBranches = $branches.Count
$branchRatePercent = if ($branchReportCount -eq 0) { $null }
elseif ($validBranches -eq 0) { [decimal] 100 }
else { [decimal] $coveredBranches / $validBranches * 100 }

$coveredLines = @($lines | Where-Object Covered).Count
$validLines = $lines.Count
$uncoveredLines = $validLines - $coveredLines
$lineRate = [decimal] $coveredLines / $validLines
$lineRatePercent = $lineRate * 100

$projectSummaries = @(
    $lines |
        Group-Object Project |
        ForEach-Object {
            $projectLines = @($_.Group)
            $projectCovered = @($projectLines | Where-Object Covered).Count
            $projectName = $_.Name
            $projectBranches = @($branches | Where-Object Project -EQ $projectName)
            $projectCoveredBranches = @($projectBranches | Where-Object Covered).Count
            [pscustomobject] @{
                Project = $_.Name
                CoveredLines = $projectCovered
                ValidLines = $projectLines.Count
                UncoveredLines = $projectLines.Count - $projectCovered
                LineRatePercent = [decimal] $projectCovered / $projectLines.Count * 100
                CoveredBranches = $projectCoveredBranches
                ValidBranches = $projectBranches.Count
                BranchRatePercent = if ($branchReportCount -eq 0) { $null }
                elseif ($projectBranches.Count -eq 0) { [decimal] 100 }
                else { [decimal] $projectCoveredBranches / $projectBranches.Count * 100 }
            }
        } |
        Sort-Object Project
)
$actualProjects = @($projectSummaries.Project)
$missingProjects = @(
    $ExpectedProject |
        Where-Object { $_ -notin $actualProjects } |
        Sort-Object -Unique
)
if ($missingProjects.Count -gt 0) {
    throw "Coverage reports are missing expected projects: $($missingProjects -join ', ')"
}

$fileSummaries = @(
    $lines |
        Group-Object RelativePath |
        ForEach-Object {
            $fileLines = @($_.Group)
            $fileCovered = @($fileLines | Where-Object Covered).Count
            [pscustomobject] @{
                Project = $fileLines[0].Project
                RelativePath = $_.Name
                CoveredLines = $fileCovered
                ValidLines = $fileLines.Count
                UncoveredLines = $fileLines.Count - $fileCovered
                LineRatePercent = [decimal] $fileCovered / $fileLines.Count * 100
            }
        } |
        Sort-Object `
            @{ Expression = 'UncoveredLines'; Descending = $true },
            @{ Expression = 'ValidLines'; Descending = $true },
            RelativePath
)
$topUncoveredFiles = @($fileSummaries | Select-Object -First $TopUncoveredCount)

$summary = [pscustomobject] @{
    GeneratedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    RepositoryRoot = $repositoryPath
    ReportCount = $reports.Count
    ReportPaths = @($reports.FullName)
    FileCount = $fileSummaries.Count
    CoveredLines = $coveredLines
    ValidLines = $validLines
    UncoveredLines = $uncoveredLines
    LineRate = $lineRate
    LineRatePercent = $lineRatePercent
    BranchReportCount = $branchReportCount
    CoveredBranches = $coveredBranches
    ValidBranches = $validBranches
    BranchRatePercent = $branchRatePercent
    Projects = $projectSummaries
    TopUncoveredFiles = $topUncoveredFiles
}

$invariantCulture = [Globalization.CultureInfo]::InvariantCulture
$rateText = $lineRatePercent.ToString('F2', $invariantCulture)
Write-Host "Production line coverage: $rateText% ($coveredLines/$validLines)"
if ($null -ne $branchRatePercent) {
    Write-Host "Production branch coverage: $($branchRatePercent.ToString('F2', $invariantCulture))% ($coveredBranches/$validBranches)"
}
Write-Host "Reports: $($reports.Count); files: $($fileSummaries.Count); uncovered lines: $uncoveredLines"
$projectSummaries |
    Select-Object Project, CoveredLines, ValidLines, UncoveredLines,
        @{ Name = 'LineRatePercent'; Expression = { $_.LineRatePercent.ToString('F2', $invariantCulture) } } |
    Format-Table -AutoSize |
    Out-Host

if ($OutputDirectory) {
    $outputPath = [IO.Path]::GetFullPath($OutputDirectory, $repositoryPath)
    $null = New-Item -ItemType Directory -Path $outputPath -Force
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $outputPath 'summary.json') -Encoding utf8NoBOM

    $markdown = [Collections.Generic.List[string]]::new()
    $markdown.Add('## Code coverage')
    $markdown.Add('')
    $markdown.Add("**$rateText%** production line coverage ($coveredLines of $validLines executable lines).")
    $markdown.Add('')
    if ($null -ne $branchRatePercent) {
        $markdown.Add("**$($branchRatePercent.ToString('F2', $invariantCulture))%** production branch coverage ($coveredBranches of $validBranches branches).")
        $markdown.Add('')
    }

    $markdown.Add('| Project | Covered | Executable | Uncovered | Line coverage | Branch coverage |')
    $markdown.Add('| --- | ---: | ---: | ---: | ---: | ---: |')
    foreach ($projectSummary in $projectSummaries) {
        $projectRate = $projectSummary.LineRatePercent.ToString('F2', $invariantCulture)
        $projectBranchRate = if ($null -eq $projectSummary.BranchRatePercent) { 'n/a' }
        else { $projectSummary.BranchRatePercent.ToString('F2', $invariantCulture) + '%' }
        $markdown.Add("| $($projectSummary.Project) | $($projectSummary.CoveredLines) | $($projectSummary.ValidLines) | $($projectSummary.UncoveredLines) | $projectRate% | $projectBranchRate |")
    }

    $markdown.Add('')
    $markdown.Add('### Largest uncovered files')
    $markdown.Add('')
    $markdown.Add('| File | Covered | Executable | Uncovered | Line coverage |')
    $markdown.Add('| --- | ---: | ---: | ---: | ---: |')
    foreach ($fileSummary in $topUncoveredFiles) {
        $fileRate = $fileSummary.LineRatePercent.ToString('F2', $invariantCulture)
        $markdown.Add("| ``$($fileSummary.RelativePath)`` | $($fileSummary.CoveredLines) | $($fileSummary.ValidLines) | $($fileSummary.UncoveredLines) | $fileRate% |")
    }

    $markdown | Set-Content -LiteralPath (Join-Path $outputPath 'summary.md') -Encoding utf8NoBOM
}

$isBelowMinimum = ([decimal] $coveredLines * 100) -lt ($MinimumLineRate * $validLines)
if ($MinimumLineRate -ge 0 -and $isBelowMinimum) {
    throw "Production line coverage $rateText% is below the required $MinimumLineRate%."
}

if ($MinimumBranchRate -ge 0 -and
    ([decimal] $coveredBranches * 100) -lt ($MinimumBranchRate * $validBranches)) {
    throw "Production branch coverage $branchRatePercent% is below the required $MinimumBranchRate%."
}

foreach ($metric in @('Line', 'Branch')) {
    $thresholds = if ($metric -eq 'Line') { $MinimumProjectLineRate } else { $MinimumProjectBranchRate }
    foreach ($project in $thresholds.Keys) {
        $minimum = [decimal] $thresholds[$project]
        if ($minimum -lt 0 -or $minimum -gt 100) {
            throw "Invalid $metric coverage threshold for ${project}: $minimum"
        }

        $projectSummary = $projectSummaries | Where-Object Project -EQ $project
        if ($null -eq $projectSummary) {
            throw "Coverage threshold project is missing from reports: $project"
        }

        $suffix = if ($metric -eq 'Line') { 'Lines' } else { 'Branches' }
        $covered = $projectSummary."Covered$suffix"
        $valid = $projectSummary."Valid$suffix"
        if (([decimal] $covered * 100) -lt ($minimum * $valid)) {
            throw "$project $metric coverage is below the required $minimum%."
        }
    }
}

return $summary