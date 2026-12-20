# Pulse investigation lab

Open **Learn → Incident labs** in Pulse. Choose a fresh project for an independent attempt. Its saved reports unlock debriefs for everyone using that project. The normal UI withholds the solution until you submit a diagnosis. The repository includes the private answer data and implementation so maintainers can rebuild the lab. Keep those files closed during blind practice.

[12-week curriculum](Curriculum.md) · [50 coding exercises](Exercises.md) · [100 interview prompts](Interview.md) · [15 design problems](Design.md)

Use the [field guide](FieldGuide.md) for worked examples, analytical SQL practice and performance experiments. The [validation record](Validation.md) documents the tested build and known limits.

## How to run an investigation

1. Read the brief. Write the suspected user impact, an alternative explanation and a fact that would disprove each.
2. In **Logs**, compare one control and one impaired request. Select a log, quote a `field=value` pair from its message and explain why it matters. Capture its trace ID.
3. In **Metrics**, select a point and give its full metric name or exact displayed value in your finding. Compare at least two requests and give the unit. Distinguish a measured gauge from an estimate.
4. In **Traces**, follow matching IDs and parent links. Select the span supporting or challenging your claim. Include its operation name, displayed duration in milliseconds or full span ID in the finding. Compare elapsed time with the surrounding operation. Overlapping child times can add up to more than the parent's duration.
5. Write three separate findings, each at least 12 characters. Name the suspected mechanism and user impact in a hypothesis of at least 30 characters. Include a mitigation, a falsifier and how you would confirm recovery.
6. Submit the diagnosis. The server validates the cited evidence IDs and types, checks each finding for a matching detail and looks for a case-specific phrase in the hypothesis. This heuristic cannot judge complete reasoning. A sound answer with unfamiliar wording may need a more precise mechanism. Compare your claim against the debrief and score it with the rubric below.
7. Reproduce the fault, change one control, rerun and document the outcome. Use a new project for a clean attempt. A new project has independent progress, with the same recorded signals.

The matcher accepts variations in capitalization, separators and number formatting. For a log containing `items=12`, either “The request included 12 items” or “The log showed items=12” supplies the matching detail. A count of 120 does not match 12. A trace ID can help you correlate the signals, but it cannot replace the required detail in each note.

If stuck, first group by trace ID. In **Metrics** or **Traces**, use **Only show the selected log’s trace** to narrow the list. Next compare successful and impaired requests at the same operation. Finally count child calls, compare total wait and inspect which resource remains elevated after the request finishes. Stop there and record your best hypothesis before opening implementation files.

### Self-review

Award two points per item for a specific, verifiable answer, one for an incomplete observation and zero for omission.

| Criterion | Evidence for full credit |
| --- | --- |
| Impact | Identifies the affected operation, scope and comparison window |
| Correlation | Links a log, metric and span by trace or a defensible time and service match |
| Causality | Explains the mechanism and gives one observable fact that could disprove it |
| Mitigation | States the least disruptive immediate control, risk and rollback condition |
| Recovery | Defines a measurable recovery signal, observation period and follow-up owner |

Aim for 8/10 and no zero. Keep the submitted report as your original reasoning. Record corrections separately in the [report template](Report.md).

## What the observations mean

The collection contains 30 lab runs, each with five measured traces after an excluded warm-up. Two independent HTTP applications run on ephemeral loopback ports in one .NET process. A storefront generates W3C context and makes a real HTTP call to a worker. The worker parses the header, adds its own span and records measured child work. The collector-facing export uses OTLP/HTTP JSON, including trace-linked logs and gauge exemplars.

For each recording the first request is a baseline, the next three exercise a fault and the final request uses reset state. Intermittent cases can succeed during the affected period. A restart may discard unfinished work. The final request only demonstrates a fresh control. It does not prove that queued items were safely delivered. A recording shifts each trace onto a one-minute grid while retaining observed durations and offsets inside that trace. The first trace is five minutes before the reference point. Live exports retain the original wall clock.

The measurements represent synthetic requests. Memory gauges count deliberately retained payload bytes, excluding general heap overhead. SQL reads execute against a private in-memory SQLite database with an added 5 ms simulated network hop per read. Named downstream dependencies run as timed local work. Cancellation and opposite lock acquisition use real asynchronous waits. A watchdog bounds the lock cycle. Queues hold actual work items and process a fixed allowance per cycle. Some downstream statuses are injected by deterministic route choices. No customer data, credentials, production dependency or external notification is required.

## Reproduce and test

From the repository root, use .NET 10 and Node 22 or newer.

```powershell
dotnet build Labs/Demo -c Release
dotnet run --project Labs/Demo -c Release --no-build -- --self-test
node Labs/validate.mjs
```

The self-test runs every scenario and posts all three signal types to a loopback test receiver. The Node check verifies the curriculum counts, case uniqueness, valid span ancestry, trace-linked metrics and logs, and replay timestamps.

To test the actual Pulse intake and grading workflow, build the server and run the isolated integration check. It uses a temporary local store, an ephemeral loopback port and a private copy of the server build. The test checks that unopened cases have no answers, generic or mismatched findings fail, varied citations work, one complete submission unlocks only its own solution, and a fresh export is searchable across all three signals.

```powershell
dotnet build Server -c Release
node Labs/validate.mjs --integration
```

With Pulse running, send a live case or all 30 to the configured project. Live exports add new telemetry and may trigger configured alert policies. Use a dedicated test project with local-only notification routes.

```powershell
dotnet run --project Labs/Demo -c Release --no-build -- --case 1
dotnet run --project Labs/Demo -c Release --no-build -- --all
```

The defaults are `PULSE_URL=http://localhost:5080` and `PULSE_PROJECT=prod`. Override the latter with the ID of an existing test project. When authentication is enabled, supply `PULSE_TOKEN` through the process environment. Only point the exporter at a trusted Pulse or collector endpoint. Exports use the three standard `/v1` OTLP HTTP paths and fail on HTTP errors or partial rejections.

### Maintaining the recordings

Run this only in an isolated development checkout with fresh lab progress. Re-recording changes trace IDs and evidence keys. Existing reports may refer to older recordings. Preserve the corresponding fixture with any report you need to audit.

```powershell
dotnet run --project Labs/Demo -c Release --no-build -- --record Labs/cases.json
node Labs/validate.mjs
dotnet build Server -c Release
node Labs/validate.mjs --integration
```

The generated case archive contains private debriefs. Serve it only through the gated API. Archive the fixture outside any static web directory. Keep a stable fixture per training cohort.
