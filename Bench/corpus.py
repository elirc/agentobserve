"""Generate replayable synthetic OTLP JSON envelopes. No dependencies or network."""

import argparse
import gzip
import json
from pathlib import Path
import time


def templates():
    # Each iteration covers exactly one second. The substitutions preserve
    # fixed-width decimal timestamps and hexadecimal context identifiers.
    logs, spans, points = [], [], []
    for i in range(1_000):
        stamp = f"SECONDS{i:03}000000"
        trace = f"0000000000000000000SECONDS{i // 10:03}"
        span = f"000SECONDS{i // 10:03}"
        if i % 10 < 6:
            logs.append(dict(timeUnixNano=stamp, traceId=trace, spanId=span,
                             severityNumber=17 if i % 101 == 0 else 9,
                             body=dict(stringValue="Synthetic checkout request")))
        elif i % 10 < 8:
            points.append(dict(timeUnixNano=stamp, asDouble=i % 100))
        else:
            begin = f"SECONDS{i - 6:03}000000"
            spans.append(dict(startTimeUnixNano=begin, endTimeUnixNano=stamp, name="POST /checkout",
                              traceId=trace, spanId=span if i % 10 == 8 else "1" + span[1:],
                              **({} if i % 10 == 8 else {"parentSpanId": span})))
    resource = dict(attributes=[dict(key="service.name", value=dict(stringValue="checkout"))])
    batch = [
        dict(resourceLogs=[dict(resource=resource, scopeLogs=[dict(logRecords=logs)])]),
        dict(resourceSpans=[dict(resource=resource, scopeSpans=[dict(spans=spans)])]),
        dict(resourceMetrics=[dict(resource=resource, scopeMetrics=[
            dict(metrics=[dict(name="depth", gauge=dict(dataPoints=points))])])]),
    ]
    assert len(logs) + len(spans) + len(points) == 1_000
    return b"".join(json.dumps(doc, separators=(",", ":")).encode() + b"\n" for doc in batch)


def generate(seconds, output, first_second=1_780_000_000):
    if not 1 <= seconds <= 100_000:
        raise ValueError("Expected 1..100,000 seconds of telemetry")
    if first_second < 1_000_000_000 or first_second + seconds > 4_102_444_800:
        raise ValueError("Expected a ten-digit Unix time before 2100")
    buf = templates()
    cpu, start = time.process_time(), time.perf_counter()
    raw_bytes = 0
    with output.open("xb") as stream:
        with gzip.GzipFile(fileobj=stream, mode="wb", compresslevel=1, mtime=0) as compressed:
            for k in range(seconds):
                data = buf.replace(b"SECONDS", str(first_second + k).encode())
                if k in {0, seconds - 1}:
                    logs, spans, metrics = map(json.loads, data.splitlines())
                    assert len(logs["resourceLogs"][0]["scopeLogs"][0]["logRecords"]) == 600
                    records = spans["resourceSpans"][0]["scopeSpans"][0]["spans"]
                    assert len(records) == 200
                    assert len(bytes.fromhex(records[0]["traceId"])) == 16
                    assert len(bytes.fromhex(records[0]["spanId"])) == 8
                    assert len(metrics["resourceMetrics"][0]["scopeMetrics"][0]
                               ["metrics"][0]["gauge"]["dataPoints"]) == 200
                compressed.write(data)
                raw_bytes += len(data)
    elapsed = time.perf_counter() - start
    size = output.stat().st_size
    print(json.dumps(dict(phase="synthetic_corpus_generation_only", name=output.name,
                          records=seconds*1000, envelopes=seconds*3,
                          logs=seconds*600, spans=seconds*200, gauges=seconds*200,
                          wallSeconds=round(elapsed, 3), cpuSeconds=round(time.process_time()-cpu, 3),
                          eventsPerSec=round(seconds*1000 / elapsed), rawBytes=raw_bytes,
                          gzipBytes=size, gzipRatio=round(raw_bytes/size, 3))))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seconds", type=int, default=10_000)
    parser.add_argument("--recent", action="store_true", help="end the corpus at current UTC time")
    parser.add_argument("--output", type=Path, default=Path(__file__).with_name("corpus.jsonl.gz"))
    args = parser.parse_args()
    generate(args.seconds, args.output, int(time.time())-args.seconds if args.recent else 1_780_000_000)
