# Pulse distributed lab runbook

Use a disposable synthetic stack. Before interrupting it, confirm the Compose project name is `pulse` and the selected Docker context points at the lab. Record UTC timestamps and the request trace ID at each step. Never copy authorization headers, request bodies or secrets into the incident report.

## Loss of freshness or elevated ingestion latency

1. Run `python Infra/checks/smoke.py` with the current lab token. Compare sender time, HTTP acknowledgment time and first search visibility. A 429 indicates parser or admission pressure. A 503 can indicate a dependency outage. Retry transient errors with jitter while preserving event identity.
2. Inspect `docker compose -f Infra/compose.yaml ps` and `docker compose -f Infra/compose.yaml logs --tail=80 pulse collector`. Distinguish failed exports from accepted records waiting downstream.
3. Sample lag twice, 30 seconds apart.

```sh
docker compose -f Infra/compose.yaml exec kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server kafka:9092 --group pulse.clickhouse.v1 --describe
```

4. Kafka lag counts **records**, each of which may hold many events. For each partition compare produced records/s with committed records/s. Estimate drain seconds as lag divided by the excess commit rate. If this denominator is zero or negative, reduce generation first. Never reset offsets to hide lag.
5. Inspect ClickHouse using `docker compose -f Infra/compose.yaml exec clickhouse clickhouse-client --user pulse --database pulse --password` and provide the password interactively.

```sql
SELECT partition, count() AS parts, sum(rows) AS physical_rows,
       sum(bytes_on_disk) AS disk_bytes,
       sum(data_compressed_bytes) AS compressed,
       sum(data_uncompressed_bytes) AS original
FROM system.parts
WHERE active AND database = 'pulse' AND table = 'events'
GROUP BY partition ORDER BY partition DESC LIMIT 14;

SELECT project, kind, max(ts) AS newest_ms, count() AS logical_events
FROM pulse.events FINAL
WHERE ts >= toUnixTimestamp64Milli(now64(3)) - 300000
GROUP BY project, kind;

SELECT mutation_id, parts_to_do, is_done, latest_fail_reason
FROM system.mutations WHERE database = 'pulse' AND table = 'events'
ORDER BY create_time DESC LIMIT 10;
```

A sudden rise in small parts points to sparse or fragmented inserts. Verify request sizes and timestamps before changing merge capacity. High memory can arise from too many distinct series, broad scans or an oversized result. Narrow time and service filters, lower limits and sample only when trace loss is acceptable. Review per-query logs for rows read and query duration. Redact user-controlled filter text before sharing diagnostics.

## Controlled sink outage

1. Start with a passing smoke test and zero lag. Keep the API, broker and PostgreSQL running.
2. In a disposable lab, stop only the sink with `docker compose -f Infra/compose.yaml stop clickhouse`. Leave the API process running. Send a small fixed sequence of direct OTLP requests and count successful acknowledgments. Avoid restarting the API during this drill because it bootstraps schemas on startup.
3. Record the first sink retry, failing readiness response, broker offset growth and maximum lag. Keep the interruption below the smaller of 60 seconds or one quarter of estimated broker capacity. Stop generation before loss becomes likely.
4. Start ClickHouse with `docker compose -f Infra/compose.yaml start clickhouse`. Track visibility and committed offsets to recovery. Check that logical counts equal distinct admitted events. `FINAL` removes replay duplicates at query time. Compare recovery against the five-minute trial goal.
5. If a partition cannot advance despite healthy databases, collect the failing topic, partition and offset in a restricted incident record. A corrupt or incompatible Kafka record stops this consumer loop. Preserve a restricted copy, repair the reader or restore the compatible producer schema, then replay the original offset. Avoid skipping offsets. Offsets outside broker retention require restoration from a separate retained source.

## Metadata, cache or retention failure

- **PostgreSQL outage** blocks control changes, logical cutoff checks and sink progress. Restore database availability, verify the most recent workspace revision and cutoff rows, then restart the single API writer. Reconcile notifications by ID before retrying a dispatch that may have succeeded remotely.
- **Revision conflict** means another writer changed the workspace. Stop the extra instance, preserve snapshots and reload from the authoritative database. Never force a lower revision.
- **Redis outage** increases usage query load. Keep usage polling infrequent and restore the cache. A successful usage result can lag new ingestion by 15 seconds.
- **Delayed cleanup** requires checking `pulse_retention` cutoffs in PostgreSQL and pending ClickHouse mutations. A committed cutoff hides data even if physical deletion is delayed. New cutoffs do not affect archived backups. Track a separate expiry date for every backup.
- **Broker outage** blocks direct OTLP acknowledgments. Bound retries at the exporter and monitor rejected records. The Collector queue is memory-only and its retry window is two minutes. After an outage test replay with fixed IDs and confirm no duplicate logical samples.

## Recovery rehearsal and record

Back up PostgreSQL with a consistent snapshot and archive the corresponding ClickHouse backup metadata, schema version and broker offsets. Restore to a different namespace. Start the single API against that clean copy, verify retention boundaries before enabling traffic, replay from a conservative checkpoint and compare distinct counts, trace links, SLO numerators, incident timelines and outstanding notices. Backups, continuous archive and failover are operator-managed.

Record impact, detection, exact UTC timeline, confirming observations, competing hypotheses, mitigation, measured replay lag, time to steady service, missing or duplicate event counts and a named follow-up with a verification date. Mark any untested conclusion as a hypothesis.
