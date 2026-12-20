# Reproducible capacity experiments

## December 18 local baseline

[Ten million synthetic records](ten-million.jsonl) reached durable local storage in 433.319 seconds, or **23,078 events/s**. This result measures the normalized .NET pipeline and SQLite. See the workload definition below for the excluded stages.

| Measure | Observation |
| --- | ---: |
| CPU time and mean logical cores | 283.781 s, 0.655 cores |
| Peak process working set | 76.2 MiB |
| Database, WAL and shared memory at commit | 149,430,160 bytes |
| Disk after clean close and reopen | 146,243,584 bytes |
| Compressed event payloads | 121,447,148 bytes |
| Estimated uncompressed payloads | 2,300,599,800 bytes |
| Estimated payload compression | 18.943× |
| 60-second log search p50 / p95 | 60.631 / 162.350 ms |
| 60-second metric aggregate p50 / p95 | 192.395 / 379.715 ms |
| Clean reopen through first log | 149.131 ms |
| [Unclean reopen through full verification](recovery.jsonl), Debug build | 706.731 ms for 5,000 of 5,000 events |

The local store grew by roughly 14.3 MB per additional million rows across most checkpoints. This data set contained just four distinct metric series. The same compression and disk footprint are unlikely for diverse logs or a large series index.

**Burst recovery.** Of 64 concurrently offered 256-event batches, 48 encountered backpressure. The accepted batches drained in 378.838 ms. Retrying the remaining 12,288 events took another 281.824 ms. All 16,384 records reached storage. Producers need a bounded retry buffer and jitter. A client that discarded the backpressure signal would have lost 75% of this burst.

**Cardinality.** In the stress phase, 20,000 observations using 50 labels were committed in 1,127.034 ms. Offering 20,000 distinct identities took 1,210.039 ms, even though 10,000 were rejected by the cap. The limiter bounds index growth while paying the cost of parsing and hashing excess series. Avoid unbounded dimensions at instrumentation time.

The [matched cardinality experiment](pressure.jsonl) held accepted volume at 10,000 per trial. After one warm-up pair, four pairs alternated which cardinality ran first. The timer excludes data generation. Median write time rose from **623.123 ms at 50 series** to **1,047.152 ms at 10,000 series**, an increase of 68.0% and a throughput decline of 40.5%. Compressed payload grew from 72,343 to 106,830 bytes per trial, or 47.7%. The high-cardinality case uses longer labels and creates more series-index entries. Four trials on a shared host establish a direction for this workload, with substantial uncertainty about its magnitude elsewhere.

The independent [OTLP wire corpus experiment](corpus-evidence.jsonl) generated 6M log records, 2M spans and 2M gauge points across 30,000 OTLP requests. It took 118.272 seconds to write 1,604,420,000 bytes as 75,589,580 gzip bytes. The 21.225× ratio reflects whole-file compression and a repetitive example. The ignored corpus file is reproducible with the command below.

## Commands

### Loopback HTTP measurements

The [December 19 Release rerun](polish-http.jsonl) used the updated admission and accounting path. All 100,000 events were committed in 300 gzip requests over 13.534 seconds, or **7,389 events/s**. Export p95 was 99.56 ms. Search p95 was 16.202 ms and grouped metric p95 was 126.899 ms. The server consumed 17.969 CPU-seconds and ended at 122,601,472 resident bytes. The client compressed 16,043,900 bytes to 718,274 bytes. Stored blocks occupied 1,097,795 bytes. This single run on a shared machine cannot isolate a code change from changes in host load.

### December 18 comparison runs

In the [Release HTTP run](http-release.jsonl), a fresh API accepted all 100,000 observations over 300 sequential gzip exports. Wall time was 21.929 seconds or **4,560 events/s**. Export p95 was 158.318 ms. API CPU time rose 26.281 s, with a 122,867,712-byte resident set measured after intake. The corresponding read p95 was 51.944 ms for log search and 470.998 ms for metric groups. These are a single pair of runs on a busy machine. Repeat several times on an idle host before estimating a build configuration effect.

The separate [HTTP run](http-profile.jsonl) sent 100,000 synthetic events in 300 sequential gzip-compressed OTLP/HTTP JSON requests to a fresh local Debug server. The client spent 25.894 seconds constructing, compressing and submitting envelopes, with 100,000 accepted and 3,861.91 events/s observed. Export p95 was 175.724 ms measured after compression through response receipt. CPU time in the server increased by 28.953 seconds. Its resident set at completion was 114,540,544 bytes. Payloads totaled 16,043,900 bytes before client compression, 717,809 bytes on the wire excluding headers and 1,097,804 bytes in stored blocks. Twenty measured reads after a warm-up gave p95 of 41.317 ms for a 100-row search and 353.375 ms for a five-second grouped query, each over a sliding 60-second window.

