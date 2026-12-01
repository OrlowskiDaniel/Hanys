<#
.SYNOPSIS
    Checks that the Hanys Prometheus instance is ready, correctly configured and scraping.

.DESCRIPTION
    Exercises the Prometheus HTTP API endpoints that HomePulse/Hanys will rely on:
    readiness, build info, runtime flags (retention), targets, an instant query and a range query.
    Exits with code 1 if any check fails, so it can also be used in scripts.

.PARAMETER ExpectedVersion
    Defaults to the version pinned in deploy/docker-compose.yml, so the image tag stays the
    single source of truth.

.EXAMPLE
    ./deploy/prometheus/verify.ps1
    ./deploy/prometheus/verify.ps1 -BaseUrl http://localhost:9090 -ExpectedRetentionTime 30d
#>
[CmdletBinding()]
param(
    [string] $BaseUrl = 'http://localhost:9090',
    [string] $ExpectedVersion,
    [string] $ExpectedRetentionTime = '30d',
    [string] $ExpectedRetentionSize = '5GB',
    [string] $GrafanaUrl = 'http://localhost:3002'
)

$ErrorActionPreference = 'Stop'
$failures = 0

if (-not $ExpectedVersion) {
    $composeFile = Join-Path $PSScriptRoot '..\docker-compose.yml'
    $pinned = Select-String -Path $composeFile -Pattern '^\s*image:\s*prom/prometheus:v?(\S+)\s*$' | Select-Object -First 1
    if (-not $pinned) {
        throw "Could not find the prom/prometheus image tag in $composeFile. Pass -ExpectedVersion explicitly."
    }
    $ExpectedVersion = $pinned.Matches[0].Groups[1].Value
}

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
Write-Check 'Version' ($build.version -eq $ExpectedVersion) "v$($build.version) (expected v$ExpectedVersion)"

# 3. Runtime flags: retention comes from command-line flags, not prometheus.yml.
$flags = Invoke-PrometheusApi '/api/v1/status/flags'
$retentionTime = $flags.'storage.tsdb.retention.time'
$retentionSize = $flags.'storage.tsdb.retention.size'
# Prometheus size units are base-2 and it reports them in its own normalised form: "5GB" is shown
# as "5GiB" and "1.5GB" as "1GiB512MiB". Compare both sides as byte counts instead of as text.
function ConvertTo-Bytes([string] $Size) {
    $unit = @{ '' = 1; K = 1KB; M = 1MB; G = 1GB; T = 1TB; P = 1PB; E = 1PB * 1KB }
    $parts = [regex]::Matches($Size, '(\d+(?:\.\d+)?)([KMGTPE]?)(?:i?B)?')
    if ($parts.Count -eq 0 -or ($parts | ForEach-Object { $_.Value }) -join '' -ne $Size) {
        throw "Unsupported size '$Size'. Use a Prometheus size such as 512MB, 5GB or 1.5GB."
    }
    $total = [decimal]0
    foreach ($part in $parts) {
        $total += [decimal]::Parse($part.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture) * $unit[$part.Groups[2].Value]
    }
    return [math]::Floor($total)
}
Write-Check 'Retention time' ($retentionTime -eq $ExpectedRetentionTime) "$retentionTime (expected $ExpectedRetentionTime)"
Write-Check 'Retention size' ((ConvertTo-Bytes $retentionSize) -eq (ConvertTo-Bytes $ExpectedRetentionSize)) `
    "$retentionSize (expected $ExpectedRetentionSize)"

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
#    Optional jobs (windows) only have targets when enabled, so require the mandatory ones explicitly.
$jobs = @($targets | ForEach-Object { $_.labels.job } | Sort-Object -Unique)
$missingJobs = @('prometheus', 'node', 'cadvisor' | Where-Object { $_ -notin $jobs })
Write-Check 'Required jobs present' ($missingJobs.Count -eq 0) `
    $(if ($missingJobs.Count -eq 0) { "$($targets.Count) active ($($jobs -join ', '))" } else { "missing: $($missingJobs -join ', ')" })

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

# 8. Host metrics from Node Exporter, read through the recording rules in rules/host.yml.
#    These are the exact series the app will query, so check each exists and is plausible.
function Get-RuleValue([string] $Record) {
    $result = (Invoke-PrometheusApi ('/api/v1/query?query=' + [uri]::EscapeDataString($Record))).result
    if ($result.Count -eq 0) { return $null }
    return [double]::Parse($result[0].value[1], [Globalization.CultureInfo]::InvariantCulture)
}

function Format-Bytes([double] $Bytes) { '{0:N1} GiB' -f ($Bytes / 1GB) }

