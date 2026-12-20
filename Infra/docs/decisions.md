# Distributed storage decisions

These accepted decisions apply to the distributed lab profile. The sizing figures are **planning assumptions**, independent of any workstation benchmark. Re-evaluate after measuring real workloads.

## ADR 1 · Storage by access pattern

A deployment note or incident transition changes one small entity. A five-minute error panel scans all spans for a service across a time range. A trace investigation starts with a trace ID and may fan out into logs and exemplars. One storage engine rarely offers the best economics for all three.

| Candidate | Workload it suits | Failure mode to measure | Decision |
| --- | --- | --- | --- |
| PostgreSQL row store | Consistent transactions, exact keys, ownership changes, incident history | WAL volume, row churn, vacuum lag and write amplification from broad telemetry indexes | Store the workspace in one revisioned JSONB row and retention watermarks separately. Preserve atomic incident and notification edits. |
| Time-series database or a time-partitioned PostgreSQL extension | Regular numeric samples with bounded labels, rate calculations, downsampling | Series-index growth from unique labels, expensive arbitrary message search, extra joins to recover trace context | Revisit for long-lived metric rollups if numeric scans dominate cost. No additional store in this profile. |
| ClickHouse columnar storage | Time-bounded scans, filters and group-by operations over large, append-heavy event streams | Small inserts accumulate parts, scattered IDs increase reads, merges compete with queries | Store logs, spans and metric samples under a shared event contract. Compute aggregates on read. |
| Redis | Hot derived values where a short delay is acceptable | Cache stamps, eviction and stale state | Cache only project usage for 15 seconds. Include the retention cutoff in the cache key. |
| Local SQLite + gzip blocks | Developer workflows and small single-user labs | A large range may require decompressing many blocks | Keep the same high-level query interface. Compare logical event counts across profiles. |

[control.sql](../deploy/control.sql) models a small workspace. A revision predicate detects overlapping writers. Rewriting one snapshot serializes edits and becomes expensive at higher write rates. Before multi-replica operation, normalize organizations, projects, policies, incidents, timeline items, notices and reports into keyed rows. Allocate notifications and evaluations under database leases, deduplicate by policy and incident generation, then shard worker leases by project.

[events.sql](../deploy/events.sql) partitions by UTC day. This bounds partition count near the retention window and avoids one partition per tenant or tag. The sort order clusters project, signal and service before time and identity. The trace bloom index may skip granules during correlation. Confirm with `EXPLAIN indexes = 1` on the actual data. Time-only queries across services will read more granules. Keyed tags are retained as a map and literal text searches scan candidate rows. High-frequency search fields should be promoted to typed indexed columns after inspecting query logs.

## ADR 2 · Acknowledgment and replay

After validation, sanitization, sampling and admission, the API produces project-keyed Kafka records capped at 768 KiB. The producer uses Zstandard, all in-sync acknowledgments, idempotence and an eight-second message timeout. A failed request may already have persisted a prefix of its records. Retrying with identical event timestamps, tags and IDs is essential. A Collector HTTP success acknowledges its own pipeline. Only a direct Pulse OTLP success indicates completion of the broker write for admitted events.

The sink drains up to 256 records, about 4 MiB or roughly 800 ms, then sends one synchronous gzip JSONEachRow insert per 64-day partition window represented in the batch. It commits offsets only after every insert returns HTTP 200 with no exception header and an empty result. A redirect, proxy login page or late exception leaves the batch eligible for replay. A failed insert or commit reopens the consumer with 1–30 second backoff. Replaying after a crash preserves the event identity. [ReplacingMergeTree](https://clickhouse.com/docs/engines/table-engines/mergetree-family/replacingmergetree) reconciles matching sorting keys during merges. All reads use `FINAL` to collapse duplicates before aggregation. The additional CPU is deliberate. Count distinct events only if the event content differs. Two otherwise identical logs at the same millisecond need distinct event identifiers in their tags to remain separate.

A single hot project maps to one partition. Six partitions do not grant one tenant six-way ingest parallelism. Before raising parallelism, add a stable trace or series subkey, move the consumer into its own service, and verify ordering constraints and replay tests. Local memory admission resets on process restart. It cannot serve as an organization-wide contractual quota.

Kafka retention is the earlier pressure from elapsed time or bytes per partition, subject to segment rotation. Six hours and 512 MiB per partition fit only a short lab outage. At 10,000 events/s and an assumed 120 broker bytes/event for a single project, one partition reaches 512 MiB in about **447 seconds**. Six full hours at that rate need at least 25.92 GB per hot partition before headroom and replication. Target twice the tolerated outage, add broker free space, then alert on time to exhaustion derived from the busiest partition.

## ADR 3 · Retention and cost controls

The worker records a monotonic project cutoff in PostgreSQL. Search, aggregate and usage honor that committed cutoff immediately. Replay discards older events. Increasing retention never reopens data hidden by a prior cutoff. Physical cleanup submits one ClickHouse delete mutation per project per six hours of cutoff advancement. Cleanup is asynchronous and may overlap an insert. The 91-day table TTL is a final backstop for abandoned projects on fresh installations. If the scheduler is down, shorter project windows may retain physical data for longer. Archive and backup expiration need a separate policy.

Chargeback in this profile uses logical bytes of retained normalized JSON. SQLite reports compressed block bytes. Neither represents an infrastructure invoice. Compare actual compressed data and index overhead with `system.parts`. At 10,000 events/s and 100 compressed bytes/event, a 7-day window requires 604.8 GB. Two copies plus a 30% merge allowance require 1.57 TB before backups. At 10 million events the same assumed density gives 1 GB before copies. Measure actual byte density for each signal before committing capacity.

| Component | Configured ceiling or starting budget | Operational target for a lab trial |
| --- | --- | --- |
| Collector | 256 MiB container, 192 MiB limiter, 32 queued export requests | No queue rejects over ten steady minutes |
| API and consumer | 1 GiB container, 32 MiB producer queue, 16 MiB consumer queue | Direct OTLP broker-ack p95 below 500 ms after warmup |
| Queries | 4 concurrent ClickHouse calls, 2 execution threads and 256 MiB per call, 8 s execution ceiling, 20,000 result rows or 16 MiB | Selected-service five-minute aggregate p95 below 1 s |
| ClickHouse | 3 GiB container in Compose | Visible event lag p95 below 5 s under steady load |
| Control state | 512 MiB PostgreSQL plus 128 MiB Redis containers | No revision conflicts with a single writer |
| Recovery | Kafka replay begins from the last committed offsets | Return to steady visibility delay within 5 min of a 60 s sink failure |

Run a warm-up, baseline, cardinality ramp, burst, forced sink outage and recovery with the same event mix. Keep concurrency and sampling constant. Record event counts at sender, admission, broker and storage, peak resident memory, CPU seconds, p95, dropped or sampled records and recovery age. Label the test failed if queue rejects, timeouts or freshness loss are hidden by averages. The [ClickHouse HTTP API](https://clickhouse.com/docs/interfaces/http) transports typed parameters and rows. Treat non-2xx responses, timeouts and partial-body errors as query failures.
