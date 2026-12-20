CREATE TABLE IF NOT EXISTS events
(
  project LowCardinality(String),
  ts Int64 CODEC(Delta, ZSTD(1)),
  kind LowCardinality(String),
  service LowCardinality(String),
  name LowCardinality(String),
  value Float64 CODEC(Gorilla, ZSTD(1)),
  severity LowCardinality(String),
  message String CODEC(ZSTD(3)),
  trace_id String,
  span_id String,
  parent_id String,
  tags Map(String, String) CODEC(ZSTD(3)),
  event_id FixedString(64) CODEC(ZSTD(1)),
  series_id String CODEC(ZSTD(1)),
  logical_bytes UInt32,
  INDEX by_trace trace_id TYPE bloom_filter(0.001) GRANULARITY 1
)
ENGINE = ReplacingMergeTree
PARTITION BY toYYYYMMDD(fromUnixTimestamp64Milli(ts, 'UTC'))
ORDER BY (project, kind, service, ts, event_id)
TTL toDateTime(intDiv(ts, 1000), 'UTC') + INTERVAL 91 DAY DELETE
SETTINGS index_granularity = 4096
