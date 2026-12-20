# On-call guide

The default project is a synthetic training environment. The engine's own failure can make its telemetry disappear. Keep a separate observation path such as client export errors and an independent host health probe. Use UTC in incident notes and record the local display offset.

## First five minutes

1. Check `GET /health`, the last successful export and whether the Overview timestamp advances. Inspect the project and time window. Verify the search path with a known synthetic request from the [demo](../Labs/README.md).
2. Establish user impact. Compare request rate, failed fraction and latency by service. Pause refresh while capturing evidence. Do not infer recovery from a drop in traffic.
3. In Logs, filter by service and ERROR. Record a timestamp, operation and trace ID. Inspect the waterfall and the matching metric exemplar. Compare one successful trace for the same route. A gap may indicate sampling, lost context, clock skew or a truncated query.
4. Check Deployments. Compare the ten-minute periods on each side and inspect a service unaffected by that change. List two alternative explanations before recommending rollback.
5. Open or update an incident. Record priority, owner, affected population, mitigation, time of next update and a measurable recovery test. Keep shared notes synthetic.

## Intake overload

**Symptoms** include 429, growing consumer lag, export timeouts or fewer committed rows than expected. Separate limits by trying one tiny valid export. A 400 or 415 needs payload correction. A 429 requires waiting. A 503 indicates a transient service dependency or failed write.

In **Usage**, compare pending batches and estimated queue memory with their limits. Record the change in committed, duplicate, sampled, series-limit, backpressured and failed counts. These counters reset at process start and include all projects. A successful OTLP HTTP status can include rejected metric points. Inspect `partialSuccess` for the input-point count and reduce label cardinality before resending.

Honor Retry-After with jitter. Preserve identifiers and timestamps. Limit client buffers, reduce concurrent exporters and batch more effectively within decoded limits. If logs dominate, reduce repetitive low-value events at the emitter. If the problem affects one metric family, remove request identifiers and raw paths from attributes. Keep them in logs and exemplars. Trace sampling does not reduce metrics. Measure accepted count, drain rate, retries and end-to-end age before restoring volume.

## Slow or empty queries

Check project, signal, service spelling, URL time bounds and retention before touching storage. Try a one-minute query followed by the same query over 15 minutes. Compare the result count and p95 across multiple runs. Rare substrings require scanning many local blocks. A high-cardinality group can crowd out older results. Narrow the query and inspect the raw points. Confusing counter resets with negative traffic requires correcting aggregation.

On a desktop, compare Usage process memory and CPU time against wall clock. Capture a short CPU profile with `dotnet-trace collect --process-id <pid> --duration 00:00:30` if the tool is installed. Inspect JSON decode, gzip, regex, GC and SQLite commit frames separately. Record the runtime and load, then rerun an identical test with one changed variable. For the distributed path, follow the [cluster runbook](../Infra/docs/runbook.md).

## Notification failure or noisy paging

Check the enabled flag, exact metric name, service, threshold, lookback, last value and last check. Alert evaluation uses the server clock. For a burn rule, compare both burn multiples to the threshold. Check whether traffic reached both windows and whether either query hit the group cap. No data retains the firing state. Check Alerts → Notification history. An in-app destination requires no network. An external destination needs a configured HTTPS environment variable at startup. Inspect the receiver by notice ID without printing credentials. A timeout after a successful receiver write can cause a duplicate.

After five failed attempts, verify receiver history and handle any missed page via the established human process. Fix the configured receiver, then select **Retry** for the failed notification and confirm its destination. The notice ID stays the same. Confirm one receiver-side action for that ID and record the result on the incident. Acknowledging in the incident timeline records ownership. Monitor the next good window, then resolve. For a noisy policy, record the false-positive window before pausing. Replay it against a proposed threshold alongside an actual outage.

## Disk pressure and recovery

1. Read Usage, retention settings and host disk consumption. Event payload size excludes SQLite WAL, indexes, backups and working files. Stop the synthetic emitter if capacity is exhausted. Do not remove a live database, WAL or shared-memory file.
2. For a standalone backup, stop the Pulse host gracefully, copy the **whole** data directory to a new private location and preserve the original. Avoid copying a live DB one file at a time. For cluster state use database-native snapshots and the distributed runbook.
3. Restore to a separate directory and assign `PULSE_DATA` to the copy. Set `PULSE_SEED=0` and a spare loopback port using `ASPNETCORE_URLS`. Compare event totals, workspace names, latest trace IDs, open incidents and retained windows. Check that no external webhook variables are active in the recovery process.
4. Reconcile accepted batches with data visible through the restored API. Redeliver missing data from the synthetic producer if available. The standalone deduplication window is in memory. Replaying committed data after restart can add duplicates.
5. Record recovery time, missing data, duplicate count, safety margin and the first successful fresh canary. Retention changes expire history and can invalidate evidence. Review the evidence and preserve a restorable copy before shortening windows.

## Practice drill and closure

Run `node tests/smoke.mjs` with an existing Debug build on a free test port. This starts its own host, verifies a policy crossing and restarts only that process. Use `dotnet run --project Bench -c Release -- --recover` to exercise a separate SQLite WAL failure. Rehearse one [training investigation](../Labs/Curriculum.md) without opening solution files. Write up the event with the [report form](../Labs/Report.md). Assign follow-ups and specify the experiment that will close each one. Keep logs free of real identifiers.
