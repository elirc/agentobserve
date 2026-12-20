# Milestones and engineering backlog

Each milestone has a runnable local check. The December 18–19, 2026 [validation record](validation.md) separates the verified components from integration and operational work that remains. The [weekly course](../Labs/Curriculum.md) schedules hands-on work independently of release readiness.

| Milestone | Delivered slice | Exit check |
|---|---|---|
| 1 · Model and intake | Project-scoped OTLP HTTP, sanitizer, admission queue, embedded and cluster adapters | Bench checks decode JSON/protobuf, reject invalid packets, retry failed writes and verify gzip. |
| 2 · Logging | Structured attributes, full-text substring filtering, severity and trace links | API smoke finds a scrubbed synthetic log and verifies another project cannot query it. |
| 3 · Metrics | Points, exemplars, grouped queries, overview and saved panels | UI model tests check weighted errors and fallback rates. API smoke persists a dashboard through restart. |
| 4 · Tracing | Cross-service context, parent edges, duration waterfall and linked logs | Recorded demo exercises 150 trace trees. Chrome verification opened a 12-span trace. |
| 5 · Alerts and SLOs | Threshold and two-window burn checks, route inbox, independent HTTPS delivery and rolling availability | API smoke verifies burn math, routing, recovery, reopening the same incident and invalid retention rejection. |
| 6 · Incidents and releases | Assignment, incident history, status transitions, deployment record and before/after display | API smoke records a release and resolves an alert. State survives a process restart. |
| 7 · Scale and cost | Partitioning, cache, compressed blocks, cardinality limits and retention | Read the 10M run, equal-volume cardinality trial, saturation and retention checks. Verify actual distributed costs on a disposable host. |
| 8 · Failure readiness | Two cooperating HTTP apps, 30 cases, evidence grading, recovery drills and deployment configs | Lab integration proves locked answers and stored exhibits. Check WAL recovery, provider validation and the cluster drill plan. |

## Prioritized follow-up

Effort estimates are engineering days for one engineer with access to a test cluster. They exclude procurement and production approval. Completion requires executable evidence attached to the item.

| ID | Priority | Owner / days | Dependency | Acceptance criterion |
|---|---|---|---|---|
| P-01 | P0 | Platform / 2 | Docker Linux host | Run Compose smoke through the Collector, verify redaction in ClickHouse and one row per identity after consumer replay. |
| P-02 | P0 | Security / 5 | Identity provider | Scope per-project ingestion tokens and interactive roles. Deny every cross-project read/write in an adversarial authorization matrix. |
| P-03 | P0 | Platform / 3 | P-01 | Configure TLS for every network hop, secret rotation and access logs without bodies. Prove a revoked credential stops working. |
| P-04 | P0 | SRE / 3 | P-01 | Export the process counters shown in Usage to an independent monitoring system. Add synthetic end-to-end probes, event age, consumer lag, evaluation age and outbox age. Test a stalled sink. |
| P-05 | P0 | Storage / 4 | P-01 | Restore PostgreSQL and ClickHouse from isolated backups. Document recovery point and time, verify retention fences and count distinct event IDs. |
| P-06 | P1 | Platform / 6 | P-02 | Normalize control tables, migrate a populated snapshot, introduce leases, run two replicas and prevent duplicate pages on rolling restart. |
| P-07 | P1 | Ingestion / 3 | P-04 | Add per-project byte quotas, per-signal stats and durable overflow. Verify partial success counts under simultaneous project load. Prove a noisy tenant cannot starve others. |
| P-08 | P1 | Storage / 5 | P-01 | Load 100M varied synthetic events, compare ClickHouse raw, materialized rollups and a dedicated time-series prototype at equal quality and cost. |
| P-09 | P1 | SRE / 4 | P-04 | Calibrate the paired burn windows. Add explicit no-data rules and cooldown. Replay periodic spikes and sustained outages and document precision and detection time. |
| P-10 | P1 | Delivery / 2 | Test HTTPS receiver | Test identity, retry sequence, timeouts and duplicate delivery across crash. Add a durable actor and reason to each manual retry and confirm the receiver deduplicates the notice ID. |
| P-11 | P1 | Query / 4 | P-08 | Preserve histogram bounds, temporality and resource semantics. Prove reset-aware rates and mergeable fleet percentiles against known distributions. |
| P-12 | P1 | Console / 3 | P-04 | Measure ingestion lag and prorate partial time buckets where exposure is known. Add browser regression tests for keyboard exploration, missing samples, truncation warnings and mobile navigation. |
| P-13 | P2 | Education / 3 | P-02 | Add learner-specific sealed reports and evaluator feedback tied to observations, with an instructor review path for alternate diagnoses. |
| P-14 | P2 | Reliability / 2 | P-01 | Profile under query concurrency 1, 4 and 16, then tune partition counts and replay windows using the documented protocol. |

P0 items are release criteria before exposing the lab to untrusted users or relying on it for operational paging. P1 items address scale, reliability and usability. P2 items improve training and inform later design decisions.