$cpu = Get-RuleValue 'instance:node_cpu_utilisation:ratio'
Write-Check 'CPU utilisation' ($null -ne $cpu -and $cpu -ge 0 -and $cpu -le 1) `
    $(if ($null -eq $cpu) { 'no data (needs ~1 minute of scrapes after start-up)' } else { '{0:P1}' -f $cpu })

$memUsed = Get-RuleValue 'instance:node_memory_used:bytes'
$memTotal = Get-RuleValue 'instance:node_memory_total:bytes'
Write-Check 'Memory' ($memTotal -gt 0 -and $memUsed -ge 0 -and $memUsed -le $memTotal) `
    $(if ($memTotal -gt 0) { '{0} of {1} ({2:P1})' -f (Format-Bytes $memUsed), (Format-Bytes $memTotal), ($memUsed / $memTotal) } else { 'no data' })

$diskUsed = Get-RuleValue 'instance:node_disk_primary_used:bytes'
$diskTotal = Get-RuleValue 'instance:node_disk_primary_total:bytes'
Write-Check 'Primary disk' ($diskTotal -gt 0 -and $diskUsed -ge 0 -and $diskUsed -le $diskTotal) `
    $(if ($diskTotal -gt 0) { '{0} of {1} ({2:P1})' -f (Format-Bytes $diskUsed), (Format-Bytes $diskTotal), ($diskUsed / $diskTotal) } else { 'no data' })

$uptime = Get-RuleValue 'instance:node_uptime:seconds'
Write-Check 'Uptime' ($uptime -gt 0 -and $uptime -lt 10 * 365 * 86400) `
    $(if ($uptime -gt 0) { [TimeSpan]::FromSeconds([math]::Floor($uptime)).ToString('d\.hh\:mm\:ss') } else { 'no data' })

