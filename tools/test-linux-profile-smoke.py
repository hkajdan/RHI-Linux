"""Opt-in network smoke test. Run after building the CLI; never targets real Steam."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory


CLI = ["dotnet", "run", "--no-build", "--project", "RHI.Linux.Cli", "--", "profile"]
PROFILES = (
    (220240, "bin/farcry3_d3d11.exe", 0x14C),
    (1462040, "End/Binaries/Win64/ff7remake_.exe", 0x8664),
    (1771300, "Bin/Win64MasterMasterSteamPGO/KingdomCome.exe", 0x8664),
    (2668510, "RDR.exe", 0x8664),
    (632360, "Risk of Rain 2.exe", 0x8664),
)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def contents(root):
    return {path.relative_to(root): digest(path) if path.is_file() else None
            for path in sorted(root.rglob("*"))}


def fixture(steam, library, appid, relative_exe, machine):
    root_apps = steam / "steamapps"
    root_apps.mkdir(parents=True)
    (root_apps / "libraryfolders.vdf").write_text(
        f'"libraryfolders" {{ "1" {{ "path" "{library}" }} }}', encoding="utf-8"
    )
    apps = library / "steamapps"
    (apps / f"compatdata/{appid}/pfx").mkdir(parents=True)
    (apps / f"appmanifest_{appid}.acf").write_text(
        f'"AppState" {{ "appid" "{appid}" "installdir" "Fixture Game" }}', encoding="utf-8"
    )
    exe = apps / "common/Fixture Game" / relative_exe
    exe.parent.mkdir(parents=True)
    # Headers only, with no executable section or entry point. Never launched.
    pe = bytearray(0x200)
    pe[:2] = b"MZ"
    struct.pack_into("<I", pe, 0x3C, 0x80)
    pe[0x80:0x84] = b"PE\0\0"
    x64 = machine == 0x8664
    struct.pack_into("<H14xHH", pe, 0x84, machine, 240 if x64 else 224, 2)
    struct.pack_into("<H", pe, 0x98, 0x20B if x64 else 0x10B)
    struct.pack_into("<II", pe, 0x98 + 56, 0x1000, len(pe))
    exe.write_bytes(pe)
    return exe


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--appid", type=int, choices=[profile[0] for profile in PROFILES])
    args = parser.parse_args()
    for appid, relative_exe, machine in PROFILES:
        if args.appid is not None and appid != args.appid:
            continue
        with TemporaryDirectory(prefix="rhi s04 assets smoke ") as temporary:
            base = Path(temporary)
            steam, library = base / "Steam root", base / "External library"
            exe = fixture(steam, library, appid, relative_exe, machine)
            env = dict(os.environ, XDG_STATE_HOME=str(base / "state"))
            flags = ["--appid", str(appid), "--steam-root", str(steam), "--json"]

            def run(verb, *options):
                result = subprocess.run([*CLI, verb, *flags, *options], env=env,
                                        capture_output=True, timeout=100)
                if result.returncode:
                    raise RuntimeError(result.stderr.decode(errors="replace"))
                return json.loads(result.stdout)

            preset = exe.parent / "Fixture preset.ini"
            preset.write_text("Techniques=Fixture@Fixture.fx\n", encoding="utf-8")
            before = contents(library)
            original_options = "-fixture"
            options_flag = ("--steam-options", original_options)
            preview = run("preview", *options_flag)
            assert preview["executable"] == str(exe) and len(preview["files"]) == 2
            assert preview["steamOptions"]["original"] == original_options
            assert contents(library) == before and not (base / "state").exists()
            installed = run("install", *options_flag, "--confirm-offline")
            assert installed["changed"] and installed["inventory"]["phase"] == "installed"
            for entry in preview["files"]:
                path = Path(entry["path"])
                assert path.parent == exe.parent
                assert path.stat().st_size == entry["size"] and digest(path) == entry["sha256"]
            reapplied = run("install", *options_flag, "--confirm-offline")
            assert not reapplied["changed"]
            ini = exe.parent / "ReShade.ini"
            config_flags = ("--preset", preset.name, "--show-fps", "on")
            if appid == 2668510:
                overlay_only = run("config-preview")
                assert overlay_only["ini"] == "[INPUT]\r\nKeyOverlay=35,0,0,0\r\n"
                overlay_home = run("config-preview", "--overlay-key", "home")
                assert overlay_home["ini"] == "[INPUT]\r\nKeyOverlay=36,0,0,0\r\n"
            review = run("config-preview", *config_flags)
            assert Path(review["path"]) == ini and review["presetSha256"] == digest(preset)
            assert not ini.exists() and "[OVERLAY]\r\nShowFPS=1" in review["ini"]
            if appid == 2668510:
                assert "[INPUT]\r\nKeyOverlay=35,0,0,0\r\n" in review["ini"]
            assert run("config-init", *config_flags, "--review-token", review["reviewToken"],
                       "--confirm-offline") == review and digest(ini) == review["sha256"]
            remove = run("no-mods", "--confirm-offline")
            assert remove["restoration"]["inventory"]["phase"] == "removed"
            assert digest(ini) == review["sha256"]
            ini.unlink()  # Fixture cleanup; RHI intentionally leaves user-owned preferences.
            assert contents(library) == before
            print(f"AppID {appid}: official pinned assets installed, local INI reviewed, and managed files reverted")


if __name__ == "__main__":
    main()
