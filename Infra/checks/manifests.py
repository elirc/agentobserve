"""Static end-to-end wiring checks, run with Python 3 and PyYAML."""
from pathlib import Path
import re
import xml.etree.ElementTree as ET
import yaml

root = Path(__file__).resolve().parents[1]
deploy = root / "deploy"
load = lambda path: yaml.safe_load(path.read_text(encoding="utf-8"))
compose = load(root / "compose.yaml")
services = compose["services"]
assert set(services) == {"kafka", "redis", "clickhouse", "postgres", "pulse", "collector"}
for name, service in services.items():
    for port in service.get("ports", []):
        assert str(port).startswith("127.0.0.1:")
    for dependency in service.get("depends_on", []):
        assert dependency in services
    assert "mem_limit" in service
build = services["pulse"]["build"]
assert (root / build["context"]).resolve() == root.parent
dockerfile = root.parent / build["dockerfile"]
source = dockerfile.read_text(encoding="utf-8")
rules = (root / "Dockerfile.dockerignore").read_text(encoding="utf-8").splitlines()
for asset in ("Labs/cases.json", "Labs/*.md"):
    assert f"COPY {asset} Labs/" in source and f"!{asset}" in rules and any(root.parent.glob(asset))
course_assets = {p.name for p in (root.parent / "Labs").glob("*.md")}
for resource in ET.parse(root.parent / "Server/Server.csproj").iter("EmbeddedResource"):
    for path in resource.attrib["Include"].split(";"):
        if path.startswith("../Labs/"):
            assert Path(path).name in course_assets, f"Missing Linux build resource {path}"
assert "COPY Infra/deploy/*.sql Infra/deploy/" in source and "!Infra/deploy/*.sql" in rules
assert "**/.terraform" in rules and "**/*.tfstate*" in rules and "**/*.tfvars*" in rules
assert "COPY --from=ui /src/Server/wwwroot/ Server/wwwroot/" in source
assert "ENV ASPNETCORE_URLS=http://+:5080" in source
assert "ENV PULSE_DATA=/tmp/pulse" in source
assert services["pulse"]["environment"]["PULSE_CLUSTER"] == "1"
assert services["collector"]["environment"]["PULSE_ENDPOINT"] == "http://pulse:5080"
assert services["collector"]["environment"]["PULSE_TOKEN"] == services["pulse"]["environment"]["PULSE_TOKEN"]
assert services["pulse"]["environment"]["PULSE_CH_PASSWORD"] == services["clickhouse"]["environment"]["CLICKHOUSE_PASSWORD"]

kust = load(deploy / "kustomization.yaml")
terraform = (root / "terraform/main.tf").read_text(encoding="utf-8")
names = re.search(r'for name in \[(.*?)\]', terraform, re.S).group(1)
assert {name + ".yaml" for name in re.findall(r'"([^"]+)"', names)} == set(kust["resources"])
assert 'file("${path.module}/../deploy/${name}.yaml")' in terraform
assert 'file("${path.module}/../deploy/collector.yaml")' in terraform
assert '"pulse:local", var.image' in terraform and load(deploy / "api.yaml")["spec"]["template"]["spec"]["containers"][0]["image"] == "pulse:local"
manifests = [load(deploy / p) for p in kust["resources"]]
assert all(doc["metadata"]["namespace"] == "pulse" for doc in manifests)
pods = {d["metadata"]["name"]: d["spec"]["template"] for d in manifests if d["kind"] == "Deployment"}
for service in (d for d in manifests if d["kind"] == "Service"):
    pod = pods[service["metadata"]["name"]]
    assert service["spec"]["selector"] == pod["metadata"]["labels"]
    container = pod["spec"]["containers"][0]
    ports = {p["name"]: p["containerPort"] for p in container["ports"]}
    for entry in service["spec"]["ports"]:
        assert ports[entry["targetPort"]] == entry["port"]
    assert container["securityContext"]["allowPrivilegeEscalation"] is False
    assert "readinessProbe" in container and "livenessProbe" in container
    assert set(container["resources"]) == {"requests", "limits"}
assert len(pods) == 2
assert load(deploy / "api.yaml")["spec"]["replicas"] == 1
assert load(deploy / "api.yaml")["spec"]["strategy"]["type"] == "Recreate"
assert pods["pulse-collector"]["spec"]["containers"][0]["image"] == services["collector"]["image"]
assert pods["pulse-collector"]["spec"]["volumes"][0]["configMap"]["name"] == kust["configMapGenerator"][0]["name"]
collector = load(deploy / "collector.yaml")
exporter = collector["exporters"]["otlphttp/pulse"]
assert exporter["compression"] == "gzip"
assert exporter["endpoint"] == "${env:PULSE_ENDPOINT}"
assert exporter["headers"] == {"Authorization": "Bearer ${env:PULSE_TOKEN}", "x-pulse-project": "prod"}
env = {e["name"]: e for e in pods["pulse-collector"]["spec"]["containers"][0]["env"]}
assert env["PULSE_ENDPOINT"]["value"] == "http://pulse-api:5080"
secret = pods["pulse-api"]["spec"]["containers"][0]["envFrom"][0]["secretRef"]["name"]
assert env["PULSE_TOKEN"]["valueFrom"]["secretKeyRef"] == {"name": secret, "key": "PULSE_TOKEN"}
assert set(collector["service"]["pipelines"]) == {"logs", "metrics", "traces"}
for signal, pipeline in collector["service"]["pipelines"].items():
    batch = "batch/metrics" if signal == "metrics" else "batch"
    assert pipeline["processors"] == ["memory_limiter", "attributes/drop", batch]
    for section in ("exporters", "processors", "receivers"):
        assert all(ref in collector[section] for ref in pipeline[section])
assert collector["processors"]["batch"]["send_batch_max_size"] <= 2048
print("PASS Docker assets, Compose wiring, Terraform paths, Kubernetes selectors, ports, limits and Collector authentication and signals")
