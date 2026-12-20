"""Loopback stack canary. Replays only synthetic data via a running Collector."""
import json
import os
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request

api = "http://127.0.0.1:5080"
collector = "http://127.0.0.1:4318"
token = os.environ["PULSE_TOKEN"]
headers = {"Authorization": f"Bearer {token}"}

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None

client = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
trace = secrets.token_hex(16)
span = secrets.token_hex(8)
ns = time.time_ns() - 500_000_000
service = "pulse-canary"
resource = {"attributes": [{"key": "service.name", "value": {"stringValue": service}}]}
context = {"traceId": trace, "spanId": span}
log = dict(context, timeUnixNano=str(ns), severityNumber=17, body={"stringValue": "canary password=must-disappear"})
sp = dict(context, name="verify", kind=2, startTimeUnixNano=str(ns), endTimeUnixNano=str(ns+25_000_000))
point = {"timeUnixNano": str(ns), "asDouble": 4, "exemplars": [dict(context, timeUnixNano=str(ns), asDouble=4)]}
metric = {"name": "canary.depth", "gauge": {"dataPoints": [point]}}

def request(url, payload=None):
    body = None if payload is None else json.dumps(payload).encode()
    opts = headers if url.startswith(api + "/api/") else {}
    if payload is not None:
        opts = {**opts, "Content-Type": "application/json"}
    req = urllib.request.Request(url, data=body, headers=opts)
    with client.open(req, timeout=8) as response:
        return json.loads(response.read() or "{}")

def ready():
    for _ in range(90):
        try:
            if request(api + "/health")["status"] == "ready":
                return
        except (urllib.error.URLError, TimeoutError):
            pass
        time.sleep(2)
    raise RuntimeError("API did not become ready within three minutes")

ready()
with client.open(api + "/", timeout=8) as response:
    page = response.read()
    assert b'id="root"' in page and b'/assets/' in page, "built web console missing"
    assert token.encode() not in page, "token leaked into public shell"
state_url = api + "/api/state?project=prod"
for protected in (state_url, urllib.request.Request(api + "/v1/logs", data=b"{}", headers={"Content-Type": "application/json"})):
    try:
        with client.open(protected, timeout=8):
            raise RuntimeError("Protected route accepted an unauthenticated request")
    except urllib.error.HTTPError as failure:
        if failure.code != 401:
            raise
state = request(state_url)
assert state["cluster"] and state["project"]["id"] == "prod", "wrong workspace or local API"
weeks = request(api + "/api/course")
keys = {t["key"] for w in weeks for t in w["tasks"]}
expected = {f"{kind}-{i}" for kind, count in (("code", 50), ("interview", 100), ("design", 15))
            for i in range(1, count + 1)}
assert len(weeks) == 12 and expected <= keys, "missing course assets"
print("PASS public shell, protected API and OTLP routes, authenticated cluster workspace and course assets")

for signal, suffix, key, item in [
    ("logs", "Logs", "logRecords", log),
    ("metrics", "Metrics", "metrics", metric),
    ("traces", "Spans", "spans", sp),
]:
    scope = {"scope": {"name": "canary"}, key: [item]}
    data = {"resource" + suffix: [{"resource": resource, "scope" + suffix: [scope]}]}
    for _ in range(2):
        for attempt in range(10):
            try:
                request(collector + "/v1/" + signal, data)
                break
            except urllib.error.HTTPError as failure:
                if failure.code not in (429, 502, 503, 504) or attempt == 9:
                    raise
            except (urllib.error.URLError, TimeoutError):
                if attempt == 9:
                    raise
            time.sleep(1)

params = {"project": "prod", "service": service, "traceId": trace}
url = api + "/api/search?" + urllib.parse.urlencode(params)
for _ in range(60):
    rows = request(url)
    if len(rows) >= 3:
        break
    time.sleep(1)
else:
    raise RuntimeError("Missing correlated events after 60s")
assert sorted(r["kind"] for r in rows) == ["log", "metric", "span"], "unexpected signal or duplicate"
assert "must-disappear" not in json.dumps(rows) and "REDACTED" in json.dumps(rows)
assert all(r["spanId"] == span for r in rows), "broken context propagation"
buckets = request(api + "/api/aggregate?" + urllib.parse.urlencode(dict(params, kind="metric")))
assert len(buckets) == 1 and buckets[0]["sum"] == 4 and buckets[0]["count"] == 1
print("PASS correlated export, replay, redaction and aggregation", trace)
