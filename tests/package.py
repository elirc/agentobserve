"""Bundle the local Windows x64 build and portable project sources after validation."""
import json
from pathlib import Path
import re
import subprocess
import zipfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent.parent
EXCLUDE = {"node_modules", ".pulse", ".git", ".local", "bin", "obj", ".terraform",
           "__pycache__", "wwwroot", ".temp", ".vs", "dist"}
SOURCE_ROOTS = {"Bench", "Infra", "Labs", "Server", "Telemetry", "web", "tests",
                ".gitignore", "README.md", "start.ps1", "docs"}


def package(name, content):
    target = ROOT / name
    new = target.with_suffix(".zip.tmp")
    with zipfile.ZipFile(new, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path, src in sorted(content.items()):
            if isinstance(src, bytes):
                archive.writestr("Pulse/" + path, src)
            else:
                archive.write(src, "Pulse/" + path)
    with zipfile.ZipFile(new) as archive:
        assert archive.testzip() is None
        assert len(archive.namelist()) == len(content)
    new.replace(target)
    print(f"Validated {target.name} ({len(content)} files, {target.stat().st_size:,} bytes)")


def source_package():
    files = {}
    tracked = subprocess.check_output(["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], cwd=ROOT)
    for name in tracked.decode("utf8").strip("\0").split("\0"):
        p = ROOT / name
        pieces = Path(name).parts
        if pieces[0] not in SOURCE_ROOTS or EXCLUDE.intersection(pieces):
            continue
        if not p.exists():
            continue
        assert p.is_file() and not p.is_symlink() and p.resolve().is_relative_to(ROOT)
        assert p.suffix not in {".db", ".env", ".dll", ".exe", ".gz", ".tfstate", ".log", ".zip"}
        assert not p.name.startswith(".env")
        files[name] = p
    for name, path in files.items():
        if path.suffix == ".jsonl":
            for line in path.read_text(encoding="utf-8-sig").splitlines():
                json.loads(line)
        if path.suffix != ".md":
            continue
        for link in re.findall(r"\]\(([^)]*)\)", path.read_text(encoding="utf-8-sig")):
            if not link.startswith(("https:", "http:", "#")):
                ref = (path.parent / link.split("#")[0]).resolve().relative_to(ROOT).as_posix()
                assert ref in files, (name, link)
    assert len(json.loads(files["Labs/cases.json"].read_bytes())) == 30
    for f in ("web/package-lock.json", "Server/Course.cs", "Server/Program.cs", "Infra/Dockerfile",
              "Telemetry/Contract.cs", "Bench/http-release.jsonl", "docs/specification.md"):
        assert f in files
    package("Pulse-source.zip", files)


def windows_package():
    folder = ROOT / "Server/bin/Release/net10.0"
    assets = ROOT / "Server/wwwroot"
    files = {p.name: p for p in folder.glob("*.dll")}
    for name in ["cases.json", "Server.runtimeconfig.json", "Server.deps.json"]:
        files[name] = folder / name
    for p in (folder / "runtimes/win-x64").rglob("*"):
        if p.is_file():
            files[p.relative_to(folder).as_posix()] = p
    for p in assets.rglob("*"):
        if p.is_file():
            files["wwwroot/" + p.relative_to(assets).as_posix()] = p
    files["licenses/opentelemetry-proto.txt"] = ROOT / "Telemetry/proto/LICENSE"
    for module in ["react", "react-dom", "scheduler", "lucide-react", "@fontsource-variable/inter"]:
        files["licenses/" + module.split("/")[-1] + ".txt"] = ROOT / "web/node_modules" / module / "LICENSE"
    build = json.loads((ROOT / "Server/obj/project.assets.json").read_bytes())
    packages = []
    for name, info in build["libraries"].items():
        if info["type"] != "package":
            continue
        folder = next(Path(base) / info["path"] for base in build["packageFolders"]
                      if (Path(base) / info["path"]).is_dir())
        metadata = ET.parse(next(folder.glob("*.nuspec"))).getroot().find("{*}metadata")
        license_info = " ".join(metadata.findtext("{*}" + key) or ""
                               for key in ["license", "licenseUrl", "projectUrl"]).strip()
        packages.append(f"{name}  {license_info}")
        for item in info["files"]:
            if Path(item).name.lower().startswith(("license", "notice")):
                files["licenses/" + name.split("/")[0] + "-" + Path(item).name] = folder / item
    files["licenses/nuget.txt"] = ("\r\n".join(packages) + "\r\n").encode()
    files["Start Pulse.cmd"] = (
        '@echo off\r\ncd /d "%~dp0"\r\necho Pulse uses http://127.0.0.1:5080 by default.\r\n'
        'dotnet Server.dll\r\nif errorlevel 1 pause\r\n'
    ).encode()
    files["README.txt"] = (
        "Pulse for Windows x64\r\n\r\n"
        "Install the Microsoft ASP.NET Core 10 x64 runtime or .NET 10 SDK.\r\n"
        "Extract this directory to a writable folder. Run Start Pulse.cmd and open http://127.0.0.1:5080/.\r\n"
        "Use Ctrl+C to stop the local server. Run only one copy per port and data folder.\r\n"
        "The first launch creates a .pulse directory with synthetic telemetry and a local workspace.\r\n"
        "For blind investigations leave cases.json closed. All coursework is under Incident labs.\r\n"
        "Keep this trusted lab on loopback and use only synthetic data. No account creation is needed.\r\n"
    ).encode()
    assert "Server.dll" in files and "wwwroot/index.html" in files
    assert any("e_sqlite3.dll" in name for name in files)
    assert any("librdkafka.dll" in name for name in files)
    assert all(".pulse" not in path for path in files)
    package("Pulse-Windows-x64.zip", files)


if __name__ == "__main__":
    source_package()
    windows_package()
