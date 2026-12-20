"""Launch an extracted Windows release against private, seeded data on loopback."""
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def verify():
    with tempfile.TemporaryDirectory(prefix="pulse-extracted-") as tmp:
        with zipfile.ZipFile(ROOT / "Pulse-Windows-x64.zip") as archive:
            assert archive.testzip() is None
            assert all(n.startswith("Pulse/") and ".." not in n and ".pulse/" not in n for n in archive.namelist())
            archive.extractall(tmp)
        folder = Path(tmp, "Pulse")
        assert (folder / "Start Pulse.cmd").is_file()
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        token = secrets.token_hex(24)
        env = {k: v for k, v in os.environ.items() if not k.startswith("PULSE_")}
        env.update(ASPNETCORE_URLS=f"http://127.0.0.1:{port}", ASPNETCORE_ENVIRONMENT="Production",
                   PULSE_SEED="1", PULSE_CLUSTER="0", PULSE_TOKEN=token)
        proc = subprocess.Popen(["dotnet", "Server.dll"], cwd=folder, env=env, stdout=subprocess.DEVNULL)

        def get(url, status=200, auth=True):
            http_server = http.client.HTTPConnection("127.0.0.1", port, timeout=15)
            try:
                http_server.request("GET", url, headers={"Authorization": "Bearer " + token} if auth else {})
                result = http_server.getresponse()
                body = result.read()
                assert result.status == status, (url, result.status)
                return body
            finally:
                http_server.close()

        def api(path):
            return json.loads(get("/api/" + path))

        try:
            deadline = time.monotonic() + 90
            while time.monotonic() < deadline:
                if proc.poll() is not None:
                    raise RuntimeError("Packaged server exited before becoming ready")
                try:
                    if json.loads(get("/health"))["status"] == "ready":
                        break
                except OSError:
                    time.sleep(0.2)
            else:
                raise TimeoutError("Packaged server could not start")

            assets = re.findall(r'(?:src|href)="(/assets/[^"]+)"', get("/").decode())
            assert len(assets) >= 2 and all(get(asset) for asset in assets)
            get("/cases.json", 404, auth=False)
            get("/api/course", 401, auth=False)
            assert api("usage?project=prod")["storage"]["events"] >= 8000
            overview = api("overview?project=prod")
            assert overview["spans"] and overview["metrics"]
            print("PASS extracted server, static assets, workspace auth, usage and seeded overview")

            weeks = api("course")
            labs = api("labs")
            assert len(weeks) == 12 and len(labs) == 30
            assert sum(len(week["tasks"]) for week in weeks) == 166
            for case in labs:
                assert not {"solution", "keywords", "events"}.intersection(case)
                detail = api(f"labs/{case['id']}?project=prod")
                assert detail["solution"] is None and detail["report"] is None
                assert "keywords" not in detail
                assert {event["sample"]["kind"] for event in detail["events"]} == {"log", "metric", "span"}
            print("PASS 12 weeks, 165 prompts, final review and 30 locked cases with all three signals")
        finally:
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()


if __name__ == "__main__":
    verify()
