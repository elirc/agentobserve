# Distributed profile validation record

Workstation validation, December 18–19, 2026, Windows x64 and .NET SDK 10.0.302. These checks use synthetic inputs. They do not measure cluster throughput.

| Check | Evidence | Result |
| --- | --- | --- |
| .NET class library | `dotnet build Infra/Infra.csproj --no-restore` | Passed with zero warnings and errors |
| Broker and filter contracts | `dotnet run --project Infra/checks/Probe.csproj` | Nine assertions passed, covering bounded records, mixed-project order, empty writes, typed search ranges, escaping, schema resources and ClickHouse responses |
| PostgreSQL integration | `./Infra/checks/postgres.ps1`, PostgreSQL 18 | Passed five further checks on an isolated loopback instance, including a 10 MB JSONB snapshot, stale revision rejection and monotonic cutoff with deferred physical cleanup. The temporary instance shut down cleanly on the rerun. The harness now waits for the pg_ctl process directly to avoid blocking on pipe handles inherited by PostgreSQL. |
| Deployment wiring | `python Infra/checks/manifests.py` | Passed Compose dependency, loopback, Docker curriculum and UI assets, Terraform manifest paths, Kubernetes selector, probes, resources and Collector authentication and signal-route checks |
| Collector configuration | `otelcol-contrib validate --config=Infra/deploy/collector.yaml`, [official 0.122.1 Contrib distribution](https://github.com/open-telemetry/opentelemetry-collector-releases/releases/tag/v0.122.1) | Exit 0. The Windows executable emitted a controller-runtime logging initialization warning. No live telemetry was exported by this check. |
| Smoke harness | `python -m py_compile Infra/checks/smoke.py` | Parsed |
| Terraform | Terraform 1.12.2, `init -backend=false`, `fmt` and `validate` | Initialized the signed HashiCorp Kubernetes provider 2.36.0. Validation passed on retry after a provider startup timeout. |

The distributed profile still needs an end-to-end Compose trial. Docker and a Kubernetes control plane were unavailable on this host. No deployment, cluster throughput, ClickHouse compression, broker failure recovery or external notification was verified here. The prepared canary checks the actual Collector, API, persistence, link IDs, replay and redaction together. Capture its trace ID and the [drill results](runbook.md) on a disposable host before relying on this profile.

## Independent review

The follow-up audit added three synthetic HTTP acknowledgment checks to the default .NET probe. They cover a successful empty response and ensure redirects, pending writes, backend errors and unexpected response bodies fail before offset commit. The live canary now checks the public console, anonymous rejection at both protected entry points and a successful authorized workspace lookup before testing the three signal types. It still requires a running distributed stack.

The telemetry implementer reviewed the Kafka and ClickHouse sink. A batch spanning too many event dates could otherwise exceed the partitions-per-insert guard and stall every retry. The consumer now breaks such input into windows covering at most 64 UTC dates. It also checks watermarks when idle, and analytical queries stream through a 16 MiB response budget. A malformed broker record can still stop progress. The runbook covers preservation and repair.

The infrastructure implementer reviewed ingestion and local aggregation. Large group limits multiplied the per-group quantile reservoir into excessive memory. The local store now budgets sample slots across the requested group count, and timestamp validation bounds accepted dates. The Collector batches fewer metric points to account for histogram expansion. Validate unusually large histograms before enabling new instruments.