Run `python -B Bench/http_profile.py` after a Debug build of Server. Supply `--dll Server/bin/Release/net10.0/Server.dll` for a separately built Release version. The script creates a temporary database, binds to a free loopback port, checks returned counts and removes only that temporary profile. The HTTP experiment uses different event content, batch sizes and build settings from the ten-million-event run. The throughput difference does not isolate protocol overhead.

### Component experiments

From the repository root, with .NET 10 and Python 3, run the following.

```powershell
dotnet run --project Bench -c Release -- --test
dotnet build Bench --configuration Release
dotnet Bench/bin/Release/net10.0/Bench.dll --recover
dotnet Bench/bin/Release/net10.0/Bench.dll --pressure
dotnet Bench/bin/Release/net10.0/Bench.dll 100000
dotnet Bench/bin/Release/net10.0/Bench.dll 10000000
python Bench/corpus.py --output Bench/replay.jsonl.gz
```

Leave `PULSE_TRACE_SAMPLE_RATE` unset or set it to 1. The C# harness accepts 1,000 to 100,000,000 events in multiples of 1,000. It creates and cleans up a private temporary SQLite database. Results are JSON lines on stdout. Use a unique output filename for every corpus generation. The script refuses to overwrite existing data. Its optional `--seconds` flag selects the number of 1,000-event windows.

## What each experiment covers

- **Normalized intake.** Synthetic checkout, catalog, inventory and payment records are generated 1,000 at a time. Each batch contains 60% logs, 20% scalar metrics and 20% spans. The harness submits them directly to `Pipeline.SubmitAsync`, which includes redaction, admission, deduplication, a bounded channel, JSON serialization, gzip and SQLite transaction acknowledgment. The clock includes sample construction, periodic byte sampling and checkpoint logging. Each batch awaits commit. It excludes HTTP, wire decoding, Kafka, ClickHouse, query traffic, alert evaluations and cross-process contention inside the API. It is a single-producer component baseline.
- **Resources.** Process CPU seconds divided by wall seconds gives mean logical CPU cores occupied. Peak working set is the process high-water mark up to the end of intake. Disk includes the database, SQLite shared memory and WAL. Usage bytes count only compressed event blobs. Raw JSON volume is estimated by measuring one batch per 100 batches and scaling by the number of batches in that interval. The estimated compression ratio divides these raw bytes by stored payload bytes. Repetitive synthetic strings and monotonic IDs favor compression.
- **Recovery.** The store and pipeline are disposed and reconstructed in the same process. The timer ends after reading and verifying the newest log timestamp. The OS page cache and common runtime resources remain warm. This measures a clean reopen, not crash recovery or replica failover.
- **Unclean exit.** A separate process writes 5,000 synthetic events in ten transactions and exits without disposing SQLite. The parent verifies a nonempty WAL, reopens the database, reads every event and checks timestamp ordering. This isolates recovery of the local store. It excludes process scheduling, service boot and total host failure.
- **Query p95.** Nearest rank over 40 measured requests per query after one warm-up. Each ending timestamp shifts by 997 ms in the latest part of the data. All requests use a 60-second window. Search matches “Order” and returns at most 100 newest logs. The second query aggregates all matching metrics in five-second buckets by service and metric name, including p95. Empty results fail the run. SQLite pages may be warm and sparse misses in much larger windows will cost more.
- **Cardinality.** Independent projects each offer 20,000 observations. One uses 50 partition labels and the other 20,000. The 10,000-series admission cap intentionally discards excess identities. Compare CPU and throughput on equivalent accepted volumes before extrapolating. These timings include generating the labels, hashing and persisting the series index.
- **Burst.** 64 simultaneous producers each offer 256 log events. A negative return marks backpressure. Overloaded batches are retried serially after the burst drains. The harness verifies the committed count of 16,384. Reported drain and retry times are separate. Thread scheduling can change which producers encounter backpressure.
- **Wire corpus.** Python separately materializes synthetic OTLP JSON into a compressed file. The 30,000 lines cycle through log, trace and metric request bodies with 600, 200 and 200 events respectively. Each cycle uses distinct trace IDs and a new synthetic second. Replay lines individually against the matching HTTP route with project credentials configured outside the file. Timestamps are fixed for reproducibility. Add `--recent` to generate current timestamps for live replay under active retention policies. The generator validates first and last envelope shapes. These measurements cover generation and gzip only.

## Evidence and limits

The checked-in JSONL files are raw observations collected on one shared Windows host while other development processes were active. The [pilot](pilot.jsonl) used an earlier sanitizer and reported an unexpected fifth series. A cold-start timeout masking an ordinary label is the likely explanation. The large run used a common-string fast path. Suspected credentials now go through a linear-time regex in place of time-limited matching. This also resolved a repeatable cross-encoding deduplication failure. The [final 100,000-event smoke run](final-smoke.jsonl) committed all rows with the expected four series. [All 26 contract checks passed](test-evidence.txt). These are local measurements. Rerun on the intended build and topology before setting SLOs.

[Read the telemetry contract](../Telemetry/README.md) for sampling, retention and query semantics.
