# Validation ledger

Windows 11 x64, December 18–19, 2026. .NET SDK 10.0.302, Node 22.16.0 and Python 3.13. The host had eight logical processors and approximately 16 GiB usable memory. Other applications and builds were active. Each measurement is evidence for its specific command and scope.

| Area | Executed check | Observed |
|---|---|---|
| Server | Debug and Release builds, local health, state, overview and static assets | Both builds succeeded with zero warnings and errors. Health returned ready. A one-hour sample returned 2,880 metric buckets and 720 span groups. |
| Ingestion | [26 engine checks](../Bench/test-evidence.txt) | JSON, protobuf, gzip, sample rates, canonical replay, redaction, invalid payload, cardinality, queue pressure, retry and retention passed. Added checks cover partial success, histogram atomicity and counter accuracy. |
| Product API | [Private-host smoke test](../tests/smoke.mjs) | The Release run covered auth and scoping, all three OTLP signals, p95, usage, dashboards, deployment, SLO math, retention bounds and inbox delivery. A recovery followed by a second breach retained the incident ID and produced three notices. Course progress survived a restart and remained isolated from another project. |
| Console | TypeScript, Vite, [model suite](../web/tests/model.test.ts) and [render test](../web/tests/render.mjs) | Five model tests passed, including gaps, zeros and incomplete counters. Twelve page components rendered without invalid numeric output against real overview data. SSR checks initial markup for asynchronously loaded pages. |
| Browser | Manual flow through Chrome guest window | Checked live overview, metric query builder, dependency graph, library of 30 cases, locked case 01 and a 12-span waterfall. Rechecked short-height navigation, paged results, the live overview, Week 1 with 15 items and the project and process counters in Usage. No learner case was submitted in the main workspace. |
| Learning | [Lab validation](../Labs/Validation.md) | 30 case recordings with 1,217 observations and 150 trace trees. All 58 exported observations in the integration case searchable. Each finding must cite a field or measurement from its selected exhibit. Invalid diagnoses stayed locked. |
| Infrastructure | [Distributed ledger](../Infra/docs/validation.md) | Nine transport and query assertions and five PostgreSQL integration checks passed. Collector config, Terraform and deployment wiring validated. |
| Packaging | [Release packaging](../tests/package.py) and [isolated Windows launch](../tests/verify_release.py) | Validated the source and Windows x64 archives. Extracted to a temporary directory, launched the bundled server and verified health, UI assets, seeded data, usage, twelve weeks and 30 locked cases. |
| December 19 HTTP | [Release OTLP rerun](../Bench/polish-http.jsonl) | All 100,000 synthetic events accepted in 300 gzip requests. Observed 7,389 events/s, 99.56 ms export p95, 16.202 ms search p95 and 126.899 ms aggregate p95. |
| December 18 scale | [10M component run](../Bench/ten-million.jsonl), [100k HTTP Release test](../Bench/http-release.jsonl), [Debug test](../Bench/http-profile.jsonl) and [experiments](../Bench/README.md) | Met the scoped local component throughput, working-set, query and SQLite recovery budgets. No comparable cluster result. |

## Independent review findings

* Infrastructure review found that multiplying a per-bucket percentile reservoir by the largest group limit could exhaust memory. The engine now budgets at most two million retained values per query. The API also limits concurrent reads and raw results.
* Telemetry review flagged mixed-date inserts that could exceed ClickHouse partition limits and block replay. The consumer now splits by date windows and bounds response buffering. The cluster runbook documents a persistent poison record.
* Learning review verified that incomplete submissions received no answer and a correct report unlocked only its own case. A trace filter was added so learners can relate a selected log to spans and metric exemplars.
* The product smoke test independently reproduced a duplicate on the older timed redaction path. The deterministic replacement passed both the component checks and a gzip-to-plain replay. See [incident reports](incidents.md).
* Browser inspection showed a short viewport hid lower navigation entries behind an internal scroll. Compact navigation and 50-row pages improved access. Subsequent inspection verified the lower links and the second trace page.

## Remaining validation boundaries

Docker, a Linux WSL distribution and a Kubernetes control plane were unavailable. Kafka, ClickHouse and Redis were not exercised as a complete running deployment. No live notification was sent externally. No cloud resources were created. Benchmark size was capped at the requested lower bound of 10 million events for the large experiment. The 10M figures describe the December 18 build. Follow-up validation used smaller workloads after the redaction, admission and counter changes. No 100M, soak, multi-region failover, mobile-browser or accessibility certification is claimed.
