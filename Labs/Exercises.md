# Fifty coding exercises

Use an isolated project and synthetic traffic. Each exercise ends with a runnable test or measurement. Keep migrations, the command, a small input, the expected result and one failure observed before the fix. For SQL, identify the backend, adapt column names to its schema and include the query plan. For timing work, record machine limits, sample counts and the distribution across three repetitions.

## Model, ingestion and privacy

1. **Normalize time.** Implement an OTLP Unix-nanoseconds to Unix-milliseconds converter using integers. Test the millisecond boundary, malformed strings and the maximum representable timestamp your store accepts.
2. **Correlate signals.** Build a typed object that relates one trace, a log and a metric exemplar. Reject a cross-project match even when both projects deliberately share a trace ID.
3. **Propagate context.** Instrument a third HTTP hop in the demo. Verify one trace ID, three unique span IDs and correct parent links after two concurrent requests with distinct headers.
4. **Recover malformed context.** Inject an all-zero parent ID, malformed flags and a missing header into an isolated handler. Start a valid new trace on invalid input and add a bounded rejection counter.
5. **Protect inputs.** Seed a fake bearer value, a query parameter and a nested password field. Write a redaction test that inspects the sanitized batch, logs, queue and stored record for the canary string.
6. **Constrain payloads.** Add streamed decompression accounting. A tiny compressed body expanding beyond the configured cap must fail before creating a batch. Verify ordinary gzip input still succeeds.
7. **Retry without duplicates.** Replay a batch after its first acknowledgement is deliberately lost. Assert only one copy of each event is visible and two projects can use the same event ID.
8. **Enforce tenant scope.** Create a two-project integration fixture. Query mixed time windows, trace links, summaries and exports. Assert each returns only authorized records and unknown projects fail closed.

## Queries, storage and dashboards

9. **Search literal text.** Add a test covering quotes, wildcard characters, Unicode and an empty string. Parameterize the query and document whether the wildcard is literal or intentional.
10. **Page consistently.** Create 137 records at one timestamp. Implement keyset pagination with a deterministic tie-breaker. Verify complete, disjoint pages of size 25 while newer records arrive.
11. **Extract structured fields.** Normalize HTTP status into a numeric dimension and preserve absent values as unknown. Compare counts for absent, zero, 200 and 503.
12. **Bucket time.** Aggregate a gauge into five-minute UTC windows with half-open boundaries. Test an event just before, exactly at and just after the transition.
13. **Detect counter resets.** Convert readings 8, 13, 2, 9 into nonnegative deltas under a reset-to-zero assumption. Report how gaps and unknown starting values affect confidence.
14. **Merge histograms.** Combine compatible bucket counts across two workers and estimate p95 from the cumulative distribution. Reject incompatible bounds and compare with raw fixture values.
15. **Prove a percentile trap.** Generate one worker with 100 fast samples and another with two slow ones. Compare a merged p95 against the mean of per-worker p95s and explain the discrepancy.
16. **Display gaps honestly.** Write a React component with loading, empty, missing-interval, zero and failed-query states. Include keyboard navigation and an accessible text summary test.
17. **Bound a query builder.** Translate an allowlisted aggregation, signal, service and window into a request. Reject arbitrary SQL fragments and prevent the same click from dispatching two queries.
18. **Save dashboard revisions.** Persist named widgets and a revision. Simulate two editors and reject a stale save without discarding either user's draft.
19. **Compare sort keys.** Load equal ClickHouse datasets sorted by project/time and project/service/time. Capture rows read, bytes and latency for a project-wide query and a service filter.
20. **Design retention boundaries.** Seed records one millisecond either side of a tenant cutoff. Run cleanup twice. Verify idempotence, boundary semantics and preservation of the second tenant.
21. **Validate rollups.** Implement count, sum and max states for minute windows. Merge them into hours, insert one late event and reconcile with a raw scan.

## Traces and incident analysis

