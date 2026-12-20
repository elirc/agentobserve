# Pulse architecture and database design

## End-to-end flow

```mermaid
flowchart LR
  A[Two instrumented HTTP apps] -->|OTLP| C[Collector]
  A -->|OTLP HTTP| I
  C -->|batch + gzip| I[C# intake]
  I --> D[Decode + redact]
  D --> B[Bounded channel]
  B --> G[Series, sample and duplicate checks]
  G -->|standalone| L[(SQLite blocks)]
  G -->|cluster| K[(Kafka)]
  K --> W[Consumer]
  W --> H[(ClickHouse)]
  U[React + TypeScript] --> Q[Read and control API]
  Q --> L
  Q --> H
  Q --> R[(Redis usage cache)]
  Q --> S[(PostgreSQL or local snapshot)]
  H --> E[Policy worker]
  L --> E
  E --> S
  S --> N[Inbox + optional HTTPS]
```

The diagram separates roles. The web host, ingestion queue, alert evaluator, notification worker and cluster consumer run in **one .NET process**. A single deployment writer is intentional. Do not scale it horizontally without adding coordination. The React build is served from `Server/wwwroot`. WebSocket infrastructure is unnecessary for the 30-second refresh target.

## Intake and recovery sequence

1. The application propagates W3C trace context through the gateway and worker. Structured log bodies, metric exemplars and spans carry the same IDs. Outbound attributes must be synthetic. Strip secrets before export, then apply server redaction again before queueing.
2. The Collector accepts OTLP/gRPC and OTLP/HTTP. The Pulse endpoint handles HTTP directly. The cluster Collector maps a project header and credential. The API validates the supplied project against workspace state. A resource attribute cannot switch the project.
3. Validate media type, compressed/decompressed size, signal and identifiers. Decode common OTLP types. An explicit histogram expands to summary and cumulative bucket points. Never add cumulative observations across time without accounting for resets. Exponential histograms and summaries require an upstream transform. See [wire mapping and limits](../Telemetry/README.md).
4. Bound admission by bytes and batch count. Deterministically sample spans on trace identity with `PULSE_TRACE_SAMPLE_RATE` in [0, 1]. Keep logs and metrics independently. A missing linked trace can be an intentional sample. Hash a normalized event with ordered tags for retry detection. Unlike the series identity, this key includes time and value. In-process history covers the latest 50,000 accepted events. Replay with a new timestamp changes identity.
5. The local store commits gzip blocks synchronously before replying. In cluster mode the request finishes after all admitted Kafka chunks receive broker acknowledgment. An interrupted response may leave an admitted prefix. Retry the same identifiers and timestamps. Consumers commit offsets only after ClickHouse insert. Querying with FINAL reconciles matching sorting keys before merging. Acknowledged broker writes may not yet be searchable. See [cluster delivery ADRs](../Infra/docs/decisions.md).
6. Project-scoped queries read only a bounded interval. The service map joins by project, trace and parent span ID. The console reads only one project at a time. The evaluator checks policy windows independently and creates incidents on transitions. A separate worker delivers notices from durable state, so an HTTP timeout does not hold up the next policy check.

## Database contract

[Sample and query types](../Telemetry/Contract.cs) are the cross-store contract. Timestamps are UTC milliseconds. Durations remain floating-point milliseconds. Tags are string maps capped at 32 attributes. Text and attribute truncation are lossy. Every identity comparison or join includes the project.

| Entity | Primary identity | Data and physical layout |
|---|---|---|
| Event | Normalized event digest | Project, timestamp, signal, service, operation/metric name, value, severity, message, trace ID, span ID, parent ID, tags |
| Metric series | Project plus digest of service, name and canonical tags | Locally indexed by most recent timestamp. A new request ID belongs in an exemplar, never a metric label. |
| Local blocks | Integer row ID | Project, kind, lower and upper timestamps, count, payload bytes, gzip JSON array. Indexes on (project, hi DESC) and (project, kind, hi DESC). |
| Cluster events | (project, kind, service, ts, event_id) | ReplacingMergeTree with a UTC day partition, trace bloom index, numeric codecs and compressed string columns. [Executable DDL](../Infra/deploy/events.sql) |
| Workspace | One singleton row and monotonically increasing revision | PostgreSQL JSONB snapshot or local JSON file replaced via a temporary file. [Control DDL](../Infra/deploy/control.sql) |
| Cluster retention | Project | Current cutoff plus last completed cleanup watermark. Mutations reclaim expired data asynchronously. |
| Derived usage | Project and cutoff | Redis expires after 15 seconds. A miss can recompute from ClickHouse. |

The [control record definitions](../Server/Control.cs) specify the exact nesting. An organization owns projects. Each project owns panel definitions grouped by dashboard name, service objectives, release records, rules, incident timelines, deliveries, practice task keys and learner reports. A rule ID links an incident back to the threshold. A notice contains its incident ID and retry state. A report references three sample digests from one case. An edit serializes a fresh snapshot inside a single-writer lock, persists the replacement and only then publishes it to readers. The store rejects invalid project references and duplicate submissions within a project are idempotent. Project renames preserve ID and retained data.

