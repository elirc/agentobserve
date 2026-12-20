# Pulse field guide

Practice on an isolated project with synthetic data. These worked examples use a separate toy workload. They do not identify the cause of any incident in the lab.

## 1. Carry a request through services

A trace identifies one operation across process boundaries. A span identifies one unit of work inside it. A parent link names the caller's span. On an HTTP call, the sender injects W3C `traceparent` into the request and the receiver creates a child. The child keeps the trace ID and gets its own span ID. Put these IDs on logs and metric exemplars so the operator can move from an aggregate to a representative request.

```text
00-11111111111111111111111111111111-2222222222222222-01
```

Here the fields encode the version, trace ID, caller span ID and trace flags. A downstream service creating span `3333333333333333` should record `2222222222222222` as its parent. It should propagate its own ID on the next outbound call. Tenant authorization must come from the trusted request context. A correlation header can be supplied by a client.

**Try it.** In a live demo trace, sketch the root, its worker and a child. Search for a log with that trace ID. Verify whether a metric exemplar points at the worker or its child. Explain where an independent timer would start a new trace.

## 2. Investigate the user journey first

Begin with a bounded question. For example, how many successful submissions completed within 500 ms over the last ten minutes, compared with the previous ten? Record the project, operation, version, window and sample count. Narrow by service and route, then open one slow trace and one ordinary trace in the same cohort.

Suppose a 210 ms root has children covering 10–140 ms and 100–180 ms. The children cover 170 ms of the root's timeline after merging the overlap. The remaining 40 ms may include application work, scheduling and missing instrumentation. The figures alone cannot distinguish them. Compare CPU samples and missing spans before choosing an optimization.

**Try it.** Name the smallest reversible action that contains impact. State the observation that would cause you to undo it.

## 3. Use SQL to test a claim

Run `python Labs/queries.py` using Python 3.10 or newer. It creates a disposable in-memory database and checks three results on 201 synthetic rows. The first query compares availability by minute using root spans. The second calculates nearest-rank p95. The third joins child to parent within project and trace. The fixture deliberately reuses an ID in another project.

The first minute has 59 of 60 successful requests and the next has 39 of 40. Combine counts to obtain 98 of 100. An unweighted mean of minute percentages gives about 97.92%, overweighting the quieter minute. For p95, the rank among 100 observations is 95. The root durations from 100 through 199 ms produce 194 ms.

For a trusted local Pulse database containing synthetic data, use a short window. The script reads compressed blocks in read-only mode and materializes a bounded projection in memory. It never opens the cluster store.

```powershell
$end = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
python Labs/queries.py --database Server/.pulse/events.db --project prod --from-ms ($end - 300000) --to-ms $end
```

Use the actual local database path if `PULSE_DATA` or the working directory differs. The learner query treats error severity as a failed root and all other severities as good. Production objectives need explicit eligibility. Traces crossing a query boundary can lose a parent in the bounded projection. Sampling can also bias the result.

**Try it.** Remove project matching from the join in a scratch copy and explain why the fixture catches the error. Compare execution plans with and without the ancestry index.

## 4. Predict the scan before running it

Derive the most common predicates from query history. When tenant, service and time are constrained, a matching sort-key prefix in a column store can skip unrelated ranges. If only tenant and time are constrained, placing service in the middle can reduce skipping. A date partition makes lifecycle operations easier while the sorting key controls locality inside a partition. Excessively many tiny partitions increase metadata and merge work.

The local Pulse store indexes project, signal and time over compressed blocks. A service-only predicate still requires decoding candidate blocks. In ClickHouse, projecting only service, timestamp and duration avoids reading a large message column. Compare records read and bytes scanned on the same dataset before changing a key.

**Try it.** Record a query's result count, physical bytes read and wall time at two window sizes. Keep caching conditions fixed.

## 5. Bound pressure in bytes and time

Suppose arrivals reach 30,000 events/s for 12 seconds while the consumer manages 20,000/s. Excess work is 120,000 events. At 700 decoded bytes each, the payload alone occupies 84 MB. Object overhead, decompression buffers and concurrent batches increase the actual peak. A 64 MiB queue cannot absorb that burst. Bound admission, return an actionable retry response, use jitter and measure rejected work.

