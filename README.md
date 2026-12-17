# Hanys

Hanys is a self-hosted developer portfolio and read-only homelab monitoring dashboard built with .NET and Blazor.

> Work in progress. Features and architecture may change as the project develops.

## Stack

- .NET 10 / ASP.NET Core / Blazor
- PostgreSQL and Entity Framework Core
- Prometheus for metrics collection
- Grafana for internal dashboards (provisioned as code)
- SignalR for live dashboard updates
- Docker and Docker Compose (multi-stage images, internal networks)
- GitHub Actions for CI

## Repository layout

```text
hanys/
├── .github/
│   └── workflows/
├── deploy/
│   ├── grafana/
│   ├── prometheus/
│   ├── .env.example
│   ├── web.env.example
│   ├── docker-compose.yml        # app + infrastructure
│   └── docker-compose.prod.yml   # homelab overrides
├── docs/
├── scripts/                  # test coverage helper
├── src/
├── tests/
├── .dockerignore
├── .gitignore
└── README.md
```

The solution is `hanys.slnx`. `src/` contains the Blazor host (`Hanys.Web`), the management agent (`Hanys.Agent`), and the Application, Domain, Infrastructure, and Contracts projects; `tests/` contains unit, integration, architecture, and agent test projects.

## Local infrastructure (Windows 11 + Docker Desktop)

### 1. Configure environment variables

From the `deploy` directory, copy the example file:

```powershell
Copy-Item .env.example .env
```

Edit `deploy/.env` and replace `POSTGRES_PASSWORD` with a unique, strong password. The real `.env` file is ignored by Git.

### 2. Start services

```powershell
cd deploy
docker compose up -d
docker compose ps
```

Current local port mappings:

| Service | Local address |
|---|---|
| PostgreSQL | `localhost:15432` |
| Prometheus | http://localhost:9090 |
| Grafana | http://localhost:3003 |

All of these are bound to `127.0.0.1`, so on a server they're only reachable from the server itself. To open them from another machine, use an SSH tunnel instead of publishing the ports:

```powershell
ssh -L 3003:127.0.0.1:3003 -L 9090:127.0.0.1:9090 <user>@<server-ip>
# then browse http://localhost:3003 (Grafana) and http://localhost:9090 (Prometheus) on your own machine
```

These host ports can be changed in `deploy/docker-compose.yml`. PostgreSQL still listens on port `5432` inside its container; Grafana listens on `3000` inside its container.

### 3. Check Prometheus

Run the verification script from the repository root:

```powershell
./deploy/prometheus/verify.ps1
```

It checks readiness, the running version, retention settings, that every target is up, and that instant queries, range queries and error responses work through the HTTP API. It exits with code 1 if anything fails. You can also browse the targets at http://localhost:9090/targets.

The script reads the expected Prometheus version from the image tag in `docker-compose.yml`. It always requires the `prometheus` and `node` jobs.

