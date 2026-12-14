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

        unusable_catalogs = [fixture / "broken.json", fixture / "incompatible.json"]
        unusable_catalogs[0].write_text("{", encoding="utf-8")
        unusable_catalogs[1].write_text('{"version":2,"requiredFields":["futureRequired"]}', encoding="utf-8")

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
        default_plan = [*cli, "plan", "--steam-root", str(root), "--appid", "42", "--json"]
        plan_command = [*default_plan, "--catalog", str(catalog)]
        plan = subprocess.run(plan_command, capture_output=True)
        assert plan.returncode == 3 and not plan.stderr
        preview = json.loads(plan.stdout)
        assert preview["game"]["library"] == str(external)
        assert preview["catalogSha256"] == hashlib.sha256(catalog.read_bytes()).hexdigest()
        assert preview["catalogCommit"] is None  # An arbitrary local file has no asserted upstream provenance.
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

        pinned = [*default_plan, "--exe", "Fixture.exe", "--api", "DX11"]
        lock = json.loads(Path("catalog/manifest.lock.json").read_text(encoding="utf-8"))
        offline = subprocess.run(pinned, capture_output=True, check=True)
        assert not offline.stderr
        published = json.loads(offline.stdout)
        assert published["softwareUpstreamTag"] == "RHI-2.9.6.9"
        assert published["softwareUpstreamCommit"] == "658c4b1971d9c3850eb62b607d89951c69eb1c68"
        assert published["catalogCommit"] == lock["commit"] != published["softwareUpstreamCommit"]
        assert published["catalogSha256"] == lock["sha256"]
        assert published["catalogVersion"] == 2 and published["files"] == proposal["files"]
        for invalid_catalog in unusable_catalogs:
            result = subprocess.run([*pinned, "--catalog", str(invalid_catalog)], capture_output=True)
            assert result.returncode == 1 and not result.stdout and b"Plan failed" in result.stderr
        assert subprocess.run(pinned, capture_output=True, check=True).stdout == offline.stdout

        # Do not compare atime: reads may update it on the host filesystem.
        assert snapshot(fixture) == before, "Scan or plan modified the Steam fixture"
        print("Scan/plan JSON, deterministic output, exit codes and unchanged fixture: OK")

        opti = [*default_plan, "--exe", "Fixture.exe", "--api", "DX12", "--mod", "optiscaler"]
        result = subprocess.run(opti, capture_output=True)
        preview = json.loads(result.stdout)
        assert not result.stderr and preview["mod"] == "OptiScaler" and preview["renoDxSnapshot"] is None
        if proposal["architecture"] == "x64":
            assert result.returncode == 0 and not preview["refusals"]
            assert preview["files"] == [{"path": str(game / "dxgi.dll"), "occupied": False}]
            assert subprocess.run(opti, capture_output=True, check=True).stdout == result.stdout
        else:
            assert result.returncode == 3 and "optiscaler-requires-x64" in preview["refusals"]
        assert snapshot(fixture) == before

        proxy = game / "DXGI.DLL"
        proxy.write_bytes(b"not owned by RHI")
        with_proxy = snapshot(fixture)
        result = subprocess.run(opti, capture_output=True)
        assert result.returncode == 3 and not result.stderr
        if proposal["architecture"] == "x64":
            assert json.loads(result.stdout)["refusals"] == ["proxy-target-occupied"]
        assert snapshot(fixture) == with_proxy
        proxy.unlink()
        before = snapshot(fixture)
        print("OptiScaler DX12 proxy preview and collision refusal without writes: OK")

        batch = [*cli, "profile", "update-all", "--steam-root", str(root), "--json"]
        empty = subprocess.run([*batch, "--confirm-offline"], check=True, capture_output=True)
        assert not empty.stderr and json.loads(empty.stdout) == []
        no_consent = subprocess.run(batch, capture_output=True)
        assert no_consent.returncode == 3 and not no_consent.stdout
        invalid = subprocess.run([*batch, "--appid", "42", "--confirm-offline"], capture_output=True)
        assert invalid.returncode == 2 and not invalid.stdout
        assert snapshot(fixture) == before

        (root / "steamapps/appmanifest_1462040.acf").write_text(
            '"AppState" { "appid" "1462040" "installdir" "Missing pinned game" }', encoding="utf-8"
        )
        before = snapshot(fixture)
        failed = subprocess.run([*batch, "--confirm-offline"], capture_output=True)
        assert failed.returncode == 1 and not failed.stderr
        outcome, = json.loads(failed.stdout)
        assert outcome["appId"] == 1462040 and outcome["result"] is None and outcome["error"]
        assert snapshot(fixture) == before
        print("Profile Update All argument checks, per-game JSON errors and unchanged fixture: OK")


if __name__ == "__main__":
    main()
