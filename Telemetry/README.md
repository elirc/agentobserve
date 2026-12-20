# Telemetry engine

The API chooses an `IStore`. Every HTTP export crosses the same decode, sanitization, admission and acknowledgment boundaries.

1. **Decode.** The API supplies a project derived from request authorization, a signal and an HTTP body. Up to four decoders read optional gzip with a 4 MiB decompressed limit. OTLP JSON hex IDs are normalized to ProtoJSON byte representation. Both encodings use the [OpenTelemetry v1.7.0 schemas](https://github.com/open-telemetry/opentelemetry-proto/tree/v1.7.0) vendored under `proto/` with their Apache 2.0 license.
2. **Sanitize.** Map resource service name, structured attributes, trace context, severity and signal value into `Sample`. Mask common credentials and personal identifiers in keys and text. Drop excess keys, mask unrecognized binary or nested attribute values, truncate text and reject nonfinite numbers. Allow at most 32 attributes, 96 characters per key, 256 per value and 2,048 per message. Input timestamps are Unix milliseconds in 1970–2099. Source and Collector allowlists should guard sensitive workloads. Pattern matching cannot guarantee arbitrary text is safe. Run these labs only with synthetic data.
3. **Admit.** A bounded channel holds 16 pending batches, up to 2,048 normalized rows each and 32 MiB of estimated decoded rows across queued and in-flight writes. JSON object overhead and decoder buffers are additional. At capacity the caller gets `-1` immediately and should retry with jitter. One writer awaits the store, then completes the request. Store errors undo provisional series and dedup entries.
4. **Control cardinality.** A metric series is the service, metric name and ordinally sorted tags within one project. During each UTC clock hour the process admits 10,000 unique series per project and 50,000 across projects. Known series continue. Excess series are dropped. Quotas reset on restart or hour change. Deployment-wide limits need shared coordination or consistent routing.
5. **Sample and deduplicate.** `PULSE_TRACE_SAMPLE_RATE` in [0,1] defaults to 1 and hashes the whole trace ID to make one decision across spans. Logs and metrics remain. SHA-256 of normalized event fields and ordered tags suppresses repeat delivery within a rolling 50,000-event process cache. Millisecond timestamps can coalesce truly identical events. Restarts and older retries can duplicate local rows. This does not give exactly-once delivery.

## Intake responses and counters

The HTTP API reports the admitted normalized row count in `x-pulse-accepted`. If a metric point would exceed a series cap, the HTTP 200 response includes [OTLP partial success](https://opentelemetry.io/docs/specs/otlp/#partial-success) in the request's encoding. The JSON field `partialSuccess.rejectedDataPoints` is a decimal string. Protobuf uses the equivalent int64 field. A histogram whose derived series do not all fit consumes no new slots and counts as one rejected input point. Reduce label cardinality before the next export. Retrying an already acknowledged partial export is inappropriate.

Deduplication and sampling are intentional processing decisions and produce no rejection warning. Full success returns an empty protobuf message or JSON object. Unsupported instruments and oversized expansions fail as a unit. Queue overload uses HTTP 429 and retry guidance.

`Pipeline.Snapshot()` reports process-wide observations since startup. Accepted, cardinality-rejected, sampled and duplicate totals count normalized rows after a successful batch, so one rejected histogram can add several rejected rows. Overload counts batches refused at the parser, channel or byte limit. Failed batches count errors during admission or persistence. Malformed input rejected by the decoder never enters these counters. Queue depth covers waiting batches. Estimated bytes include the in-flight write. The gauges and counters are read individually and may change during a snapshot.

## Signal mapping

- Logs use the resource's `service.name`, event name, record severity, body text and attributes. Key-value bodies contribute structured fields. Nested arrays and maps are masked. Logs without a source time use observed time or receive time.
- Spans carry start time, wall duration in milliseconds, status, operation, parent/child IDs and tags. Errors set severity to ERROR. Links and span events are outside the analytical model.
- Scalar gauges and sums store reported values, independent of temporality. The first exemplar contributes trace/span IDs. Interpret counter resets and delta versus cumulative exports before calculating rates. Explicit histograms expand into .count, available .sum/.min/.max, and cumulative .bucket points with an le label. A count of 2,048 applies **after** expansion. Exponential histograms and summaries are rejected. The local grouping key omits tags, so histogram buckets must be separated by bounds before computing a histogram quantile. Raw sample p95 does not estimate a histogram quantile.

## Embedded storage and query cost

SQLite uses one writer, WAL, FULL synchronous commits and independently opened readers. Each incoming batch is partitioned by project, kind and UTC day, then split into gzip JSON arrays of at most 1,024 rows. Time indexes prune blocks by project, signal and upper timestamp. Blocks whose lower timestamp exceeds the window are skipped. Text searches are case-insensitive substrings over service, name, message and tag keys/values. Matching rows reach a bounded newest-first heap. Sparse searches still decompress every block in the requested range. Keep time windows narrow.

Aggregation uses Unix-aligned buckets by service and name with exact count, errors, sum, mean and max. Nearest-rank p95 is exact through `min(4096, floor(2,000,000 / requestedLimit))` observations per bucket. Larger buckets use uniform reservoir sampling. Up to 20,000 newest groups survive. Ties at the final timestamp can omit some services. Sampling introduces run-to-run variation. Use count-based conditions near alert thresholds or validate with raw events.

Retention deletes expired blocks and rewrites mixed blocks in one transaction. Series expire at last observation. SQLite can reuse free pages. File size need not shrink after a purge. Usage counts compressed payload bytes separately from physical database, write-ahead log and metadata space.

## Verification

Run `dotnet run -c Release --project Bench -- --test` for the executable contract tests. See [the benchmark](../Bench/README.md) for capacity experiments and limitations.
