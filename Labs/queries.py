"""Read-only SQL practice on synthetic spans. Optionally unpack an isolated Pulse SQLite file."""
import argparse
import gzip
import json
import sqlite3
from pathlib import Path

AVAILABILITY = """
SELECT (ts / 60000) * 60000 AS minute_ms, service,
       COUNT(*) AS eligible,
       SUM(severity = 'ERROR') AS failed,
       ROUND(100.0 * SUM(severity <> 'ERROR') / NULLIF(COUNT(*), 0), 3) AS good_pct
FROM spans
WHERE project = :project AND ts >= :start AND ts < :stop AND parent_id = ''
GROUP BY minute_ms, service ORDER BY minute_ms, service
"""

P95 = """
WITH ranked AS (
    SELECT service, ms,
           ROW_NUMBER() OVER (PARTITION BY service ORDER BY ms, trace_id, span_id) AS rn,
           COUNT(*) OVER (PARTITION BY service) AS n
    FROM spans
    WHERE project = :project AND ts >= :start AND ts < :stop
)
SELECT service, n, ms AS p95_ms
FROM ranked WHERE rn = (95 * n + 99) / 100 ORDER BY service
"""

DEPENDENCIES = """
SELECT parent.service AS caller, child.service AS callee, COUNT(*) AS child_calls,
       ROUND(AVG(child.ms), 2) AS mean_ms
FROM spans AS child JOIN spans AS parent
  ON parent.project = child.project AND parent.trace_id = child.trace_id
 AND parent.span_id = child.parent_id
WHERE child.project = :project AND child.ts >= :start AND child.ts < :stop
  AND parent.service <> child.service
GROUP BY parent.service, child.service
ORDER BY child_calls DESC, parent.service, child.service
"""


def fixture():
    for i in range(100):
        root = ["prod", i * 1000, "storefront", f"{i:032x}", "01", ""]
        yield (*root, 100 + i, "ERROR" if i in (1, 99) else "INFO")
        yield ("prod", i * 1000 + 2, "catalog", f"{i:032x}", "02", "01", 10 + i, "INFO")
    # Same IDs in a different project catch unsafe joins.
    yield ("other", 1000, "foreign", f"{1:032x}", "01", "", 9, "INFO")


def unpack(path, project, start, stop):
    # The database must be a trusted local Pulse store, never an arbitrary uploaded file.
    source = sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True)
    try:
        blocks = source.execute(
            "SELECT payload FROM blocks WHERE project=? AND kind='span' AND hi>=? AND lo<? ORDER BY hi DESC LIMIT 201",
            (project, start, stop),
        )
        count = 0
        for idx, (payload,) in enumerate(blocks):
            if idx == 200:
                raise ValueError("More than 200 blocks overlap. Use a narrower time window.")
            for row in json.loads(gzip.decompress(payload)):
                if not start <= row["Ts"] < stop:
                    continue
                count += 1
                if count > 50_000:
                    raise ValueError("More than 50,000 spans. Use a narrower time window.")
                yield tuple(row[k] for k in ("Project", "Ts", "Service", "TraceId", "SpanId", "ParentId", "Value", "Severity"))
    finally:
        source.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--database", type=Path)
    parser.add_argument("--project", default="prod")
    parser.add_argument("--from-ms", type=int)
    parser.add_argument("--to-ms", type=int)
    args = parser.parse_args()
    if args.database:
        if args.from_ms is None or args.to_ms is None or args.from_ms >= args.to_ms:
            parser.error("Pass --from-ms and --to-ms as an increasing Unix millisecond interval")
        rows = unpack(args.database, args.project, args.from_ms, args.to_ms)
        params = {"project": args.project, "start": args.from_ms, "stop": args.to_ms}
    else:
        rows = fixture()
        params = {"project": "prod", "start": 0, "stop": 100_000}

    db = sqlite3.connect(":memory:")
    try:
        db.execute("CREATE TABLE spans(project TEXT, ts INTEGER, service TEXT, trace_id TEXT, span_id TEXT, parent_id TEXT, ms REAL, severity TEXT)")
        db.executemany("INSERT INTO spans VALUES (?,?,?,?,?,?,?,?)", rows)
        db.execute("CREATE INDEX by_project ON spans(project,ts)")
        db.execute("CREATE INDEX ancestry ON spans(project,trace_id,span_id)")
        for sql, expected in [
            (AVAILABILITY, [(0, "storefront", 60, 1, 98.333), (60000, "storefront", 40, 1, 97.5)]),
            (P95, [("catalog", 100, 104.0), ("storefront", 100, 194.0)]),
            (DEPENDENCIES, [("storefront", "catalog", 100, 59.5)]),
        ]:
            cursor = db.execute(sql, params)
            print("\n", " | ".join(col[0] for col in cursor.description))
            result = cursor.fetchall()
            for row in result[:20]:
                print(" | ".join(map(str, row)))
            if len(result) > 20:
                print("First 20 of", len(result), "groups")
            if not args.database:
                assert result == expected, (result, expected)
        print("\nDependency plan")
        for row in db.execute("EXPLAIN QUERY PLAN " + DEPENDENCIES, params):
            print(row[-1])
        if not args.database:
            print("PASS synthetic SQL results including cross-project key collision")
    finally:
        db.close()


if __name__ == "__main__":
    main()
