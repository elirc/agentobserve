# Pulse product and reliability specification

## Who uses this build

An on-call engineer operates a single trusted workspace with several organizations and projects. A service owner publishes synthetic OTLP and monitors release impact. A learner opens a recorded incident, follows telemetry across services and submits a diagnosis. A platform engineer can repeat the storage tests and compare them with a disposable cluster. Project IDs provide query scope. All users with workspace access have administrator rights across every project.

## Acceptance contract

| Workflow | Expected behavior | Evidence to inspect |
|---|---|---|
| Provision | Create an organization and its default project, add or rename projects, switch context from the header. Fresh projects are empty. | The same trace ID is invisible from an unrelated project. |
| Collect | Accept OTLP/HTTP JSON or binary protobuf at the three standard paths. Return only after committing to the configured sink. | A synthetic credential is masked in search and a retried identical item in the admission window adds no row. |
| Triage | The overview combines service rate, latency, errors and CPU with selectable time windows. A click opens service charts, logs or spans. | A throughput change can be followed into one named service and one correlated request. |
| Search | Filter time, service, severity, text, event name and trace ID. Click a row to inspect attributes. | The trace link opens a waterfall. Orphans remain visible. |
| Explore | Aggregate by interval, service and signal name. Save the selected query into a named dashboard. | Reopening a dashboard runs its queries against the current time range. |
| Dependencies | Join a child span to its parent within the same trace, discard internal self-edges and count observed failures. | Links and the caller table are derived from at most 2,000 current spans. |
| Detect | Evaluate threshold policies outside the ingest request. Choose a priority and route. | A crossing opens one incident, creates an inbox notice and schedules a configured webhook. |
| Respond | Assign, annotate, investigate, monitor, resolve and reopen an incident. Record a service release and inspect its neighborhood. | A timeline survives restart. Ten-minute pre/post comparisons identify candidates for investigation. |
| Measure reliability | Configure a service availability objective and rolling days. Reject windows beyond retention. | Show successes, failure counts and remaining budget including overrun. |
| Control cost | Set 1–90 day project retention and inspect events, series, bytes, resident memory and CPU time. | Expired rows leave the query window immediately. Storage reclamation runs separately. |
| Train | Bind evidence from three signal types to a recorded scenario. Save a hypothesis and the observations. | Unsubmitted cases expose neither the private answer nor accepted diagnosis terms through the API. |

## Semantics that matter during an incident

All read ranges are UTC Unix milliseconds, inclusive start and exclusive end. The browser labels local time. The live view refreshes every 30 seconds while visible. Pausing holds the window end. Top-level cards show arithmetic means of displayed time points. Trends compare the later and earlier halves of that same interval. Missing observations appear as gaps or dashes and are excluded from means. A measured zero remains visible. Partial edge buckets still divide deltas by the full bucket duration and may understate throughput. A warning flags a capped result or more than 500 services. Use the legend to toggle series. Focus a chart and use the left and right arrows, Home or End to inspect points. The SLO computation uses observed counts directly.

The synthetic workload emits one-minute **delta** counts named `http.requests` and `http.errors`, a window percentile `http.duration.p95` in milliseconds, and `process.cpu` in percent. Throughput is total delta divided by bucket seconds. Each bucket's fleet error rate is failed requests divided by requests. Each bucket's latency indicator uses the largest service p95. Service latency averages its reported interval percentiles. Neither value is a percentile recomputed across all raw requests. Where these metrics are absent, observed spans supply counts, failed status and the largest per-operation p95. HTTP span counts include internal calls. If a request counter exists but the error counter is absent, the error rate is unknown. CPU without samples is also unknown. A project with only custom metrics should use the Metrics page and its own panels.

Health uses request-weighted service error percentage and mean latency over the selected range. Critical begins at 2% errors or 350 ms, degraded at 0.5% or 200 ms. The service is healthy when the available indicators stay below those thresholds. A service missing both indicators shows **No data**. These defaults are visual heuristics. Policies are independent. A deployment marker indicates time proximity. Establish causality with request IDs, rollback behavior and a control population.

For an objective with target fraction T and N observed spans, failures F are spans normalized to ERROR. Availability is (N − F) / N. Allowed failures are (1 − T) × N. Remaining budget in percent is 100 × (1 − F / allowed). For 10,000 observations at 99.9% with 12 failures the result is −20%. No traffic means no data. The UI suppresses a truncated objective. A production SLI should filter to eligible edge requests and measure unsampled good/total counters independently of trace sampling.

