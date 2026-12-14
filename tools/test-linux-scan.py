"""End-to-end check of the built Linux CLI; run from the repository root."""

import hashlib
import json
from pathlib import Path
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
    cli = ["dotnet", "run", "--no-build", "--project", "RHI.Linux.Cli/RHI.Linux.Cli.csproj", "--"]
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

        # Do not compare atime: reads may update it on the host filesystem.
        assert snapshot(fixture) == before, "Scan modified the Steam fixture"
        print("CLI JSON, deterministic output, exit codes and unchanged fixture: OK")


if __name__ == "__main__":
    main()