**Optional: Windows host metrics.** On a Windows dev machine running [windows_exporter](https://github.com/prometheus-community/windows_exporter) (port 9182), enable the `windows` job from `deploy/`:

```powershell
Copy-Item prometheus/targets/windows.yml.example prometheus/targets/windows.yml
```

Prometheus picks it up within 30 seconds, without a restart. `windows.yml` is gitignored because it's per machine. Without it, the job has no targets, so the Linux homelab never has a target that is always down.

**Configuration** (`deploy/prometheus/prometheus.yml`):

| Setting | Value | Why |
|---|---|---|
| `scrape_interval` | 15s | Smooth dashboards at low storage cost |
| `scrape_timeout` | 10s | A slow target is marked down instead of overlapping the next scrape |
| `prometheus` job | 30s | Prometheus's own metrics change slowly |

Retention is set by command-line flags in `docker-compose.yml`. By default it keeps 30 days, capped at 5 GiB, and whichever limit is hit first wins. You can override both with `PROMETHEUS_RETENTION_TIME` and `PROMETHEUS_RETENTION_SIZE` in `deploy/.env`.

After editing the config, validate it and reload it without a restart (from the repository root):

```powershell
docker compose -f deploy/docker-compose.yml run --rm --no-deps --entrypoint promtool prometheus check config /etc/prometheus/prometheus.yml
docker compose -f deploy/docker-compose.yml kill -s SIGHUP prometheus
```

Changing retention flags requires recreating the container. The data volume is kept.

```powershell
docker compose -f deploy/docker-compose.yml up -d --no-deps prometheus
```

The image is pinned (`prom/prometheus:v3.16.0`). To upgrade, change the tag on purpose and re-run `verify.ps1`.

### Host metrics (Node Exporter)

Node Exporter (`prom/node-exporter:v1.12.1`) reports CPU, memory, disk and uptime for the machine running the Docker engine. It isn't published on a host port; only Prometheus reaches it, over the Compose network. It runs read-only as `nobody` with all Linux capabilities dropped, and gets a read-only view of the host filesystem.

| Environment | What Node Exporter measures |
|---|---|
| Linux homelab | The server itself, with `/` as the primary disk. Set `NODE_EXPORTER_ROOTFS_MOUNT_OPTIONS=ro,rslave` in `deploy/.env`. |
| Docker Desktop (Windows) | The WSL2 VM that runs Docker: its CPUs, its memory and Docker's virtual disk. Windows itself is covered by the optional `windows` job. |

The app reads these **recording rules** (`deploy/prometheus/rules/host.yml`) instead of raw metrics, so the PromQL is defined in one place:

| Series | Meaning |
|---|---|
| `instance:node_cpu_utilisation:ratio` | Share of CPU time not idle over the last minute, averaged over all cores (0–1) |
| `instance:node_memory_used:bytes` / `…_total:bytes` / `…_utilisation:ratio` | Used means total minus `MemAvailable`, so reclaimable cache counts as free |
| `instance:node_disk_primary_used:bytes` / `…_total:bytes` / `…_utilisation:ratio` | `/` on Linux, or Docker Desktop's data disk as a fallback |
| `instance:node_filesystem_utilisation:ratio` | Every real, writable filesystem (ext2–4, xfs, btrfs), one series per mount point. Used by the disk alerts and the dashboard's Filesystems panel. Docker Desktop shows the same disk at several mount points; a normal Linux host doesn't. |
| `instance:node_uptime:seconds` | Time since boot |

The rules have unit tests. Run them from `deploy/` after changing the rules:

```powershell
docker run --rm -v ./prometheus:/work -w /work/tests --entrypoint promtool prom/prometheus:v3.16.0 test rules host.test.yml
```

`verify.ps1` checks each rule returns a plausible value, and checks the CPU count and memory against `docker info`.

Some collectors (for example `zfs`, `mdadm`, `bonding`, `rapl`) report `node_scrape_collector_success 0` when the hardware or kernel feature isn't there. That's expected, especially under Docker Desktop.

### Container metrics (cAdvisor)

cAdvisor (`ghcr.io/google/cadvisor:v0.60.6`) reports CPU, memory, network and health for every Docker container.
- **No host port.** Only Prometheus reaches it, over the Compose network.
- **Not `privileged`.** It runs with `no-new-privileges`.
- **Lean collection.** It collects only Docker containers, every 15 s, and only the `cpu`, `memory`, `network` and `oom_event` metric groups. Per-container disk usage is off because measuring it is expensive.
- **Short labels.** Prometheus renames the Compose labels to `compose_project` and `compose_service`. It drops the cgroup `id` label, which changes on every recreate.

> **Security:** cAdvisor mounts the Docker and containerd sockets to read container names, images and health. `:ro` stops the socket file being replaced, but **not** API calls through it, so either socket is root-equivalent on the host. That's why cAdvisor is never published on a port, and why the public web app must never get these sockets.

The recording rules are in `deploy/prometheus/rules/containers.yml`, with unit tests in `tests/containers.test.yml`. Every series is labelled with `name`, `image`, `compose_project` and `compose_service`.

| Series | Meaning |
|---|---|
| `container:cpu_usage:cores` | Cores in use over the last minute. 1.0 is one full core, the same scale as `docker stats`, where 100% is one core. |
| `container:memory_working_set:bytes` | Usage minus reclaimable file cache. This matches `docker stats` MEM USAGE, and it's what the OOM killer acts on. |
| `container:memory_limit:bytes` | Only for containers that have a memory limit set |
| `container:uptime:seconds` | Time since the container (re)started. A drop means it restarted. |
| `container:health_state:value` | Docker health check: `1` healthy, `0` unhealthy or still starting, `-1` no health check |
| `container:running:bool` | `1` while running, `0` within about 30 s of stopping |
| `container:last_seen_age:seconds` | Seconds since last seen. A stopped container stays visible for 15 minutes, so the dashboard can show "stopped 3 minutes ago". |

`verify.ps1` cross-checks these against Docker itself. It confirms the same set of running containers as `docker ps`, the same health as `docker inspect`, and memory within 10% (or 8 MiB) of `docker stats`.

**Docker Desktop limitation:** out-of-memory kills (`container_oom_events_total`) aren't attributed under Docker Desktop. The kernel reports the OOM against a WSL cgroup path (`/wsl-user/…/docker/<id>`) that doesn't match the path cAdvisor knows the container by (`/docker/<id>`). On a plain Linux Docker host the paths match. That case hasn't been verified yet.

### 4. Grafana (internal dashboards)

Open http://localhost:3003 and sign in. It opens on the **Hanys infrastructure** dashboard. Nothing needs to be set up by hand, because the data source and dashboard are provisioned from files.

| File | Purpose |
|---|---|
| `deploy/grafana/provisioning/datasources/prometheus.yml` | The `Hanys Prometheus` data source (uid `hanys-prometheus`). It reaches `http://prometheus:9090` over the Compose network and is read-only in the UI. |
| `deploy/grafana/provisioning/dashboards/hanys.yml` | Loads every JSON file in `deploy/grafana/dashboards/` into the `Hanys` folder |
| `deploy/grafana/dashboards/infrastructure.json` | The infrastructure dashboard |

**Dashboard rows:**
- **Overview:** targets down, firing alerts, running and unhealthy containers
- **Host:** CPU, memory, disk and uptime gauges, their history, and every filesystem
- **Containers:** a table with state, health, CPU, memory and uptime, plus CPU and memory graphs
- **Alerts:** active alerts

Every panel reads the recording rules, so it shows the same numbers the app will.

The dashboard files are the source of truth, and UI edits can't be saved over them. To change a dashboard, edit it in the UI, export it with **Share → Export → Save to file**, and replace the JSON.

Grafana's database lives in the `grafana_data` volume. `GRAFANA_ADMIN_PASSWORD` in `deploy/.env` sets the admin password only when that database is first created. After that, change it in the UI. Sign-up, anonymous access and phone-home (usage reporting, update checks) are all disabled. Grafana is only bound to `127.0.0.1` and must never be exposed publicly.

> If you added a Prometheus data source by hand before this was provisioned, it still exists alongside `Hanys Prometheus`. You can delete it under **Connections → Data sources**.

### 5. Alerting

Basic alerting rules are in `deploy/prometheus/rules/alerts.yml`, with unit tests in `tests/alerts.test.yml`. Active alerts show at http://localhost:9090/alerts and in the dashboard's Alerts row.

| Alert | Severity | Fires when |
|---|---|---|
| `TargetDown` | critical | A scrape target has been unreachable for 2 minutes |
| `HostHighCpu` / `HostHighMemory` | warning | Above 90% for 10 minutes |
| `DiskSpaceLow` | warning | Any real filesystem (for example `/`, `/boot` or a media disk) above 85% for 15 minutes |
| `DiskSpaceCritical` | critical | Any real filesystem above 95% for 5 minutes |
| `ContainerUnhealthy` | warning | A Docker health check has been failing for 5 minutes |
| `ContainerStopped` | warning | A container in a Compose project stopped more than a minute ago. It keeps firing for an hour, and also fires for deliberate stops. |
| `ContainerRestarting` | warning | Three or more (re)starts in 15 minutes |
| `ContainerMemoryNearLimit` | warning | Above 90% of the container's memory limit for 5 minutes |

No Alertmanager is configured yet, so alerts are visible but not sent anywhere. Adding notifications (email or chat) means adding Alertmanager and an `alerting:` section to `prometheus.yml`.

`verify.ps1` checks that every recording and alerting rule evaluates without errors. It lists firing alerts for information, without failing.

## Running the app in containers

`src/Hanys.Web/Dockerfile` and `src/Hanys.Agent/Dockerfile` are multi-stage builds. The first stage restores packages from the project files alone, so that layer stays cached until a `.csproj` changes. The second stage publishes in Release. The final image holds only the published app and the ASP.NET runtime (Alpine, about 225 MB for the web app), and runs as the unprivileged `app` user on port 8080. Build from the repository root, because the build needs the other projects:

```powershell
docker build -f src/Hanys.Web/Dockerfile -t hanys-web:local .
```

In `deploy/docker-compose.yml` the app services sit in Compose profiles, so a plain `docker compose up -d` still starts only the infrastructure for `dotnet run`:

| Profile | Services |
|---|---|
| *(none)* | PostgreSQL, Prometheus, Node Exporter, cAdvisor, Grafana |
| `app` | `web` (Hanys.Web), on `127.0.0.1:${HANYS_WEB_PORT}` (default 8081) |
| `management` | `agent` (Hanys.Agent) and `docker-socket-proxy`. See [`docs/management-agent.md`](docs/management-agent.md). |

To run everything in containers, set `COMPOSE_PROFILES=app` (or `app,management`) in `deploy/.env`, then:

```powershell
cd deploy
docker compose up -d --build
docker compose ps   # every service should become "healthy"
```

The web app applies pending migrations on start-up (`HANYS_APPLY_MIGRATIONS`). Inside the stack it reaches PostgreSQL, Prometheus and Grafana by their Compose names; `docker-compose.yml` sets those addresses, so `appsettings.json` keeps the `127.0.0.1` addresses for `dotnet run`. Plain `http://localhost:8081` serves the site, but forms (the admin area) need HTTPS because the antiforgery cookie is `Secure`-only. In production HTTPS comes from the tunnel in front of the app.

> **The PostgreSQL password is fixed when the volume is created.** Changing `POSTGRES_PASSWORD` in `.env` later doesn't change it in the database. The app container builds its connection string from `.env`, so `.env` must still hold the password the volume was created with.

### Environments

| Setting | Development (Docker Desktop) | Production (homelab) |
|---|---|---|
| Compose files | `docker-compose.yml` | `+ docker-compose.prod.yml` (via `COMPOSE_FILE` in `.env`) |
| `ASPNETCORE_ENVIRONMENT` | `HANYS_ENVIRONMENT` in `.env` | always `Production` |
| Logs | unlimited | rotated, 3 x 10 MB per container |
| Memory | unlimited | a ceiling per container |
| Node Exporter mount | `ro` | `ro,rslave` (sees disks mounted later) |

Secrets and per-machine values live in `deploy/.env` (from `.env.example`). `deploy/web.env` (from `web.env.example`) holds optional app settings that can't be left empty in the Compose file, such as the admin allowlist. Both files are ignored by Git. Run `docker compose config` to see the merged result.

### Volumes

| Volume | Holds |
|---|---|
| `postgres_data` | The database |
| `prometheus_data` | Metrics (30 days / 5 GiB by default) |
| `grafana_data` | Grafana's own database |
| `web_keys` | ASP.NET data protection keys. Without it, every rebuild would sign everyone out. The keys are stored unencrypted, so the volume must stay private. |

### Networks

Each service joins only the networks it needs. Every network except `edge` and `ops` is `internal`: no route out of the host and no published ports.

| Network | Members | Why |
|---|---|---|
| `edge` | web | The published app port, and outbound calls to GitHub |
| `ops` | postgres, prometheus, grafana | Their `127.0.0.1` ports for local tools and SSH tunnels |
| `data` | web, postgres | The database |
| `monitoring` | web, prometheus, grafana | Metric queries and health checks |
| `scrape` | prometheus, node-exporter, cadvisor | Scraping. cAdvisor mounts the Docker socket, so the web app is kept off this network. |
| `agent` | web, agent | Signed management requests |
| `docker-api` | agent, docker-socket-proxy | The filtered Docker API. The web app can't reach it. |

### Health checks

Every service has a Docker health check. The web image checks `/health/live`, not `/health/ready`, so "unhealthy" means the process itself isn't answering. A database outage shows in `/health/ready` and on the status page instead. The agent checks `/healthz`, and the socket proxy checks Docker's `/_ping`. `web` waits for PostgreSQL to be healthy, and `agent` waits for the proxy.

## Useful Docker commands

Run these from `deploy/`:

```powershell
docker compose up -d
docker compose ps
docker compose logs -f
docker compose restart
docker compose stop
docker compose start
docker compose down
```

**Warning:** `docker compose down -v` removes named volumes and deletes the persisted local database and monitoring data. Do not use it unless you intend to reset that data.

## .NET development

From the repository root:

```powershell
dotnet restore
dotnet build .\hanys.slnx
dotnet test .\hanys.slnx
```

Integration tests start PostgreSQL and Prometheus containers, so Docker must be running. Test layout, architecture rules, code analysis, formatting and coverage (`./scripts/test-coverage.ps1`) are described in [`docs/testing.md`](docs/testing.md).

The Blazor portfolio is available at `/`, with About, Skills, Projects, Blog, Contact, Homelab (`/dashboard`), Topology, and API (`/developers`) pages, plus an admin area under `/admin`. Its responsive navigation includes a dark/light theme toggle that follows the system preference by default and remembers the selection in browser storage. There is no contact form yet.

The ASP.NET Core host loads `appsettings.json`, the environment-specific `appsettings.{Environment}.json`, environment variables, and command-line arguments using the standard .NET configuration providers. Environment variables use double underscores for nested settings, for example `Logging__LogLevel__Default=Debug`. Do not put secrets in committed settings files.

The host writes structured JSON logs to the console. Liveness and readiness checks are available at `/health/live` and `/health/ready`. Readiness also checks the database and the monitoring poller. Monitoring reports `Degraded`, never `Unhealthy`, when Prometheus is down, so the portfolio stays in service (HTTP 200). Each check includes a `description` explaining its state.

Framework logging is turned down in `appsettings.json`. `System.Net.Http.HttpClient` is set to `Warning`, because otherwise it logs every request. `Polly` is set to `Critical`, because otherwise it logs every retry. Monitoring outages are reported once by the poller instead.

## Database (PostgreSQL + EF Core)

The app uses EF Core with Npgsql. The `ApplicationDbContext`, entity configurations and migrations are in `src/Hanys.Infrastructure/Persistence/`. Tables and columns use `snake_case`.

### Connection string

The app reads `ConnectionStrings:Hanys` and refuses to start if it is missing. Never put it in a committed settings file.

Locally, with the Docker Compose Postgres running, store it in user secrets. Use the values from `deploy/.env`:

```powershell
dotnet user-secrets set "ConnectionStrings:Hanys" "Host=localhost;Port=15432;Database=hanys;Username=hanys;Password=<POSTGRES_PASSWORD>" --project src/Hanys.Web
```

In containers, set the `ConnectionStrings__Hanys` environment variable instead.

Other settings live under `Database` in `appsettings.json`: `ApplyMigrationsOnStartup`, `CommandTimeoutSeconds` and `MaxRetryCount`. Transient connection failures are retried.

### Migrations

`Database:ApplyMigrationsOnStartup` is `true` in Development, so `dotnet run` brings the schema up to date. It is `false` by default everywhere else.

The EF Core CLI is pinned as a local tool:

```powershell
dotnet tool restore

# Add a migration after changing entities or configurations
dotnet ef migrations add <Name> --project src/Hanys.Infrastructure --startup-project src/Hanys.Infrastructure --output-dir Persistence/Migrations

# Apply migrations manually (reads the ConnectionStrings__Hanys environment variable)
$env:ConnectionStrings__Hanys = "Host=localhost;Port=15432;Database=hanys;Username=hanys;Password=<POSTGRES_PASSWORD>"
dotnet ef database update --project src/Hanys.Infrastructure --startup-project src/Hanys.Infrastructure
```

`/health/ready` includes a `database` check. It returns `503` when PostgreSQL is unreachable.

### Domain model

- `Project`: a portfolio entry, with a unique slug and an ordering for display.
- `ServiceNode`: a node in the homelab topology. Nodes form a tree. The repositories load the full ancestor chain, so the domain can reject cycles; it refuses a move it cannot verify. You can't delete a node that still has children.
- `BlogPost`: a Markdown post with a free-form category (`Programming`, `Cooking`...). It's a draft until published, and pinned posts are listed first. Write and manage posts at `/admin/blog`; readers see `/blog`, filterable by category (`/blog?category=cooking`). Raw HTML in posts is shown as text, and only http, https, mailto and relative links are kept.
- `ServerMetric`: an immutable snapshot of CPU, memory, disk and uptime for one node. It's deleted together with its node.

Entities are created through factory methods and changed through methods that enforce their rules. Invalid input throws `DomainValidationException`. The value objects are `Slug`, `Percentage` and `ResourceUsage`. Database check constraints back up the metric rules.

Repository interfaces live in `Hanys.Application/Interfaces/Persistence`, and the EF Core implementations are in `Hanys.Infrastructure/Persistence/Repositories`. Call `IUnitOfWork.SaveChangesAsync` to commit changes.

### Application services

The presentation layer, meaning the API endpoints and the Blazor pages, talks to these services only. It never touches repositories or entities directly.

| Service | Purpose |
|---|---|
| `IProjectService` | Lists, gets, creates, updates and deletes portfolio projects |
| `IServiceStatusQueries` | Status overview with counts and an overall rollup, plus a single node by slug |
| `IMetricQueries` | Latest snapshot and history for a node. History defaults to the last hour and is capped at 24 hours. |

The request and response DTOs are plain records in `Hanys.Contracts`. Public responses identify homelab nodes by slug and never expose internal ids.

Services return `Result` / `Result<T>` instead of throwing for expected outcomes. Each `Error` has a stable `Code` and an `ErrorType`, which the API layer can map to HTTP status codes:

| `ErrorType` | HTTP status |
|---|---|
| `Validation` | 400 |
| `NotFound` | 404 |
| `Conflict` | 409 |
| `Unavailable` | 503 (a dependency such as Prometheus is down) |

Validation reports every bad field at once, keyed by camelCase request property. The rules are the domain's own, such as `Slug.Create` and the entities' length constants, so each rule is defined in one place.

### Monitoring integration (Prometheus client)

The app reads infrastructure metrics only through `IMonitoringService` (in `Hanys.Application/Interfaces/Monitoring`). The implementation in `Hanys.Infrastructure/Monitoring` queries Prometheus's HTTP API, so the app never touches the host, Docker or the Docker socket.

| Method | Returns |
|---|---|
| `GetHostMetricsAsync` | Per host: CPU (`Percentage`), memory and primary disk (`ResourceUsage`), uptime |
| `GetContainerMetricsAsync` | Per container: running or stopped, health, CPU in cores, memory working set and limit, uptime, last seen. Stopped containers stay listed for 15 minutes. |

**How it works**
- **One query per call.** Each method runs a single instant query that selects every recording rule by name (`{__name__=~"instance:node_(…)"}`), so all values in a snapshot come from the same evaluation. Repeat calls answer in about 5 ms.
- **Normalization.** Raw doubles become domain types. Rate noise such as a CPU ratio of `1.0000000002` is clamped, `NaN` and infinity become `null`, and used is never reported above total. Values not reported yet stay `null`, not `0`; CPU, for example, needs about a minute after start-up.
- **Failures.** If Prometheus is down or returns an error, the result is an `Unavailable` error (`monitoring.unavailable`) with a generic message. The cause is only logged, so internal addresses never reach a public caller. "No data yet" is an empty list, not an error.

**HTTP client and resilience** (`AddInfrastructure`): a typed `HttpClient` from `IHttpClientFactory`, with the standard resilience pipeline:

| Layer | Setting | Why |
|---|---|---|
| Total timeout | 6 s | Keeps the worst case inside the 15 s poll interval |
| Retry | 2 retries, 500 ms jittered back-off | Rides out a Prometheus restart. Only transient errors (connection, timeout, 5xx, 429) are retried; a `400 bad_data` is not. |
| Circuit breaker | Opens for 15 s once 50% of attempts fail, but only after two calls' worth of attempts (6 with the default retries) | Fails fast instead of hammering a struggling Prometheus. Because it waits for two calls' worth, one call's own retries can't trip it. |
| Attempt timeout | 2 s | Rule queries take milliseconds. It also caps slow connection failures; a refused connect takes about 4 s on Windows. |

Settings live under `Monitoring:Prometheus` and are validated at start-up. Use `BaseUrl` `http://127.0.0.1:9090` when the app runs on the host, or `http://prometheus:9090` inside the Compose network. Use `127.0.0.1` rather than `localhost`: Docker publishes the port on IPv4 only, and on Windows the IPv6 attempt costs about 2 s per connection.

Tests in `tests/Hanys.IntegrationTests/Monitoring` run through the real `AddInfrastructure()` wiring and resilience pipeline. Only the network is replaced, by responses recorded from the dev stack. They cover:
- Parsing and normalization edge cases.
- Retries: 429 and 5xx are retried, 400, 404 and 422 are not, and retries stop after the configured count.
- Unusable `200` responses: HTML from a proxy, an error body, the wrong result type, malformed samples, an empty body.
- Timeouts: slow-but-successful answers, and a hung attempt that's timed out and retried.
- The circuit breaker: it opens, recovers, and re-opens when the trial call fails.
- Cancellation, and settings validation.

### Background monitoring

`MonitoringBackgroundService` polls `IMonitoringService` at start-up and then every `Monitoring:Polling:Interval` (15 s by default, matching the Prometheus scrape interval).
- **Latest snapshot.** Each successful poll is published to `MonitoringState`, a singleton. Dashboards and health checks read it without waiting on Prometheus.
- **Stored history.** Every `PersistInterval` (1 minute by default), one host snapshot is stored in `server_metrics`, where `IMetricQueries.GetHistoryAsync` reads it back. The first time a host reports, it's registered as a service node.

| State | Meaning |
|---|---|
| `Starting` | No poll has finished yet |
| `Healthy` | The last poll succeeded, within `StaleAfter` (1 minute) |
| `Degraded` | The last poll failed, but the last good snapshot is still within `StaleAfter` |
| `Unavailable` | No successful poll within `StaleAfter`, whether polls are failing or just not finishing. Any data shown is out of date. |

Health is judged by how old the last success is, not only by recorded failures. A poll that is slow to fail can't keep reporting `Healthy` while the data ages.

**Fallback for readers.** Dashboards, SignalR and the API read through `ILiveMonitoringQueries.GetCurrent()`, which answers instantly from the cached snapshot and never calls Prometheus:

| Situation | Readers get |
|---|---|
| Prometheus answering | Fresh data, `IsStale = false` |
| Prometheus down, data younger than `MaxFallbackAge` (15 minutes) | The last good data, `IsStale = true`, with `DataAge`, so the UI can say "last updated 3 minutes ago" |
| Down for longer, or no data yet | An `Unavailable` error (`monitoring.unavailable` / `monitoring.starting`). A container list from an hour ago would mislead more than no list. |

After Prometheus comes back, the first successful poll can take up to `MaxBackoff` plus the circuit breaker's 15 s break: about 2¼ minutes with the defaults.

**When Prometheus is unavailable:**
- The last good snapshot is kept, so a dashboard can show "last updated 3 minutes ago" instead of nothing.
- Polling backs off: 15 s, 30 s, 60 s, then every 2 minutes (`MaxBackoff`). It returns to normal on the first success.
- The outage is logged **once** when it starts and once when it recovers. A night-long outage doesn't fill the logs.

**Errors and shutdown:**
- If storing history fails (for example the database is down), the error is logged and `/health/ready` flags it. Live monitoring carries on. CPU is missing for about a minute after Prometheus starts, so incomplete snapshots aren't stored.
- An unexpected exception in a poll is logged and counted as a failure, and polling continues.
- Shutdown cancels any poll in flight and returns within milliseconds.

Settings live under `Monitoring:Polling` (`Enabled`, `Interval`, `MaxBackoff`, `StaleAfter`, `MaxFallbackAge`, `PersistMetrics`, `PersistInterval`) and are validated at start-up.

### Live updates (SignalR)

Dashboards receive metrics live from the hub at `/hubs/monitoring` (`MonitoringHubContract.Path`), as a single event, `MonitoringUpdated`, carrying a `MonitoringUpdate` from `Hanys.Contracts.Realtime`.

| When | What's sent |
|---|---|
| A client connects (or reconnects) | The current state, immediately, so nobody waits for the next poll |
| A poll finishes | New data, to every connected client. With the defaults that's every 15 s. |
| The status changes between polls | For example, data turning stale while a poll is stuck. Checked every `Monitoring:Public:StatusCheckInterval` (5 s). |

Nothing is sent when nothing changed, or when no client is connected. The broadcaster wakes when `MonitoringState` changes rather than polling Prometheus itself, so the number of clients never affects the load on Prometheus.

**Public by design, so the data is sanitized.** Everything sent goes through `IPublicMonitoringFeed`:
- **Containers:** only those named in `Monitoring:Public:Containers` are included. Everything else on the server stays private, because a container's name says what software runs there. An empty list shows none.
- **Never sent:** image names and versions, Compose project names, error details, internal addresses.
- **No data:** `Status` says `Starting` or `Unavailable`, with empty lists.

**Connections:**
- **Read-only.** The hub has no client-callable methods; calling one returns "Method does not exist". Inbound messages are capped at 4 KB.
- **Keep-alive.** The server pings every 15 s and drops a client that's been silent for 30 s.
- **Disconnects.** Closed or dropped connections are removed by SignalR and logged at debug level, since browsers disconnect all the time. These settings apply to this hub only; Blazor's own circuit hub keeps its defaults.

Not done yet: per-client connection limits and rate limiting (Phase 8), and authentication. This hub is public by design.

### Live dashboard (Blazor)

The **Homelab** page (`/dashboard`) shows live host metrics (CPU, memory, disk, uptime), the published containers with their health, and a history chart for the last 1, 6 or 24 hours.

**How data reaches it.** The app runs as Blazor Interactive Server, so the page's component runs on the server. It subscribes in-process to `ILiveMonitoringUpdates` and receives exactly the same sanitized `MonitoringUpdate`s, at the same moments, that the broadcaster sends to `/hubs/monitoring` clients. Changes reach the browser over Blazor's own SignalR circuit. There's no second, loop-back connection to the app's own hub, which would double the connections per viewer and need an internal URL behind Cloudflare. The hub remains for external and JavaScript clients.

| State | What the page shows |
|---|---|
| Prerendered (first paint) | Real values straight away, a **Connecting…** badge, and "Loading history…" |
| Live | **Live** badge. "Updated N s ago" keeps counting between updates (re-rendered every 5 s). |
| No data yet | "Collecting the first metrics…" with a spinner |
| Prometheus down, recent data | An amber **Delayed** badge and a banner: "Showing the last known values from 3 min ago" |
| No usable data | An error card (`role="alert"`). The rest of the site is unaffected. |
| Browser lost its connection | **Reconnecting…**, then **Offline**. Set in the browser by `wwwroot/connection-status.js` from Blazor's reconnect events, because the server can't update a page it's no longer connected to. |

**History chart:**
- It reads stored snapshots from PostgreSQL through `IMetricQueries`. It loads only once the page is interactive (no query during prerendering) and refreshes every minute.
- Each load gets its own DI scope: in Blazor Server a scoped `DbContext` would otherwise live as long as the browser tab.
- If the range changes during a load, the older result is discarded.
- A day of 1-minute points is averaged down to 240.
- It's plain SVG with HTML axis labels (readable on phones), with no chart library.
- If the database is down, the chart shows an error and the live values keep working.

Formatting always uses the invariant culture, so a server with a Dutch locale still shows `42.5%`.

Tests are bUnit component tests in `tests/Hanys.IntegrationTests/Components`. They cover loading, error and stale states, live re-rendering, unsubscribing when the page is left, container health, and the chart's ranges, refresh, failures, stale-result handling and downsampling.

### Service health checks

Besides host and container metrics, Hanys health-checks individual services and keeps their status history.

**Definitions** live in configuration under `Monitoring:ServiceChecks:Services`. Configuration is the source of truth: definitions are synced into `service_nodes` at start-up, and again every `SyncInterval` (5 min). The sync re-runs every 30 s while a service's parent hasn't been registered yet. The parent is usually the host, which the metrics poller registers shortly after start-up.

```json
{ "Slug": "grafana", "Name": "Grafana", "Parent": "docker-host", "Public": true,
  "Type": "Http", "Url": "http://grafana:3000/api/health",
  "Interval": "00:00:30", "Timeout": "00:00:05", "FailureThreshold": 2 }
```

| Setting | Default | Meaning |
|---|---|---|
| `Type` | `Http` | `Http` (GET `Url`) or `Tcp` (connect to `Host`:`Port`, e.g. PostgreSQL) |
| `Public` | `false` | Shown on the public site. Off by default, because a service's name says what software runs there. |
| `Interval` / `Timeout` | 30 s / 5 s | Per service. Each service has its own loop and timeout, so a hanging service never delays another. |
| `SlowAfter` | 2 s or half the timeout | A slower successful answer means **Degraded** |
| `FailureThreshold` | 2 | Failed checks in a row before **Unavailable**, so one dropped check doesn't flap the status |
| `ExpectedStatusCodes` | any code below 400 | HTTP codes that count as up. Redirects aren't followed: a login redirect already proves the service answers. |
| `Headers`, `AllowInvalidCertificate` | none, `false` | Per-service request headers, and self-signed TLS for internal services you control |

Each service gets its own named `HttpClient` (`service-check:{slug}`), configured from its definition: timeout, connect timeout, headers, no redirects, no cookies, and its own connection pool. Health checks don't retry; a check reports what it sees.

**Status history** stores *transitions* (`service_status_changes`), not every check, each with a short reason code (`ok`, `slow`, `timeout`, `connection_failed`, `http_503`, `dns_error`, `tls_error`). Raw error text is never stored, since it can contain internal hostnames.

**Availability** is computed from those transitions, weighted by time. Healthy and Degraded count as up (the service answered). Unavailable is down. Unknown time (before monitoring started) is excluded rather than counted as down. `IServiceStatusQueries.GetHistoryAsync` returns the transitions and the availability for a window: 24 h by default, at most 30 days.

**Visibility.** `IServiceStatusQueries` only ever returns public nodes. A private node is indistinguishable from one that doesn't exist, its status doesn't affect the public overall status, and it's never named as a public node's parent.

**Failures stay contained:**
- If a check fails, only that service's status changes.
- If storing a status fails (database down), it's retried on that service's next check while live status keeps working.
- An unexpected exception in one service's loop is logged, and that service keeps being checked.

On the homelab, point the URLs at the Compose service names, for example `Monitoring__ServiceChecks__Services__0__Url=http://prometheus:9090/-/ready`.

### Topology (`/topology`)

The **Topology** page shows what runs where (hosts above the services on them), what depends on what (dashed arrows), and each node's live health.
- **Selection.** Select a node, by click or by keyboard (Tab, then Enter or Space), to see its details. The selection is kept in the URL (`/topology?node=grafana`), so it can be shared.
- **Narrow screens.** On phones the diagram is replaced by an indented list with the same nodes, statuses, dependencies and selection. A sideways-scrolling diagram would hide most of the nodes.

| Node | Status comes from | Details |
|---|---|---|
| Service | Its live health check (or its stored status until the first check since start-up) | Runs on, depends on and used by; last check, response time and result; 24-hour availability and recent status changes |
| Host | Its metrics: **Healthy** while fresh metrics arrive, **Degraded** when they're stale, **Unavailable** when they've stopped | What runs on it; CPU, memory, disk and uptime |

**Dependencies** are configured per service: `"DependsOn": ["prometheus"]` under `Monitoring:ServiceChecks:Services`. An arrow is only drawn when both ends are public.

**How it stays live and cheap:**
- `TopologyState` reads the node structure from the database every minute.
- Status and details come from memory: `ServiceHealthTracker` and `MonitoringState`. Any number of viewers costs no database queries.
- `TopologyBroadcaster` wakes the moment a health check or metrics poll finishes, and pushes the new topology to open pages in-process, only when something visible changed. In tests, a status change reaches subscribers within milliseconds.
- History (24-hour availability) is only loaded for the selected node, in a fresh DI scope.

**Visibility** follows the same rules as everywhere else: only public nodes, private parents never named, and dependencies only between public nodes. The rules live in `TopologyBuilder`, a pure function covered by unit tests.

**Rendering:**
- The diagram is SVG with a deterministic tidy-tree layout (`TopologyLayout`). It's guarded against cycles in bad data.
- It's drawn at real size, scaling down only to fit its column.
- Nodes are focusable buttons with descriptive labels, for example "Grafana, service, healthy".

### Metric retention

A background service deletes raw metrics older than `MetricRetention:RawRetention`, 30 days by default. It runs at startup and then every `PurgeInterval` (6 hours by default), deleting in batches of `BatchSize` rows so it never holds long locks. A BRIN index on `recorded_at_utc` keeps the age lookup cheap. Set `MetricRetention:Enabled` to `false` to turn the purge off.

### Public API (`/api/v1`)

A read-only REST API. The full guide, with error codes, limits and examples, is in [`docs/api/README.md`](docs/api/README.md).

- **Interactive reference:** `/api/docs` (Scalar).
- **OpenAPI 3.1:** `/api/openapi/v1.json`, also committed as [`docs/api/openapi-v1.json`](docs/api/openapi-v1.json). A test fails when the API changes and that file doesn't; run the tests with `HANYS_UPDATE_OPENAPI=1` to update it.
- **On the site:** the **API** page (`/developers`) sends live example requests and shows curl, JavaScript, C# and PowerShell samples.
- **Example requests:** [`src/Hanys.Web/Hanys.Web.http`](src/Hanys.Web/Hanys.Web.http) covers every endpoint and every error. It runs in Visual Studio, Rider or VS Code (REST Client).

| Endpoint | Returns |
|---|---|
| `GET /api/v1/status` | Overall status plus monitoring, services and GitHub sync summaries. Built from memory, so it's cheap to poll. |
| `GET /api/v1/metrics` | Current host and container metrics, sanitized like the live dashboard. |
| `GET /api/v1/services`, `/services/{slug}`, `/services/{slug}/history?from=&to=` | Public nodes only. History covers 24 hours by default, 30 days at most. |
| `GET /api/v1/projects`, `/projects/{slug}`, `/repositories` | Featured projects and the synced GitHub repositories. |
| `GET /api/v1/resume` | The résumé from `src/Hanys.Web/resume.json`, re-read when the file changes. Returns 404 when `Name` is empty. |

**Contract:**
- **Success:** `{ "data": …, "meta": { "apiVersion", "generatedAtUtc", "count" } }`. `count` is only on lists.
- **Failure:** RFC 9457 problem details (`application/problem+json`) with a stable `code` (for example `project.not_found`, `validation_failed` or `route_not_found`) and a `traceId`. Validation errors list `errors` by field. Unknown routes, unknown versions (`api_version_unsupported`), wrong methods (405) and unhandled exceptions get the same shape. Paths outside `/api` keep the HTML not-found page.

**Versioning:** the version is in the URL. Every API response carries an `api-supported-versions` header. A breaking change goes in a new version that is mapped and documented next to `v1`; adding fields isn't breaking.

**Security:**
- **Rate limit:** each client gets 60 requests a minute (sliding window), counted over everything under `/api`, including unknown paths. Over the limit, the API answers `429` `rate_limited` with `Retry-After`. Tune or turn it off under `Api:RateLimiting`.
- **Client address:** forwarded headers are ignored unless the request comes from a proxy listed under `ReverseProxy:KnownProxies` or `KnownNetworks`, so the limit can't be dodged with a fake `X-Forwarded-For`. Behind Cloudflare Tunnel, set `ClientIpHeader` to `CF-Connecting-IP` and list cloudflared's address or Docker network. Otherwise every visitor shares one limit.
- **Read-only:** anything but `GET` under `/api` gets `405` before routing. A test checks that every API route is GET-only.
- **Parameters:** each endpoint accepts only the query parameters it declares, each once and at most 64 characters. Slugs must be valid slugs. Any violation is a `400` `validation_failed` that lists every problem by field.
- **No leaks:** there's no `Server` header, and API responses are `no-store` and `nosniff`. Unexpected errors are a generic 500 in every environment. The OpenAPI document names no server URL. A test scans the responses for addresses, ports, image tags and exception text.
- **Usage log:** one line per request, `API GET /api/v1/services/{slug} answered 200 in 4.2 ms for 203.0.113.0`. It logs the route template rather than the filled-in path, never the query string, and only the client's /24 (IPv4) or /48 (IPv6) network.

### Tests

`tests/Hanys.IntegrationTests` starts a throwaway `postgres:17-alpine` container with Testcontainers, so Docker must be running. The tests apply the migrations and check relationships, constraints and the readiness endpoint.

## Security notes

- Never commit `.env`, passwords, API tokens, certificates, private keys, or production connection strings.
- Keep local infrastructure ports bound to `127.0.0.1` unless you intentionally need network access.
- Do not expose the Docker socket to the public web application.
- Treat public monitoring data as untrusted and expose only sanitized, read-only information.
- Before deploying publicly, review firewall rules, authentication, secrets handling, and reverse-proxy configuration.

## Project status

In active development. The portfolio, live homelab dashboard, topology view, public API and admin area work; see the project issues or Kanban board for planned work.