#    Cross-check against the Docker engine, an independent source, when the CLI is available.
#    Node Exporter describes the machine running Docker, so CPU count and memory must match.
if (Get-Command docker -ErrorAction SilentlyContinue) {
    $engine = docker info --format '{{.NCPU}} {{.MemTotal}}' 2>$null
    if ($LASTEXITCODE -eq 0 -and $engine) {
        $engineCpus, $engineMemory = $engine.Split(' ') | ForEach-Object { [double]$_ }
        $cores = (Invoke-PrometheusApi ('/api/v1/query?query=' + [uri]::EscapeDataString(
                    'count(count by (cpu) (node_cpu_seconds_total{job="node"}))'))).result[0].value[1]
        Write-Check 'Matches docker info' ([double]$cores -eq $engineCpus -and $memTotal -eq $engineMemory) `
            "$cores CPUs / $(Format-Bytes $memTotal) vs engine $engineCpus CPUs / $(Format-Bytes $engineMemory)"
    }
}

# 9. Container metrics from cAdvisor, read through the recording rules in rules/containers.yml.
#    Keyed by container name. While a container is being recreated, the old and new instance
#    briefly share a name; such names are left out of the comparisons rather than guessed.
$script:recreating = @{}
function Get-RuleSeries([string] $Record) {
    $series = @{}
    foreach ($item in (Invoke-PrometheusApi ('/api/v1/query?query=' + [uri]::EscapeDataString($Record))).result) {
        $name = $item.metric.name
        if ($series.ContainsKey($name)) { $script:recreating[$name] = $true }
        $series[$name] = [double]::Parse($item.value[1], [Globalization.CultureInfo]::InvariantCulture)
    }
    foreach ($name in @($script:recreating.Keys)) { $series.Remove($name) }
    return $series
}

$running = Get-RuleSeries 'container:running:bool == 1'
$cpuByContainer = Get-RuleSeries 'container:cpu_usage:cores'
$memoryByContainer = Get-RuleSeries 'container:memory_working_set:bytes'
$healthByContainer = Get-RuleSeries 'container:health_state:value'

foreach ($name in @($script:recreating.Keys)) { $running.Remove($name); $cpuByContainer.Remove($name); $memoryByContainer.Remove($name); $healthByContainer.Remove($name) }
if ($script:recreating.Count -gt 0) {
    Write-Host ('{0} {1,-28} {2}' -f '[INFO]', 'Being recreated (skipped)', ($script:recreating.Keys -join ', ')) -ForegroundColor Yellow
}

$incomplete = @($running.Keys | Where-Object { -not $cpuByContainer.ContainsKey($_) -or -not $memoryByContainer.ContainsKey($_) })
Write-Check 'Containers reported' ($running.Count -gt 0 -and $incomplete.Count -eq 0) `
    $(if ($incomplete.Count -eq 0) { "$($running.Count) running, each with CPU and memory" } else { "missing CPU/memory: $($incomplete -join ', ')" })

#    Cross-check against the Docker engine: same set of running containers, consistent
#    health, and memory close to `docker stats` (both are usage minus inactive file cache).
if (Get-Command docker -ErrorAction SilentlyContinue) {
    $dockerRunning = @(docker ps --format '{{.Names}}' 2>$null | Where-Object { $_ -and -not $script:recreating.ContainsKey($_) })
    if ($LASTEXITCODE -eq 0) {
        $notSeen = @($dockerRunning | Where-Object { -not $running.ContainsKey($_) })
        $notRunning = @($running.Keys | Where-Object { $_ -notin $dockerRunning })
        Write-Check 'Matches docker ps' ($notSeen.Count -eq 0 -and $notRunning.Count -eq 0) `
            $(if ($notSeen.Count + $notRunning.Count -eq 0) { "$($dockerRunning.Count) running containers" } `
              else { "missing in Prometheus: $($notSeen -join ', ') / not running in Docker: $($notRunning -join ', ')" })

        # Docker health: healthy=1, unhealthy or starting=0, no health check=-1.
        $healthMap = @{ healthy = 1; unhealthy = 0; starting = 0; none = -1 }
        $healthChecked = @($dockerRunning | Where-Object { $healthByContainer.ContainsKey($_) })
        $healthMismatch = @($healthChecked | Where-Object {
                $state = docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' $_ 2>$null
                $healthMap[$state] -ne $healthByContainer[$_]
            })
        Write-Check 'Health matches Docker' ($healthChecked.Count -gt 0 -and $healthMismatch.Count -eq 0) `
            $(if ($healthMismatch.Count -eq 0) { "$($healthChecked.Count) running containers checked" } else { "differs: $($healthMismatch -join ', ')" })

        # Taken seconds apart, so allow 10% or 8 MiB, whichever is larger.
        $stats = docker stats --no-stream --format '{{.Name}}|{{.MemUsage}}' 2>$null
        $unit = @{ B = 1; KiB = 1KB; MiB = 1MB; GiB = 1GB; TiB = 1TB }
        $memoryMismatch = @($stats | ForEach-Object {
                $name, $usage = $_.Split('|')
                if ($memoryByContainer.ContainsKey($name) -and $usage -match '^([\d.]+)\s*([KMGT]?i?B)') {
                    $docker = [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture) * $unit[$Matches[2]]
                    $tolerance = [math]::Max(0.10 * $docker, 8MB)
                    if ([math]::Abs($memoryByContainer[$name] - $docker) -gt $tolerance) {
                        '{0} ({1} vs docker {2})' -f $name, (Format-Bytes $memoryByContainer[$name]), (Format-Bytes $docker)
                    }
                }
            })
        Write-Check 'Memory matches docker stats' ($memoryMismatch.Count -eq 0) `
            $(if ($memoryMismatch.Count -eq 0) { 'within 10% / 8 MiB for every container' } else { $memoryMismatch -join '; ' })
    }
}

# 10. Rules: every recording and alerting rule must evaluate without errors. promtool only
#     checks syntax; a rule can be valid PromQL and still fail at runtime.
$groups = (Invoke-PrometheusApi '/api/v1/rules').groups
$rules = @($groups | ForEach-Object { $_.rules })
$broken = @($rules | Where-Object { $_.health -eq 'err' })
$alerting = @($rules | Where-Object { $_.type -eq 'alerting' })
Write-Check 'Rules evaluate' ($rules.Count -gt 0 -and $broken.Count -eq 0) `
    $(if ($broken.Count -eq 0) { "$($rules.Count) rules ($($alerting.Count) alerting), no errors" } `
      else { "failing: $(($broken | ForEach-Object { $_.name }) -join ', ')" })
$firing = @($alerting | Where-Object { $_.state -eq 'firing' } | ForEach-Object { $_.name })
#     Firing alerts are reported, not failed: they mean the monitoring is working.
Write-Host ('{0} {1,-28} {2}' -f '[INFO]', 'Firing alerts', $(if ($firing) { $firing -join ', ' } else { 'none' })) -ForegroundColor Yellow

# 11. Grafana: reachable and running the pinned version. Data source and dashboard
#     provisioning is checked by Grafana itself at start-up (errors appear in its log).
try {
    $grafana = Invoke-RestMethod -Uri "$GrafanaUrl/api/health" -TimeoutSec 10
    $pinnedGrafana = (Select-String -Path (Join-Path $PSScriptRoot '..\docker-compose.yml') `
            -Pattern '^\s*image:\s*grafana/grafana:(\S+)\s*$' | Select-Object -First 1).Matches[0].Groups[1].Value
    Write-Check 'Grafana' ($grafana.database -eq 'ok' -and $grafana.version -eq $pinnedGrafana) `
        "v$($grafana.version) (expected v$pinnedGrafana), database $($grafana.database)"
}
catch {
    Write-Check 'Grafana' $false "not reachable at ${GrafanaUrl}: $($_.Exception.Message)"
}

# 12. Error handling: a malformed query must return a structured error, not a crash.
#    Prometheus answers a PromQL *parse* error with 400 and errorType "bad_data". (422 is
#    reserved for errors while *executing* a valid query, so it is not expected here.)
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