Alert evaluation takes the mean of points for a named metric, the worst operation/day percentile for `span.p95`, or 100 × ERROR spans / spans for `span.error_pct`. A strictly greater value crosses the threshold. A `slo.burn` rule uses its objective's service and divides span error percentage by 100 minus the target percentage. Both windows must exceed the configured multiple. The long window is 5–60 minutes and the short one is a sixth as long, rounded down with a one-minute minimum. Missing data or a capped query leaves the prior firing state unchanged. Recovery moves the incident to Monitoring. A new crossing during Monitoring reopens that same incident and sends one new notification. A human resolves it. Repeated violating samples do not page again within the same firing episode. A manual resolution during continuous violation silences that episode until a recovery. Alert state, incident, notice and history share a snapshot update. A notification always appears in the app. On-call, Platform and Payments can also send to administrator-configured HTTPS destinations with a stable notice ID. A delivery worker attempts an external route up to five times with exponential delays. Receivers should deduplicate on that ID. Operators can retry a failed notice from notification history.

## HTTP contract

Unless specified, all routes use JSON. The API accepts a single optional workspace credential as an Authorization Bearer token and requires it in cluster mode. Local unauthenticated API requests are limited to a loopback client and host. Use only synthetic data. Keep tokens out of query strings and git. Disable request-body capture on any proxy. The learning server reads the private recordings outside the static file root. Anyone with source or database access can read them. Reports are shared within a project.

| Method and route | Input | Output |
|---|---|---|
| GET /health | None | Ready or HTTP 503. In cluster mode includes consumer health. |
| POST /v1/logs, /v1/metrics, /v1/traces | OTLP request with optional gzip, `x-pulse-project` defaults to prod | OTLP response matching the request encoding, with `x-pulse-accepted` counting committed normalized rows. |
| GET /api/state | project | Selected project configuration and activity, organization and project directory, server clock and route capabilities |
| GET /api/search | project, from, to, kind, service, name, severity, traceId, text, limit | Newest records first, 200 default, 2,000 maximum |
| GET /api/aggregate | Same filters and step in ms, 1,000–86,400,000 | Up to 20,000 grouped count, errors, sum, mean, p95 and max results |
| GET /api/overview | project and bounds | Metric and span groups with automatic step. Capped at 20,000 per signal. |
| GET /api/usage, /api/objectives | project | Project storage with process gauges and intake counters across all projects, or rolling span totals |
| POST /api/action | project, op, operation fields from [ActionInput](../Server/Control.cs) | ID or a validation error |
| GET /api/course | None | Twelve weeks of exercises, interview questions, design problems, case IDs and milestones. No grading keys. |
| GET /api/labs, /api/labs/{id} | project for case detail | Catalog or evidence with the current project's report status |
| POST /api/diagnose | project, id, three evidence keys, three observations in log/metric/span order, hypothesis | Saved after validation. Read the case again for the debrief. |

Use the singular kind values log, metric and span. Read ranges default to one hour and cannot exceed seven days per request. Search text matches substrings across message, name, service and attributes. A compliance or forensic export would need stable cursor pagination. A search result is a bounded view.

Actions include org, project, renameOrg, renameProject, board, removeBoard, rule, toggleRule, removeRule, slo, removeSlo, deploy, retention, incident, update, practice and retryNotice. A burn rule uses the objective ID in `id`. A notice retry uses the failed notice ID. Practice progress is project-specific and accepts `done` or `open`. Example payloads follow.

```json
[
  {"op":"rule","project":"prod","name":"Checkout errors","service":"checkout-service","metric":"span.error_pct","value":2,"window":5,"severity":"P2","route":"On-call"},
  {"op":"board","project":"prod","group":"Checkout","name":"Total errors","kind":"span","service":"checkout-service","stat":"errors"},
  {"op":"slo","project":"prod","service":"checkout-service","window":7,"value":99.9},
  {"op":"rule","project":"prod","id":"o1","name":"API burn","metric":"slo.burn","window":30,"value":6,"route":"Inbox"},
  {"op":"practice","project":"prod","id":"code-1","status":"done"}
]
```

Send each object separately and replace `o1` with the ID returned when creating the objective. Status codes include 400 for validation, 401 for missing or invalid bearer, 403 for unauthenticated non-loopback clients, 413 for a server body bound, 415 for unsupported encoding/media, 429 for backpressure and 503 for temporary failure. Retry only transient failures with jitter and respect Retry-After. Sampled, duplicate and cardinality-rejected rows reduce the accepted count. Metric series rejected at the cardinality limit produce an HTTP 200 OTLP `partialSuccess.rejectedDataPoints` count in JSON or protobuf. One rejected histogram counts as one input point and none of its expanded rows enter storage. Duplicates and sampled spans have separate usage counters. Normalization discards some counter and histogram details. Compare the [OTLP transport specification](https://opentelemetry.io/docs/specs/otlp/) before expanding compatibility.

## Scope limits

Use a private workstation or an isolated test environment. Deploying this service for unrelated tenants requires scoped credentials, identity integration, authorization checks, key rotation, quotas, audit logging and encrypted transport across trust boundaries. The single control writer, file-backed recordings, polling worker and bounded in-memory admission history define this build's operational limits. Redaction catches common patterns and cannot infer every domain-specific secret. Adopt allowlisted attributes and scrub at the emitter before forwarding, as described in the [OpenTelemetry sensitive data guidance](https://opentelemetry.io/docs/security/handling-sensitive-data/).