22. **Assemble a trace.** Build a span forest from unordered rows. Render missing parents separately. A cycle and duplicate ID must produce bounded diagnostics without hanging the renderer.
23. **Measure overlap.** Subtract the union of child intervals from their parent's elapsed time. Test children fully contained, overlapping, adjacent and extending past the parent.
24. **Estimate the critical path.** Compare a sequential dependency chain and a parallel pair with equal total child time. Report wall time, the slow branch and the uncertainty when a child is missing.
25. **Construct a service graph.** Convert parent-child links into directed cross-service edges. Exclude same-service calls. Test repeated edges, errors, partial traces and tenant isolation.
26. **Sample consistently.** Implement a deterministic trace-level probability decision. Over 50,000 synthetic trace IDs, verify all spans of each trace agree and report observed retention at 10%.
27. **Trace a queue.** Propagate producer context into a consumer and carry a link through a two-message batch. Demonstrate the distinction between enqueue time, wait time and work time.
28. **Compare releases.** Generate old and new versions serving unequal traffic. Compute requests and failed requests for each before comparing rates. Include the sample size and mark no-traffic cohorts.
29. **Preserve incident evidence.** Build a report exporter containing a time window, bounded evidence IDs, sanitized snippets, hypothesis and follow-up owner. Test access after raw data expires.
30. **Test a hypothesis.** Write a replay test using one completed investigation. Change a suspected control, keep load fixed and capture a metric, trace and log that would falsify your proposed cause.

## Reliability, routing and capacity

31. **Specify an SLI.** Define eligible HTTP requests in code. With 990 good, 10 failed and 12 excluded probes, assert the measured ratio is 99%. Return unknown for zero eligible requests.
32. **Track a budget.** At a 99.9% objective and 100,000 eligible requests, calculate remaining budget after 40, 100 and 120 failures. Preserve overspend and avoid floating-point rounding of integer counts.
33. **Compute burn.** Divide the observed bad fraction by the allowed bad fraction. Test no traffic, a 100% objective, zero errors and a 1% error rate at a 99.9% target.
34. **Join windows.** Implement short and long burn conditions with minimum samples. Show one brief spike that does not page and a sustained issue that does.
35. **Model alert state.** Drive pending, firing and resolved transitions with a fake clock. Verify one firing notification for repeated evaluations and define what missing data does.
36. **Route notifications.** Match by project, service and priority. Use a local recording sink. Simulate an unavailable primary and verify bounded retries, a fallback and an audit trail.
37. **Acknowledge once.** Race two acknowledgements on one incident version. Persist one winning transition, return a conflict for the other and preserve both actors' visible outcomes.
38. **Limit fan-out.** Implement a fixed-size evaluator worker pool. Instrument in-flight checks under 500 slow policies. Ensure one tenant cannot occupy every worker indefinitely.
39. **Use backpressure.** Bound a channel by events and track bytes separately. Slow the consumer. Measure rejection latency, peak memory and time to drain under a fivefold burst.
40. **Tune batching.** Flush on whichever arrives first among age, bytes and record count. Test low traffic, large individual records and shutdown with a nonempty batch.
41. **Budget cardinality.** Compare stable service labels with unique user labels. Enforce a per-project series cap, record dropped points and verify known series still progress.
42. **Calculate capacity.** Build a CLI accepting events per second, bytes per event, retention, compression, copies and free-space reserve. Verify units and monotonicity when each assumption changes.
43. **Reconcile usage.** Compare accepted, rejected, sampled, queued and persisted totals over a closed batch. Define the accounting boundary so redelivery and retries cannot double-bill.
44. **Profile allocation.** Run two identical demo workloads with a .NET allocation profiler or counters. Rank allocation sites and distinguish cumulative allocated bytes from live retained bytes.
45. **Set a recovery timer.** Disable a local sink, enqueue a known batch, restore service and measure time from restoration until every accepted unique ID is searchable.

## Fault laboratory

Complete the relevant investigation blind first. Work on a local copy of the demo after recording your diagnosis.

46. **Eliminate retained work.** Change one lifetime policy and run 100 bounded cycles. Verify a stable live-object count after warm-up and no missing outputs.
47. **Batch data access.** Replace one list handler's per-row SQL calls with a bounded set-based operation. Compare statement count and returned rows for sizes 1, 5 and 9.
48. **Bound dependency waits.** Add a parent deadline, propagate remaining time and stop work on cancellation. Verify that one slow dependency cannot consume the next request's budget.
49. **Break a wait cycle.** Define one resource acquisition order and release in reverse inside finally blocks. Make 100 opposing operations terminate under a timeout, including cancellation.
50. **Survive a burst and partial failure.** Combine a bounded consumer queue with an intermittent dependency. Use stable request IDs and capped retries. Reconcile unique completions, dead letters, rejected admissions and final depth.
