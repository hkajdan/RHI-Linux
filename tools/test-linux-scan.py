"""End-to-end check of the built Linux CLI; run from the repository root."""

import hashlib
import json
from pathlib import Path
import shutil
import stat
import subprocess
from tempfile import TemporaryDirectory


def snapshot(root):
    entries = {}
    for path in [root, *sorted(root.rglob("*"))]:
        info = path.lstat()
        digest = hashlib.sha256(path.read_bytes()).hexdigest() if stat.S_ISREG(info.st_mode) else None
        entries[path.relative_to(root)] = (info.st_mode, info.st_size, info.st_mtime_ns, digest)
    return entries


def main():
    project = "RHI.Linux.Cli/RHI.Linux.Cli.csproj"
    cli = ["dotnet", "run", "--no-build", "--project", project, "--"]
    # A built managed assembly is a real PE fixture. We only copy and inspect it.
    target = subprocess.check_output(["dotnet", "msbuild", project, "-getProperty:TargetPath"], text=True).strip()
    with TemporaryDirectory(prefix="rhi cli fixture ") as temporary:
        fixture = Path(temporary)
        root = fixture / "Steam root"
        external = fixture / "External library"
        (root / "steamapps").mkdir(parents=True)
        (root / "steamapps/libraryfolders.vdf").write_text(
            f'"libraryfolders" {{ "0" {{ "path" "{root}" }} "1" {{ "path" "{external}" }} }}',
            encoding="utf-8",
        )
        game = external / "steamapps/common/Game with spaces"
        game.mkdir(parents=True)
        shutil.copyfile(target, game / "Fixture.exe")
        prefix = external / "steamapps/compatdata/42/pfx"
        prefix.mkdir(parents=True)
        (external / "steamapps/appmanifest_42.acf").write_text(
            '"AppState" { "appid" "42" "installdir" "Game with spaces" }', encoding="utf-8"
        )
        invalid = root / "steamapps/appmanifest_101.acf"
        invalid.write_text('"AppState" {', encoding="utf-8")

        before = snapshot(fixture)
        command = [*cli, "scan", "--steam-root", str(root), "--json"]
        first = subprocess.run(command, capture_output=True, check=True)
        second = subprocess.run(command, capture_output=True, check=True)
        assert not first.stderr and not second.stderr
        assert first.stdout == second.stdout, "Repeated scans did not produce identical JSON"
        assert json.loads(first.stdout) == {
            "games": [{
                "appId": 42,
                "name": None,
                "library": str(external),
                "gameDirectory": str(game),
                "gameDirectoryExists": True,
                "duplicateAppId": False,
                "prefix": {"status": "found", "candidates": [{"path": str(prefix), "status": "present"}]},
            }],
            "diagnostics": [{"code": "manifest-invalid", "path": str(invalid)}],
        }

        missing = subprocess.run([*cli, "scan", "--steam-root", str(fixture / "Missing"), "--json"],
                                 capture_output=True)
        assert missing.returncode == 1 and not missing.stdout and b"Steam scan failed" in missing.stderr
        usage = subprocess.run([*cli, "scan", "--json"], capture_output=True)
        assert usage.returncode == 2 and not usage.stdout and b"Usage:" in usage.stderr

        catalog = Path("RHI.Linux.Tests/Fixtures/manifest-2.9.6.9.json").resolve()
        plan_command = [*cli, "plan", "--steam-root", str(root), "--appid", "42",
                        "--catalog", str(catalog), "--json"]
        plan = subprocess.run(plan_command, capture_output=True)
        assert plan.returncode == 3 and not plan.stderr
        preview = json.loads(plan.stdout)
        assert preview["game"]["library"] == str(external)
        assert preview["catalogSha256"] == hashlib.sha256(catalog.read_bytes()).hexdigest()
        assert preview["refusals"] == ["choose-executable"] and preview["files"] == []
        assert subprocess.run(plan_command, capture_output=True).stdout == plan.stdout
        success_command = [*plan_command, "--exe", "Fixture.exe", "--api", "DX11"]
        success = subprocess.run(success_command, capture_output=True, check=True)
        proposal = json.loads(success.stdout)
        assert not success.stderr and proposal["refusals"] == []
        assert proposal["architecture"] in {"x64", "x86"}
        assert proposal["apiSource"] == "user" and proposal["executable"] == str(game / "Fixture.exe")
        assert proposal["files"] == [{"path": str(game / "dxgi.dll"), "occupied": False}]
        assert subprocess.run(success_command, capture_output=True, check=True).stdout == success.stdout

        # Do not compare atime: reads may update it on the host filesystem.
        assert snapshot(fixture) == before, "Scan or plan modified the Steam fixture"
        print("Scan/plan JSON, deterministic output, exit codes and unchanged fixture: OK")


if __name__ == "__main__":
    main()
