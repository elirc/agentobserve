# Engineering incident reports

These reports document issues observed while developing Pulse. The learning scenarios have separate [investigation forms](../Labs/Report.md) and in-app debriefs. No training answers appear here.

## INC-001 · Cold-start replay created a second row

**State** Resolved during local validation on December 18, 2026. The affected data was synthetic and confined to a disposable profile.

**Impact** A repeated log submitted immediately after process startup returned an accepted count of one twice. The smoke test stopped before exercising the remaining lifecycle checks. Such duplication could overstate a log-count alert.

**Timeline** The ingestion contract suite first caught inconsistent retry behavior under host load. A separate HTTP run against the earlier build reproduced the symptom with gzip and uncompressed forms of the same JSON export. The failing assertion expected zero for the second request. The updated engine passed the same test, then passed restart verification.

**Evidence and mechanism** Event identity is computed from sanitized fields. The earlier regular expression had a wall-clock timeout and masked a whole field when it expired. On a cold, contended host an initial pass and a warm retry could canonicalize the same text differently. The retry had a different digest. This was an admission problem upstream of the database. The test does not imply that every replay remains idempotent beyond the finite history.

**Correction** Replace the timed matcher with non-backtracking matching. Keep the sensitive-key filter, input bounds and canonical tag order. Repeat the [telemetry tests](../Bench/Checks.cs), [API replay test](../tests/smoke.mjs) and [short storage check](../Bench/final-smoke.jsonl). The earlier large-run numbers remain labeled by their measured build.

**Follow-up** The ingestion owner should add a repeated cold-boot fixture under CPU contention, assert equality across all redacted fields and alert on changes in rejection reasons. The cost of sanitization needs a profile with longer mixed-content strings.

## INC-002 · Producer burst exhausted the pending queue

**State** Recovered in the induced benchmark. No durable data loss after retry.

**Impact** A burst of 64 concurrent batches of 256 events offered 16,384 events. Forty-eight batches covering 12,288 events were initially refused. A fire-and-forget client would have discarded 75% of this burst.

**Timeline** Producers offered concurrent requests to the component queue. The admitted portion drained in 378.838 ms. Retrying rejected batches serially took 281.824 ms. The final query counted 16,384 committed events. See the [machine-readable record](../Bench/ten-million.jsonl).

**Cause** Concurrent arrivals outpaced the single serial consumer. The bounded channel deliberately protected memory. A queue rejection showed demand above the instantaneous drain rate. It did not establish database unavailability.

**Response** Preserve event identity, reduce concurrency, bound the exporter retry buffer and add jitter. Track the oldest retry and accepted rate alongside the rejected batch count. Verify unique events after the drain. Do not enlarge queues until the memory cost per event and sustained drain capacity are measured.

**Follow-up** The SRE owner should rerun the exercise with a real Collector under broker interruption, compare request latency and final unique counts, and retain the results alongside the distributed [failure drills](../Infra/docs/runbook.md).
