# Pulse distributed profile

Use this profile for synthetic data and failure drills on an isolated Linux/amd64 Docker host. The default workstation profile remains useful for developing without brokers. The distributed profile uses one API process, one Kafka consumer group and one control-state writer. PostgreSQL and ClickHouse are required. A Redis outage bypasses the short-lived usage cache.

## Start the lab stack

Allow 8 GiB of memory for containers and build tools, 4 vCPUs and 20 GiB of free disk for a small trial. From the repository root, choose an unused port set of 5080, 4317 and 4318 before starting. Stop the standalone API if it already listens on 5080. These PowerShell commands create random, session-only credentials for new database volumes.

```powershell
$env:PULSE_TOKEN = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
$env:PULSE_CH_PASSWORD = [guid]::NewGuid().ToString('N')
$env:PULSE_PG_PASSWORD = [guid]::NewGuid().ToString('N')
docker compose -f Infra/compose.yaml config --quiet
docker compose -f Infra/compose.yaml up --build -d
docker compose -f Infra/compose.yaml ps
python Infra/checks/smoke.py
Invoke-RestMethod http://127.0.0.1:5080/health
```

Save the generated values in your local secret manager for reuse when restarting against existing database volumes. Use hex characters in the PostgreSQL password for the Compose connection string. Open [Pulse](http://127.0.0.1:5080/) and enter the raw value of `PULSE_TOKEN` in **Workspace token**. The console adds the `Bearer` prefix and stores the token in the current tab's session storage. The UI starts with an empty `prod` project. The smoke test waits for readiness, checks that the public console loads and protected routes reject anonymous requests, then posts synthetic OTLP to the Collector and waits for correlated API results.

The Collector accepts unauthenticated local gRPC at `127.0.0.1:4317` or HTTP at `127.0.0.1:4318`. Its exporter sets the authorization header and always writes to `prod`. For another project, send OTLP/HTTP to the API on `5080` with `Authorization: Bearer <token>` and `x-pulse-project: <project-id>`. Stop with `docker compose -f Infra/compose.yaml down`. Named volumes survive.

The single broker and single copies of each database provide no node-failure redundancy. Host bindings use loopback. Inside Compose, Kafka, ClickHouse, PostgreSQL, Redis and OTLP use a private plaintext network. The bearer token grants access to **all** organizations. Keep this configuration isolated. Do not supply real customer data or expose the Collector to the internet. For production evaluation require identity and tenant authorization, managed certificates, independently rotated scoped secrets, encrypted transport on every hop, replicas and restore drills.

Strip sensitive fields at the emitting service. The [Collector configuration](deploy/collector.yaml) drops selected attributes before batching in memory. The API sanitizes fields and log bodies before admitting events to its queue or Kafka. Neither pass can guarantee detection of arbitrary secrets embedded in free text. The metrics batch limit of 32 points reserves room for histogram expansion. Bound histogram sizes at the source so each request stays within the API's 2,048 normalized event and 4 MiB decompressed limits.

## Storage contracts

* `PULSE_CLUSTER=1` enables the distributed path. `PULSE_TOKEN` is mandatory. `PULSE_SEED=0` keeps synthetic backfill disabled.
* `PULSE_POSTGRES` is an Npgsql connection string to an empty or existing Pulse database with schema creation privileges. The service bootstraps [control.sql](deploy/control.sql). `PULSE_REDIS` is a StackExchange.Redis connection string. Use a dedicated Redis database so cache keys cannot overlap other deployments.
* `PULSE_CLICKHOUSE` is a root HTTP(S) URL, `PULSE_CH_USER` defaults to `pulse`, and `PULSE_CH_PASSWORD` must be set. The database must be named `pulse`. [events.sql](deploy/events.sql) is embedded. The account needs table creation, select, insert and delete-mutation privileges on it. Pre-existing tables require explicit migrations for later schema changes.
* `PULSE_KAFKA` is a bootstrap list. Set both `PULSE_BROKER_USER` and `PULSE_BROKER_PASSWORD` for SASL/SCRAM-SHA-512 over TLS with OS trust roots. Compose provisions `pulse.events.v1` with six partitions and `PULSE_REPLICATION` defaulting to one. Kubernetes assumes the topic already exists. Set its replication to three across failure domains, minimum in-sync replicas to two and size retention per [ADR 2](docs/decisions.md#adr-2--acknowledgment-and-replay). Grant the API read/write on that topic and group `pulse.clickhouse.v1`.

## Kubernetes and Terraform

Bring a cluster with a NetworkPolicy-capable CNI, a namespace called `pulse`, the databases, dedicated Kafka topic and a Secret called `pulse-runtime` populated by your secret manager. Include `PULSE_TOKEN`, `PULSE_POSTGRES`, `PULSE_REDIS`, `PULSE_CLICKHOUSE`, `PULSE_CH_PASSWORD`, `PULSE_KAFKA` and any optional credentials described above. Keep credentials out of Terraform. Supply an immutable image built with `docker build --platform linux/amd64 -f Infra/Dockerfile .` and pushed by your own CI. Ensure the API and Collector can communicate privately. Label synthetic emitter pods in namespace `pulse` with `pulse-agent=true` to reach the Collector.

Choose **one** controller for application resources.

- Kustomize accepts `kubectl kustomize Infra/deploy` for local inspection. The default image is `pulse:local` for nodes preloaded with that build. Use an overlay with `images` to pin the remote digest before deploying elsewhere. Apply to the chosen test cluster with `kubectl apply -k Infra/deploy` when using a preloaded image.
- Terraform manages the same Deployments, Services and NetworkPolicy plus a Collector ConfigMap. Initialize with `terraform -chdir=Infra/terraform init` then `terraform -chdir=Infra/terraform validate`. Set `TF_VAR_context` to the target context and `TF_VAR_image` to the digest-qualified image. Review `terraform -chdir=Infra/terraform plan` against the live Kubernetes API before applying. No provider action is needed for the local lab. After changing a secret or a Terraform-managed Collector configuration, restart the affected Deployment.

The API uses a Recreate rollout because the alert scheduler and control plane require one writer. Expect an availability gap on upgrade. Check `kubectl -n pulse rollout status deployment/pulse-api` and `kubectl -n pulse port-forward service/pulse-api 5080:5080`. During idle periods the worker checks a Kafka partition watermark, a PostgreSQL cutoff read and a ClickHouse table query every 15 seconds. Readiness cannot confirm insert permissions or event freshness. Use periodic canary ingestion and search to test the full path.

## Verification and operations

Run `dotnet run --project Infra/checks/Probe.csproj` for broker chunking, filter, URL encoding and embedded-schema checks. Pass `-- --live` only with environment variables pointing at a disposable stack reachable from the test process. It writes an isolated synthetic project, tests replay, aggregates and retention. The Compose database ports deliberately stay private. `python Infra/checks/manifests.py` requires PyYAML. The host-side `smoke.py` uses only the Python standard library and the published ports.

For a standalone PostgreSQL integration test on Windows run `./Infra/checks/postgres.ps1`. Supply `-PostgresBin` if the installation differs from the default PostgreSQL 18 path. It creates a temporary loopback-only instance, checks a 10 MB JSONB round trip, stale revisions and retention watermarks, then stops and removes only that instance. Neither the user's database service nor an existing data folder is used.

See [storage and sizing decisions](docs/decisions.md), [failure drills](docs/runbook.md) and [validation record](docs/validation.md).
