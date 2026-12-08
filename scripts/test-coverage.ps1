<#
.SYNOPSIS
    Runs every test with code coverage and builds an HTML report.

.DESCRIPTION
    Uses coverage.runsettings (coverlet) and the ReportGenerator local tool from dotnet-tools.json.
    Integration tests start PostgreSQL and Prometheus containers, so Docker must be running.
    The report is written to artifacts/coverage (ignored by Git); open index.html.

.PARAMETER MinimumLineCoverage
    Fails (exit code 1) when total line coverage is below this percentage. 0 turns the check off.

.EXAMPLE
    ./scripts/test-coverage.ps1
    ./scripts/test-coverage.ps1 -Filter "FullyQualifiedName~UnitTests" -NoBrowser
#>
[CmdletBinding()]
param(
    [string] $Filter,
    [double] $MinimumLineCoverage = 0,
    [switch] $NoBrowser
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$results = Join-Path $root 'artifacts/test-results'
$report = Join-Path $root 'artifacts/coverage'

Remove-Item $results, $report -Recurse -Force -ErrorAction SilentlyContinue

Push-Location $root
try {
    dotnet tool restore | Out-Null

    $testArgs = @('test', 'hanys.slnx', '--settings', 'coverage.runsettings', '--results-directory', $results, '--logger', 'trx')
    if ($Filter) { $testArgs += @('--filter', $Filter) }
    dotnet @testArgs
    $testExit = $LASTEXITCODE

    dotnet reportgenerator `
        "-reports:$results/**/coverage.cobertura.xml" `
        "-targetdir:$report" `
        '-reporttypes:Html;TextSummary;MarkdownSummaryGithub;Cobertura' `
        '-title:Hanys' | Out-Null

    Get-Content (Join-Path $report 'Summary.txt') | Select-Object -First 12

    if ($MinimumLineCoverage -gt 0) {
        [xml] $merged = Get-Content (Join-Path $report 'Cobertura.xml')
        $lineRate = [double] $merged.coverage.'line-rate' * 100
        if ($lineRate -lt $MinimumLineCoverage) {
            Write-Error ("Line coverage {0:N1}% is below the minimum of {1}%." -f $lineRate, $MinimumLineCoverage)
        }
    }

    if (-not $NoBrowser -and $IsWindows -ne $false) {
        Write-Host "Report: $(Join-Path $report 'index.html')"
    }

    exit $testExit
}
finally {
    Pop-Location
}
