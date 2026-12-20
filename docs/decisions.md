# Decision log

The [distributed decision log](../Infra/docs/decisions.md) covers the physical store, partitioning, replay and sizing. The decisions below cover application behavior. Accepted for the learning deployment on December 18, 2026 and revised on December 19 after the reliability review.

## ADR 3 · One query contract, two implementations

**Context.** The workstation has limited free memory and no container runtime. The learning exercises require a working ingest and search loop even when Kafka and ClickHouse are offline.

**Decision.** Use a .NET `IStore` for acknowledged batch writes, bounded searches, time-grouped aggregates, usage and retention. Select the embedded or distributed implementation at boot. Keep the OTLP parser, sanitizer, dashboard queries and policy state machine common to both.

**Consequences.** The local store proves signal relationships and recovery behaviors at modest scale. Local payload bytes measure compressed blocks. Distributed bytes measure the retained logical JSON. Local quantiles sample a bounded reservoir. ClickHouse uses a t-digest. Test parity with exact counts and tolerances for estimates. Never project cluster performance from the local benchmark.

**Revisit when** telemetry types require lossless histograms or a workload needs long-term materialized aggregates.

## ADR 4 · Bound memory before admitting work

**Context.** Large decoded OTLP requests and unbounded metric labels compete with query memory. Counting requests alone gives little protection against expansion.

**Decision.** Limit parsing concurrency and uncompressed size. Bound the queue by count and approximate decoded bytes. Normalize and redact before identity and series checks. Use a single admission consumer to serialize retry detection. Reject overload explicitly. Keep trace decisions deterministic for every span in one trace.

**Consequences.** One hot source can occupy the queue. Honest exporters need a bounded retry policy. Identical logs within a millisecond may collapse. A replay outside the local cache can duplicate rows. An hourly distinct-series bound protects new allocations within a process and is not a lifetime quota.

**Revisit when** the oldest request or rejection rate breaches its target, or independent project quotas become necessary. Measure service time, available memory and queue age before changing capacity.

## ADR 5 · Keep alerts and notices in the same control transition

**Context.** Responders need one incident for a sustained threshold crossing, with evidence that routing was attempted. An external receiver can be slow, unreachable or return an ambiguous timeout.

**Decision.** Evaluate windows outside request handling. Persist the firing state, incident and notice together. Deliver by route with an idempotency identifier and bounded retries. Follow up automatically with Monitoring on recovery. Require explicit resolution.

**Consequences.** The application can show pending and failed deliveries. Dispatch can repeat after a crash. An independent delivery loop isolates evaluation from slow webhooks. A slow receiver can still delay other deliveries. The local snapshot replacement is a convenience for a single writer. PostgreSQL guards against stale revisions in the cluster.

**Revisit when** evaluation or delivery lag exceeds 30 seconds. Partition work by project and add per-generation database uniqueness before scaling replicas.

## ADR 6 · Record evidence before releasing a debrief

**Context.** Giving a solution with the initial prompt turns a diagnostic exercise into a recall exercise. Reproducing a live failure for every attempt also makes comparison difficult.

**Decision.** Record real synthetic demo runs into a server-side archive. Supply only the brief, sanitized observations and their identifiers. Require a valid log, metric and span from that case, three distinct findings citing values or names from those exhibits and a hypothesis meeting a minimum length and mechanism match. Persist reports by project and case. Serve the debrief on subsequent authorized case reads.

**Consequences.** Attempts are reproducible. A keyword heuristic can reject an equivalent explanation or accept shallow work. The rubric supplies human review. Source access can bypass the educational gate. A learner who needs an independent attempt should use a separate project.

**Revisit when** multiple individuals share one organization or instructors need private grading. Add learner identity and versioned evidence archives before regenerating recorded cases in a live course.
