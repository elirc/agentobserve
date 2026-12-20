# Pulse

A self-hosted observability workbench and incident investigation course. Follow a synthetic request across logs, metric exemplars, spans and deployments, then test an alert and manage the resulting incident. The console is React and TypeScript. The API, OTLP intake, alert evaluator and fault demo use C# and .NET 10.

[Open local Pulse](http://127.0.0.1:5080/) · [Incident labs](http://127.0.0.1:5080/#page=Incident%20labs) · [Start week one](http://127.0.0.1:5080/#page=Incident%20labs&query=week-1) · [Curriculum](Labs/Curriculum.md) · [Engineering case study](docs/case-study.md)

## Start locally

**Windows x64 package.** Extract `Pulse-Windows-x64.zip` to a writable folder. With the ASP.NET Core 10 x64 runtime or .NET 10 SDK installed, launch `Start Pulse.cmd` and open [Pulse](http://127.0.0.1:5080/). Keep the terminal open while using Pulse. The package includes the console and coursework. Your first launch creates a separate `.pulse` workspace. Stop it with Ctrl+C before using the same port for another build.

**Build from source.** Use .NET SDK 10 and Node 22.16 or later. On Windows, run from the repository root.

```powershell
.\start.ps1
```

The script installs missing web dependencies, builds the console into `Server/wwwroot`, builds the API and runs it in the foreground. Once built, `.\start.ps1 -SkipBuild` starts the existing build. Stop with Ctrl+C. A second instance needs a different port **and** a separate data directory. The default server binds to loopback port 5080.

Equivalent commands on a fresh checkout follow.

```sh
npm --prefix web ci
npm --prefix web run build
dotnet run --project Server
```

For console development, run the API and `npm --prefix web run dev` separately. The Vite server proxies API requests. All fonts and icons are bundled locally. The default workspace uses embedded SQLite and a local control snapshot in `Server/.pulse`. The demo backfills two hours and adds traffic once a minute. Start a fresh empty profile with `.\start.ps1 -Empty` or set `PULSE_SEED=0` and use an empty `PULSE_DATA` directory. Disabling the seed preserves previously stored data.

The [distributed profile](Infra/README.md) uses the OpenTelemetry Collector, Kafka, ClickHouse, PostgreSQL and Redis. [Docker Compose](Infra/compose.yaml) builds and runs the full stack on a Linux/amd64 container engine. [Kubernetes](Infra/deploy/kustomization.yaml) and [Terraform](Infra/terraform/main.tf) deploy the API and Collector into an existing cluster with external data services. Read the [deployment validation record](Infra/docs/validation.md) before using this profile.

## Your first on-call shift

1. On **Overview**, inspect the error rate and p95 trend. Click a degraded service and look for a deployment marker. Note one observation that would contradict a release regression.
2. Open **Traces**, select a trace link, then inspect the waterfall. Follow the trace to **Logs** and **Metrics**. Explain how the span durations relate to wall time.
3. Use **Metrics** to choose a signal, name, aggregation and service. Save a panel under a new dashboard name. Use **Alerts** to define a threshold or select an existing objective for a two-window burn-rate alert. Choose the in-app Inbox route for practice.
4. Open **Incidents**, assign an owner and write the recovery criterion. Inspect the remaining error budget under **SLOs**.
5. Go to **Incident labs** and open case 01. Cite one log, one metric and one span. Record a separate finding for each and submit a causal diagnosis. The debrief unlocks only after the server accepts the report. Each project shares its progress. Create a project from the workspace picker for a fresh attempt.
6. Switch to **Incident labs → 12-week plan** to track the 50 coding exercises, 100 interview questions, 15 design problems and final review. Each week links to the relevant cases. Checking off an exercise keeps the debrief locked until you submit the investigation.
7. Check **Usage** for the selected project's volume and series count. Intake counters cover all projects since the server started. Inspect rejected series, duplicate suppression and queue pressure before interpreting an unexpected drop in traffic.

The case data is private to the server but is included in the repository to make recordings reproducible. Avoid opening the raw case archive and demo implementation during blind practice. The grader checks exhibit IDs, a log field and value, a metric name or value, an operation, duration or span ID, and a case-specific mechanism phrase. Use the [mentor rubric](Labs/README.md) to evaluate reasoning.

To inject a real, bounded fault sequence into the running project, open another shell at the repository root and run the following.

```sh
dotnet run --project Labs/Demo -c Release -- --case 1
```

The two instrumented HTTP applications share a process and use ephemeral loopback ports. They emit synthetic OTLP through HTTP. Set `PULSE_PROJECT` to the destination project ID and `PULSE_URL` to the base server URL if needed. Read the [demo guide](Labs/README.md) for the safety bounds and alternate runs.

## Configuration

| Variable | Default | Behavior |
|---|---|---|
| ASPNETCORE_URLS | http://127.0.0.1:5080 | Host binding |
| PULSE_DATA | .pulse in the server content root | Local snapshot and database directory |
| PULSE_SEED | 1 | Generate synthetic traffic in prod. Set 0 for an instrument-only profile. |
| PULSE_TOKEN | unset locally | Workspace-wide bearer token. Required for cluster mode. Use a private transport and secret injection. |
| PULSE_TRACE_SAMPLE_RATE | 1 | Keep fraction for complete trace IDs, from 0 to 1 |
| PULSE_CLUSTER | 0 | Set 1 with the [cluster variables](Infra/README.md) to select the external stack. |
| PULSE_WEBHOOK_ONCALL, PULSE_WEBHOOK_PLATFORM, PULSE_WEBHOOK_PAYMENTS | unset | Optional HTTPS receiver for each route. Without one, delivery stays in-app. |

Use only synthetic telemetry. Unauthenticated access is local-only. A bearer grants access across the trusted workspace. Fine-grained authorization, independently supervised workers, full disaster recovery and cluster load testing are [open engineering work](docs/backlog.md).

## Verification

With the development server stopped and web dependencies installed, run `.\tests\check.ps1` on Windows. Individual tests can be run from the repository root.

```sh
npm --prefix web test
dotnet build Server
node tests/smoke.mjs
dotnet run --project Bench -c Release -- --test
dotnet run --project Infra/checks/Probe.csproj
dotnet build Labs/Demo -c Release
node Labs/validate.mjs --integration --debug-server
python -B Bench/http_profile.py
```

The smoke and HTTP tests launch private instances. The UI render test `node web/tests/render.mjs` expects a running seeded server on port 5080 with its default local settings. See [test evidence](docs/validation.md), [benchmark procedure](Bench/README.md) and [distributed checks](Infra/docs/validation.md).

To recreate both archives from a Git working tree, run `npm --prefix web run build`, `dotnet build Server -c Release` and `python -B tests/package.py`. The packager checks local documentation links, parses raw benchmark results and verifies both archives. It excludes workspace data and local deployment state. On Windows x64, run `python -B tests/verify_release.py` to launch the extracted archive on a temporary port and check the packaged console, synthetic data and all 30 case locks.

## Engineering library

| Area | Materials |
|---|---|
| Requirements and APIs | [Specification](docs/specification.md) · [Architecture, database and budgets](docs/architecture.md) · [Milestone backlog](docs/backlog.md) |
| Engineering decisions | [Intake and control ADRs](docs/decisions.md) · [Storage and replay ADRs](Infra/docs/decisions.md) · [Telemetry engine](Telemetry/README.md) |
| Operations | [On-call guide](docs/runbook.md) · [Distributed drills](Infra/docs/runbook.md) · [Incident reports](docs/incidents.md) |
| Performance | [Methods and limitations](Bench/README.md) · [10M events](Bench/ten-million.jsonl) · [Latest HTTP profile](Bench/polish-http.jsonl) · [Cardinality](Bench/pressure.jsonl) · [Recovery](Bench/recovery.jsonl) |
| Mentoring | [12-week plan](Labs/Curriculum.md) · [Field guide](Labs/FieldGuide.md) · [Interview bank](Labs/Interview.md) · [Coding practice](Labs/Exercises.md) · [System design](Labs/Design.md) |
| Teaching and review | [Lab validation](Labs/Validation.md) · [SQL practice](Labs/queries.py) · [Report template](Labs/Report.md) · [Case study](docs/case-study.md) |

The vendored OpenTelemetry protobuf definitions retain their [upstream license](Telemetry/proto/LICENSE).
