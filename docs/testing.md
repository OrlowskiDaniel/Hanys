# Testing and code quality

## Test projects

| Project | What it tests | Needs |
| --- | --- | --- |
| `tests/Hanys.UnitTests` | Domain entities, value objects and validation; Application services, monitoring and GitHub sync logic, error/result types. Fakes only. | Nothing |
| `tests/Hanys.IntegrationTests` | PostgreSQL repositories and EF Core migrations, the HTTP API, authentication, SignalR, Blazor components (bUnit), Prometheus and GitHub clients, error handling, query plans. | Docker |
| `tests/Hanys.Agent.Tests` | The management agent: request signing, allowlist, Docker failures. | Nothing |
| `tests/Hanys.ArchitectureTests` | Project dependency rules and design conventions (NetArchTest). | Nothing |

Shared settings for every test project (target framework, xUnit, coverlet, `xunit.runner.json`)
are in `tests/Directory.Build.props`.

## Running

```powershell
dotnet test hanys.slnx                                   # everything (Docker must be running)
dotnet test tests/Hanys.UnitTests                        # fast, no Docker
dotnet test hanys.slnx --filter "FullyQualifiedName~Migration"
./scripts/test-coverage.ps1                              # all tests + HTML coverage report in artifacts/coverage
```

### Containers (Testcontainers)

- **PostgreSQL** (`postgres:17-alpine`): one container per test run, shared by the `PostgreSQL`
  collection (`PostgresFixture`). Tests that change the schema (migrations, query plans) create a
  database of their own in it and drop it afterwards.
- **Prometheus**: the version pinned in `deploy/docker-compose.yml`, started with the repository's
  own `prometheus.yml`, recording rules and promtool rule tests (`PrometheusFixture`).

## Architecture rules

`Hanys.ArchitectureTests` fails when:

- a project references a project outside the allowed graph
  (Domain → nothing; Contracts → nothing; Application → Domain, Contracts;
  Infrastructure → Domain, Application; Web → Application, Infrastructure, Contracts;
  Agent → Contracts);
- Domain or Contracts use anything beyond the base class library, or Application uses EF Core,
  ASP.NET Core or HttpClient;
- Blazor components, API endpoints or SignalR code use EF Core directly;
- a domain entity has a public setter or public constructor, a value object or contract is mutable;
- a repository port isn't in `Application.Interfaces.Persistence`, or its implementation is public;
- a hosted service lives outside `Infrastructure.BackgroundJobs` or `Web.Realtime`.

## Code analysis and formatting

- `Directory.Build.props` enables the .NET analyzers at `latest-recommended` and code-style
  enforcement at build time. In CI (`CI=true`) warnings are errors.
- `.editorconfig` holds the formatting rules and the few analyzer exceptions, each with its reason.
  Migrations are treated as generated code.
- Check locally: `dotnet format hanys.slnx --verify-no-changes`. Fix: `dotnet format hanys.slnx`.

## Coverage

`coverage.runsettings` configures coverlet: product assemblies only, migrations and generated code
excluded. CI publishes a summary on the run page and uploads the HTML report and `.trx` files as
an artifact. `./scripts/test-coverage.ps1 -MinimumLineCoverage 85` fails below a threshold.

## Performance review

Hot paths and what guards them:

| Path | Why it's cheap | Guarded by |
| --- | --- | --- |
| Live dashboard, topology, public status | Served from memory (`MonitoringState`, `TopologyState`); any number of viewers costs no database queries. | `MonitoringHubTests`, `TopologyBroadcasterTests` |
| Repository list | `HybridCache` with stampede protection; GitHub calls use ETags. | `GitHubServiceTests`, `RepositoriesTests` |
| Latest metric, metric history | Index `(service_node_id, recorded_at_utc)`; history capped at 24 h (~5,800 rows). | `QueryPlanTests` (EXPLAIN on ~120k rows) |
| Status history | Index `(service_node_id, changed_at_utc DESC)`. | `QueryPlanTests` |
| Metric retention | Deletes in batches of 5,000 every 6 hours, without a full table scan. | `QueryPlanTests` |
| Logging | Source-generated `[LoggerMessage]` on every per-request and per-poll path. Plain `Log*` calls remain only at start-up and in the hourly retention job (CA1848 is a suggestion for that reason). | Analyzer |

Possible next steps, not needed at the current scale: downsample metric history server-side for
24-hour charts (the chart has far fewer pixels than 5,800 points), and add response compression
for `/api/v1/metrics/*/history`.
