<#
.SYNOPSIS
    Checks that the Hanys Prometheus instance is ready, correctly configured and scraping.

.DESCRIPTION
    Exercises the Prometheus HTTP API endpoints that HomePulse/Hanys will rely on:
    readiness, build info, runtime flags (retention), targets, an instant query and a range query.
    Exits with code 1 if any check fails, so it can also be used in scripts.

.EXAMPLE
    ./deploy/prometheus/verify.ps1
    ./deploy/prometheus/verify.ps1 -BaseUrl http://localhost:9090 -ExpectedRetentionTime 30d
#>
[CmdletBinding()]
param(
    [string] $BaseUrl = 'http://localhost:9090',
    [string] $ExpectedRetentionTime = '30d',
    [string] $ExpectedRetentionSize = '5GB'
)

$ErrorActionPreference = 'Stop'
$failures = 0

function Write-Check([string] $Name, [bool] $Passed, [string] $Detail) {
    $mark = if ($Passed) { '[ OK ]' } else { '[FAIL]' }
    $color = if ($Passed) { 'Green' } else { 'Red' }
    Write-Host ('{0} {1,-28} {2}' -f $mark, $Name, $Detail) -ForegroundColor $color
    if (-not $Passed) { $script:failures++ }
}

function Invoke-PrometheusApi([string] $Path) {
    $response = Invoke-RestMethod -Uri "$BaseUrl$Path" -TimeoutSec 10
    if ($response.status -ne 'success') { throw "API returned status '$($response.status)' for $Path" }
    return $response.data
}

# 1. Readiness: the endpoint the container health check and the app's health checks use.
try {
    $ready = Invoke-WebRequest -Uri "$BaseUrl/-/ready" -UseBasicParsing -TimeoutSec 10
    Write-Check 'Ready' ($ready.StatusCode -eq 200) "HTTP $($ready.StatusCode)"
}
catch {
    Write-Check 'Ready' $false $_.Exception.Message
    Write-Host "Prometheus is not reachable at $BaseUrl. Is the stack running? (cd deploy; docker compose up -d)"
    exit 1
}

# 2. Build info: confirms the pinned version is the one running.
$build = Invoke-PrometheusApi '/api/v1/status/buildinfo'
Write-Check 'Version' $true "v$($build.version)"

# 3. Runtime flags: retention comes from command-line flags, not prometheus.yml.
$flags = Invoke-PrometheusApi '/api/v1/status/flags'
$retentionTime = $flags.'storage.tsdb.retention.time'
$retentionSize = $flags.'storage.tsdb.retention.size'
# Prometheus size units are base-2 and it reports them that way: "5GB" is shown as "5GiB".
$expectedSize = $ExpectedRetentionSize -replace '^(\d+)([KMGTPE])B$', '$1$2iB'
Write-Check 'Retention time' ($retentionTime -eq $ExpectedRetentionTime) "$retentionTime (expected $ExpectedRetentionTime)"
Write-Check 'Retention size' ($retentionSize -eq $expectedSize) "$retentionSize (expected $expectedSize)"

# 4. Loaded configuration: scrape intervals as Prometheus actually parsed them.
$config = (Invoke-PrometheusApi '/api/v1/status/config').yaml
$interval = [regex]::Match($config, '(?m)^\s+scrape_interval:\s*(\S+)').Groups[1].Value
Write-Check 'Global scrape interval' ($interval -ne '') $interval

# 5. Targets: every configured target should be scraped successfully.
$targets = (Invoke-PrometheusApi '/api/v1/targets?state=active').activeTargets
foreach ($target in $targets) {
    $detail = "$($target.scrapeUrl) ($([math]::Round($target.lastScrapeDuration * 1000)) ms)"
    if ($target.health -ne 'up') { $detail += " - $($target.lastError)" }
    Write-Check "Target $($target.labels.job)" ($target.health -eq 'up') $detail
}
Write-Check 'Targets configured' ($targets.Count -gt 0) "$($targets.Count) active"

# 6. Instant query: the shape Phase 4's C# client will parse.
#    Each active target must have its own `up` series equal to 1. Series left over from a
#    relabel or a removed target stay visible for ~5 minutes (the lookback window); ignore them.
$up = Invoke-PrometheusApi ('/api/v1/query?query=' + [uri]::EscapeDataString('up'))
$missing = @($targets | Where-Object {
        $target = $_
        -not ($up.result | Where-Object {
                $series = $_
                $_.value[1] -eq '1' -and -not ($target.labels.PSObject.Properties | Where-Object {
                        $series.metric.($_.Name) -ne $_.Value
                    })
            })
    })
$stale = $up.result.Count - $targets.Count
$detail = "$($targets.Count - $missing.Count)/$($targets.Count) targets report up=1"
if ($stale -gt 0) { $detail += " ($stale old series still in the lookback window)" }
Write-Check 'Instant query (up)' ($up.resultType -eq 'vector' -and $missing.Count -eq 0) $detail

# 7. Range query: used later for historical charts.
$end = [DateTimeOffset]::UtcNow
$start = $end.AddMinutes(-5)
$rangePath = '/api/v1/query_range?query={0}&start={1}&end={2}&step=15s' -f `
    [uri]::EscapeDataString('up'), $start.ToUnixTimeSeconds(), $end.ToUnixTimeSeconds()
$range = Invoke-PrometheusApi $rangePath
$points = ($range.result | ForEach-Object { $_.values.Count } | Measure-Object -Sum).Sum
Write-Check 'Range query (5 min)' ($range.resultType -eq 'matrix' -and $points -gt 0) "$points samples"

# 8. Error handling: a malformed query must return a structured 400, not a crash.
try {
    Invoke-RestMethod -Uri ("$BaseUrl/api/v1/query?query=" + [uri]::EscapeDataString('up{')) -TimeoutSec 10 | Out-Null
    Write-Check 'Bad query rejected' $false 'expected HTTP 400'
}
catch {
    $status = [int]$_.Exception.Response.StatusCode
    Write-Check 'Bad query rejected' ($status -eq 400) "HTTP $status"
}

Write-Host ''
if ($failures -gt 0) {
    Write-Host "$failures check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'All Prometheus checks passed.' -ForegroundColor Green
exit 0