If arrival returns to 12,000/s, the net drain rate is 8,000/s. Clearing 120,000 events requires 15 seconds at that steady rate. If service capacity stays below arrival, the queue cannot recover without a change.

**Try it.** Run the same event count with payload sizes of 100 and 1,000 bytes. Measure queue depth in bytes and records. State which threshold triggers first.

## 6. Define a budget around an operation

Choose a success criterion a user can recognize. An availability objective of 99.9% across 250,000 eligible operations allows 250 bad operations. After 80 failures, 170 remain. Over a shorter window, an error fraction of 0.006 consumes budget at six times the allowed rate. The time to exhaustion depends on future volume and how old observations leave the rolling window.

Use an independent, unsampled request counter for the denominator when available. Distinguish no requests from missing telemetry. Count one logical operation only once if retries happen internally and the objective measures final user outcome.

**Try it.** Write the eligibility rule for one API. Define handling for timeouts, health probes and client cancellations before examining the result.

## 7. Estimate capacity and review uncertainty

For 12,000 events/s averaging 200 compressed bytes, one day is 207.36 GB in decimal units. Seven days with two copies requires 2,903.04 GB before indexes, temporary merge space and backups. Keeping 25% of the physical capacity free requires dividing by 0.75, giving 3,870.72 GB before those other costs. Network compression, stored payload compression and physical database size have different denominators.

Series also cost memory. Twenty services, twelve regions and five status groups allow up to 1,200 combinations. Adding a unique request ID changes how many series can be active even when the point rate stays constant. Preserve request detail in logs or exemplars and measure the number of active series.

**Try it.** Build a low, expected and peak forecast. Name the assumption that most changes the purchase or retention decision.

## 8. Profile one bottleneck at a time

Hold workload, duration, concurrency, seed and machine limits constant. Record CPU seconds per million accepted events, peak process memory, managed heap after comparable collections, rejected work and p95. Use a CPU sampling profile when runnable CPU is high, a wait profile when elapsed time dominates and an allocation or heap comparison when live memory grows.

For a long-running isolated .NET test process with the diagnostic tools installed, use `dotnet-counters monitor --process-id <pid> --counters System.Runtime` for a first pass. Use `dotnet-trace collect --process-id <pid> --duration 00:00:20` to capture a bounded trace. Profiles may include sensitive data. Work with synthetic inputs and keep profiles out of public artifacts.

**Try it.** Identify the largest allocation source. Predict the impact of removing half its allocations and compare the live heap after re-running. High allocation rate alone cannot establish a leak.

## 9. Separate cause from coincidence

A deployment and a new error spike can share a timestamp because both occur during a traffic shift. Compare old and new releases on the same route, region and time window. Ask what else changed, compare sample sizes and state a falsifier. If the older release shows the same error under the same conditions, investigate the shared dependency.

Record three separate findings. Identify the triggering change, the condition that allowed it to affect users and the missing detection or containment mechanism. Assign corrective actions to systems and owners. A person clicking a release button is insufficient as a technical explanation.

**Try it.** Write a counterfactual prediction and replay a bounded workload with just one variable changed.

## 10. Page for a clear action

A page should name the user impact, scope, evidence links, immediate action and recovery signal. Choose thresholds from an objective and a response horizon. A high error rate across both a long and a short window can show significant and ongoing impact. A separate data-freshness check catches silent observability failures.

Example exercise policy for a 99.9% objective with reasonably steady traffic consists of a one-hour burn above 10 and a five-minute burn above 10, with adequate eligible samples in both. This implies error fractions above 1%. Calibrate the sample floors and windows against history. This is a design exercise beyond a basic threshold rule.

**Try it.** Replay a one-minute spike, a sustained failure, missing data and ten consecutive equally bad checks. Require distinct behavior for insufficient evidence, active impact and recovery. Verify that repeated checks do not produce duplicate pages.
