# Investigation lab validation

Recorded 2026-12-18 and reviewed 2026-12-19 on Windows 11, .NET SDK 10.0.302 and Node 22.16.0. Inputs were synthetic. See the [mentor guide](README.md) for commands and limitations.

| Check | Observed result |
| --- | --- |
| Release build of the demo | Successful with zero warnings and zero errors |
| Real HTTP scenario recording | 30 cases, 150 measured traces after warm-up, 150 logs, 400 gauge observations and 667 spans |
| Demo self-test | 30 scenarios passed their family-specific signal checks and all 90 OTLP HTTP requests reached the local test receiver |
| Content and trace checks | 12 weeks, 50 exercises, 100 interview questions and 15 design challenges. Every recorded trace had a root, connected IDs and evidence from all three signals |
| Isolated API test | A temporary copy of the Debug server build loaded the final fixture. No unopened case returned keywords or a solution. Invalid diagnoses failed. One complete submission unlocked only the submitted case |
| Evidence binding | A mechanism phrase alone could not unlock a report with unrelated observations. The checks cover incorrect log fields, partial numbers and IDs, measurement formatting, punctuation and repeat submissions. |
| Course integration | The Release API returned 12 weeks covering all 30 cases and the 165 practice prompts. The separate capstone is a final review. The smoke test rejected unknown keys, isolated projects and restored practice progress after restart. |
| Real OTLP integration | The Release demo exported case 1 to the temporary Pulse server. Search returned all 58 expected observations with trace and span IDs across five traces |
| SQL practice | The generated 201-row fixture matched expected availability, nearest-rank p95 and cross-project join checks. A separate two-span compressed SQLite block verified the local reader |

The integration command was `node Labs/validate.mjs --integration --debug-server`. For a Release server use `node Labs/validate.mjs --integration`. This test exercises the HTTP API. It does not establish browser behavior, real-cluster delivery, throughput or semantic correctness of a learner's report. The test server used a temporary data directory and no external routes.

The recording includes real timing variability from a shared development host. Statement count, queue conservation, object lifetime and status cohorts are often more reliable evidence than a single duration. The 150 measured traces are a teaching fixture and are too few for production latency estimates.
