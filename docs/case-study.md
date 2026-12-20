# Pulse | What ten million synthetic events taught us about telemetry ingestion

A checkout team sees an error spike after a release. A useful observability tool should carry an engineer from a rate change to the service, a failed request, the operation consuming its time and a release worth investigating. It should also tell that engineer when its own measurements may be incomplete.

Pulse is an engineering lab for that workflow. It joins structured logs, metric exemplars and spans, then uses the same event model for dashboards, policies and service objectives. Thirty recorded failures give learners a way to practice while keeping each debrief behind an evidence submission.

## A measurable starting point

The workstation could run .NET and Node. It could not run the container stack. We built a local storage adapter using SQLite, indexed by project, signal and time, with compressed batches as values. The distributed adapter buffers through Kafka, writes ClickHouse and uses PostgreSQL for control state. Both adapters accept the same sanitized samples.

We separated three questions. How many synthetic events can a generator produce? How quickly can the normalized pipeline commit them? What happens when the client actually sends OTLP over HTTP?

| Experiment | Observed result | What it measures |
|---|---:|---|
| 10M-event OTLP corpus | 118.272 s | Template expansion and whole-file gzip |
| 10M acknowledged normalized events | 23,078 events/s | Sample construction, sanitation, admission, queue, gzip and local commit |
| 100k events over loopback HTTP | 4,560 and 7,389 events/s in two Release runs, 3,862 in Debug | Sequential gzip OTLP client, network stack, decoding and local persistence |

The [follow-up Release run](../Bench/polish-http.jsonl) included updated admission counters and OTLP partial responses. The host load also varied, so attributing the difference to those changes would require a controlled comparison. The component and HTTP experiments used different event distributions and batch sizes. Subtracting their throughput would be a poor estimate of HTTP overhead. A controlled transport comparison would replay identical normalized samples and encoded envelopes at fixed concurrency in the same build.

## The cost of a label

At fixed accepted volume, increasing the number of metric series from 50 to 10,000 pushed median write time from 623 ms to 1,047 ms. Throughput fell about 40.5%. Payload size grew 47.7%. Four measured pairs were sufficient to justify a guardrail for the lab. They are a small sample for forecasting operating expenses.

Putting a unique request ID on a metric makes every request part of a different time series. An exemplar can carry that ID while keeping the metric dimensions stable. The next question for an instrumentation review is which labels help someone make a decision. A region, outcome and route template are usually easier to justify than a raw URL.

## Acknowledgment is a product decision

During a 16,384-event burst, three out of four offered batches encountered backpressure. Retrying recovered all events. A request handler that always answered success before a durable write could hide an equivalent failure until an engineer needed the missing trace. Pulse acknowledges a local commit or broker write and reports overload to exporters. Broker acceptance still leaves a visibility interval before ClickHouse can answer a query. A successful OTLP response can also report a partial rejection when a new metric series exceeds the hourly cap. Pulse counts each refused histogram once at the wire boundary and counts the corresponding normalized rows separately in Usage.

One defect illustrated a less obvious interaction. A time-limited sanitizer could mask more text under contention than on a warm retry. An identity derived from that sanitized text then changed. A deterministic matcher and a replay test addressed the defect. The [incident report](incidents.md) explains how the regression surfaced.

## What the evidence supports

The 10M component run consumed 283.781 CPU-seconds over 433.319 seconds and peaked at 76.2 MiB resident memory. Stored payloads occupied 121.4 MB with estimated 18.94× compression. The repetitive dataset had only four metric series. It is an optimistic example for sizing. Over 40 measured queries each, 60-second log search p95 was 162 ms and metric aggregation p95 was 380 ms. A separate process-exit drill recovered all 5,000 acknowledged events from the local WAL in 707 ms through verification.

The next experiment is a disposable distributed trial with variable message entropy, delayed data, mixed read/write traffic and an interrupted consumer. It should track time from emitter to search, unique committed counts, replica cost and the age of the oldest unprocessed record. The current figures describe a workstation. The [methods and raw results](../Bench/README.md) and [distributed validation record](../Infra/docs/validation.md) make that boundary reproducible.