The local workspace snapshot is capped at 4 million characters, with at most 50 organizations and 100 projects. Each project supports up to 60 panels, 40 policies and 32 objectives. Archive history before the snapshot grows to its ceiling. A future multi-writer schema should use organization and project PKs, unique (project, rule, episode) on incidents, append-only timeline rows, unique (project, case) on reports and an outbox with claim leases. Migration requires a write freeze, row-count and foreign-key validation, a revision fence, and an immutable pre-migration backup. Keep the old reader available through the rollback window.

## Workload trade-offs

| Workload | PostgreSQL | Dedicated time-series storage | ClickHouse | Choice here |
|---|---|---|---|---|
| Acknowledge a page and persist its timeline | One ACID transaction, simple locking | Awkward mutable text and relationships | Updates and merges complicate interactive writes | PostgreSQL |
| Frequent samples with bounded labels | Range partitioning and selective indexes work until WAL and write amplification dominate | Compact series chunks, convenient rate functions and range scans | Fast grouped scans, requires explicit counter semantics | ClickHouse for common query path, revisit a TSDB for long-lived rollups |
| Arbitrary request and log investigation | Selective indexes help lookups, broad aggregation touches many heap pages | Unique IDs overwhelm label indexes | Scan projected columns and prune by time, service or trace | ClickHouse |
| Personal lab | Another process and database lifecycle | Additional store and correlation mechanism | Heavier isolated setup | SQLite with bounded compressed blocks |

Partition by time for expiry and management. Sort for the actual filters. An unbounded label in a partition key or a metric identity creates a cost per unique value. Keep frequently filtered values in typed columns and test granules read with EXPLAIN before promoting a tag. For background, see [PostgreSQL partition pruning](https://www.postgresql.org/docs/current/ddl-partitioning.html), [Prometheus blocks and WAL](https://prometheus.io/docs/prometheus/latest/storage/) and [ClickHouse partition management](https://clickhouse.com/docs/partitions).

## Performance and resource budgets

Acceptance thresholds below are engineering goals for the stated workloads. The [measurements](../Bench/README.md) indicate which have evidence. They are not a service guarantee.

| Path | Latency or capacity goal | Resource budget and enforcement |
|---|---|---|
| Normalized local writes | ≥10k events/s over 10M, 1k per batch, ≤1.5 mean CPU cores, <450 MiB peak | 4 decoders, 4 MiB request and expanded payload, 2,048 normalized rows/export, 16 pending batches, 32 MiB estimated admission bytes |
| Local interactive reads | 60 s log search p95 <250 ms, five-second grouped metric p95 <500 ms | Four concurrent foreground GETs, browser sends three concurrently, 2,000 raw rows, 20,000 aggregate groups, up to 2M sampled values per query |
| Local recovery | Verify 5,000 acknowledged rows within 2 s of reopening after unclean exit | FULL synchronous WAL, temporary database per test. No host-failure claim. |
| Cluster intake and lag | Initial test goal 5k events/s, broker ack p95 <1 s, searchable p95 <5 s | Broker messages ≤768 KiB, six topic partitions. Sink flush at 256 records, about 4 MiB or 800 ms. Replay on failure. |
| Cluster query | Selective 15 min search p95 <1 s at two concurrent users | 8 s execution cap, two query threads, 256 MiB/query, 16 MiB result limit. |
| Alerts | Evaluation sweep target <10 s plus 15 s sleep. Crossing to in-app notice <30 s for five active rules | Serial evaluation with two reads per burn rule. The delivery worker waits five seconds between sweeps and handles up to eight due notices per project with a four-second deadline each. |
| Cardinality | Existing series still pass after a flood | 10,000 new metric series per project/hour, 50,000 process-wide, UTC hour reset. These caps do not limit total series across days. |
| Retention | Query visibility bounded by 1–90 days. Sweep hourly. | Mixed local blocks are rewritten transactionally. Cluster TTL after 91 days is a backstop. Budget storage for cleanup delay and Kafka retention independently. |

The body cap and queue estimate cannot bound total process memory by themselves. Include parse trees, heap fragmentation, oldest readers, query heaps and the runtime. Track allocation rate, process working set and pauses during bursts. Avoid increasing producer concurrency when the consumer drain rate is below offered volume.

## Capacity exercise

Start with 2,000 events/s at 400 raw bytes per event, a conservative 5× compression assumption and seven retained days. That is 172.8 million events/day, 69.12 GB raw/day and 96.768 GB compressed for one week. Two replicas plus 35% headroom give 261.27 GB before broker storage and backups. Recompute with actual event mix, merged-part size and replica counts. A 12-minute outage at the same rate creates 1.44 million pending events. Draining at 5,000/s while accepting 2,000/s takes 480 seconds after recovery. If recovery capacity is no greater than intake, backlog cannot shrink without shedding work.

For a service-level budget, record the numerator, denominator, eligibility and evaluation schedule before selecting a threshold. Calculate burn as measured failure fraction divided by tolerated failure fraction. Compare two time windows to distinguish a sustained outage from an isolated spike. Pulse supports single-window thresholds and paired burn windows. For example, a 99.9% target tolerates 0.1% errors. A 6× threshold requires errors above 0.6% in both the last five and 30 minutes when a 30-minute policy is selected. Empty or truncated windows preserve the prior state.
