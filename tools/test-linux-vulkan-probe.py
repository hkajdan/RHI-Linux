"""Opt-in RDR2 Vulkan artifact smoke test; uses a probe and a fresh prefix, not Steam data."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import zipfile


CLI = ["dotnet", "run", "--no-build", "--project", "RHI.Linux.Cli", "--", "profile"]
MANAGED_FILES = ("vulkan-1.dll", "ReShade64.dll", "renodx-rdr2vk.addon64", "RHI-ReShade64.json")
KEY = r"HKLM\Software\Khronos\Vulkan\ImplicitLayers"
MANIFEST = r"C:\rhi-fixture\ReShade64.json"
PROBE = r"C:\rhi-fixture\rhi-vulkan-probe.exe"
LOADER_MEMBER = "VulkanRT-X64-1.4.350.0-Components/x64/vulkan-1.dll"


def run(command, *, env=None, cwd=None, timeout=40):
    result = subprocess.run(command, env=env, cwd=cwd, timeout=timeout, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError(f"{command[0]} returned {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def extract(archive, member, output):
    with zipfile.ZipFile(archive) as source, source.open(member) as content, output.open("xb") as target:
        shutil.copyfileobj(content, target)


def check(args, base):
    # Copy away from the inputs, then verify the exact copies that will be used.
    reshade, loader, addon = (base / name for name in ("reshade.zip", "loader.zip", "addon.bin"))
    for input_file, output in ((args.reshade_zip, reshade), (args.loader_zip, loader), (args.renodx_addon, addon)):
        shutil.copyfile(input_file, output)
    assets = ["--reshade-zip", str(reshade), "--loader-zip", str(loader), "--renodx-addon", str(addon)]
    checked = json.loads(run([*CLI, "verify-vulkan-assets", *assets, "--json"]))
    if checked["appId"] != 1174180 or not checked["experimentalProfileAvailable"] or checked["rdr2GameValidated"]:
        raise RuntimeError("Unexpected Vulkan verification result")

    stage = base / "game"
    stage.mkdir()
    exe = stage / ("RDR2.exe" if args.managed else "rhi-vulkan-probe.exe")
    shutil.copyfile(args.probe, exe)
    exe_pin = digest(exe)
    if not args.managed:
        extract(reshade, "ReShade64.dll", stage / "ReShade64.dll")
        extract(loader, LOADER_MEMBER, stage / "vulkan-1.dll")
        shutil.copyfile(addon, stage / "renodx-rdr2vk.addon64")
        manifest = json.loads(Path("RenoDXCommander/ReShade64.json").read_text())
        manifest["layer"]["enable_environment"] = {"RHI_VULKAN_FIXTURE": "1"}
        (stage / "ReShade64.json").write_text(json.dumps(manifest), encoding="utf-8")
        (stage / "ReShade.ini").write_bytes(b"[INPUT]\r\nKeyOverlay=35,0,0,0\r\n")

    # Do not inherit activation, driver, prefix, game, or desktop-session settings from the user.
    env = {k: v for k, v in os.environ.items()
           if not k.lower().startswith(("wine", "vk_", "xdg_", "steam", "proton_", "reshade_", "rhi_vulkan_"))}
    for key in ("DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "DBUS_SESSION_BUS_ADDRESS", "DISABLE_VK_LAYER_reshade_2"):
        env.pop(key, None)
    for var, directory in (("HOME", "home"), ("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data"),
                           ("XDG_CACHE_HOME", "cache"), ("XDG_STATE_HOME", "state"), ("XDG_RUNTIME_DIR", "run")):
        path = base / directory
        path.mkdir(mode=0o700)
        env[var] = str(path)
    # Proton's launcher can edit its distribution while initializing the prefix.
    # Work on a private copy and never point it at a real Steam client.
    steam = base / "Steam fixture"
    if args.proton_dir:
        if not (args.proton_dir / "proton").is_file() or not (args.proton_dir / "files/bin/wine").is_file():
            raise ValueError("--proton-dir must be a complete Proton distribution")
        runner = base / "proton"
        run(["cp", "-a", "--reflink=auto", str(args.proton_dir), str(runner)], timeout=180)
        compat = steam / "steamapps/compatdata/1174180" if args.managed else base / "compatdata"
        client = base / "steam-client"
        compat.mkdir(parents=True)
        client.mkdir()
        prefix = compat / "pfx"
        launcher = str(runner / "proton")
        wine = [launcher, "runinprefix"]
        server = str(runner / "files/bin/wineserver")
        env.update(STEAM_COMPAT_DATA_PATH=str(compat), STEAM_COMPAT_CLIENT_INSTALL_PATH=str(client),
                   STEAM_COMPAT_INSTALL_PATH=str(stage), SteamAppId="0", SteamGameId="0", PROTON_LOG="0")
    else:
        prefix = base / "prefix"
        wine = [str(args.wine_bin / "wine")]
        server = str(args.wine_bin / "wineserver")
    env.update(WINEPREFIX=str(prefix), WINEDEBUG="-all",
               WINEDLLOVERRIDES="winemenubuilder.exe,mscoree,mshtml=d;vulkan-1=n",
               RESHADE_DISABLE_GRAPHICS_HOOK="1", VK_DRIVER_FILES=str(args.icd),
               LIBGL_ALWAYS_SOFTWARE="1", GALLIUM_DRIVER="llvmpipe", __GLX_VENDOR_LIBRARY_NAME="mesa")
    game = steam / "steamapps/common/Fixture RDR2" if args.managed else prefix / "drive_c/rhi-fixture"
    log = game / "ReShade.log"
    with (base / "display").open("w+") as display, (base / "xvfb.log").open("w+") as xlog:
        with subprocess.Popen([str(args.xvfb), "-displayfd", str(display.fileno()), "-screen", "0", "800x600x24",
                               "-nolisten", "tcp"], env=env, pass_fds=(display.fileno(),), stdout=xlog, stderr=xlog) as xvfb:
            registered = False
            try:
                for _ in range(50):
                    display.seek(0)
                    number = display.read().strip()
                    if number.isdecimal():
                        break
                    if xvfb.poll() is not None:
                        break
                    time.sleep(0.1)
                if not number.isdecimal():
                    xlog.seek(0)
                    raise RuntimeError("Xvfb did not start: " + xlog.read())
                env["DISPLAY"] = ":" + number
                if args.proton_dir:
                    # runinprefix deliberately skips the setup that stages DXVK/DXGI.
                    run([launcher, "getcompatpath", str(stage)], env=env, timeout=100)
                    system32 = prefix / "drive_c/windows/system32"
                    if not all((system32 / name).is_file() for name in ("dxgi.dll", "winevulkan.json")):
                        raise RuntimeError("Proton did not initialize DXGI and the Wine ICD in the fixture")
                game.parent.mkdir(parents=True, exist_ok=True)
                stage.rename(game)
                if args.proton_dir:
                    env["STEAM_COMPAT_INSTALL_PATH"] = str(game)
                if args.managed:
                    check_managed(base, steam, prefix, game, assets, wine, server, env, args.asi_fixture_dll)
                    return
                exe = game / "rhi-vulkan-probe.exe"
                run([*wine, "reg", "add", KEY, "/v", MANIFEST, "/t", "REG_DWORD", "/d", "0", "/f"], env=env, timeout=60)
                registered = True

                def probe(activation):
                    output = run([*wine, PROBE], cwd=game, env={**env, "RHI_VULKAN_FIXTURE": activation})
                    if "swapchain=created; no frame presented" not in output:
                        raise RuntimeError("No swapchain: " + output)

                probe("0")
                if log.exists():
                    raise RuntimeError("ReShade loaded without process activation")
                probe("1")
                content = log.read_text(encoding="utf-8", errors="replace") if log.is_file() else ""
                if 'Registered add-on "RenoDX"' not in content or "Recreated runtime environment" not in content:
                    raise RuntimeError("ReShade runtime or RenoDX registration missing")
                print("Process activation only: ReShade runtime and RenoDX registered; no frame presented.")
                run([*wine, "reg", "delete", KEY, "/v", MANIFEST, "/f"], env=env)
                registered = False
                log.unlink()
                probe("1")
                if log.exists() or digest(exe) != exe_pin:
                    raise RuntimeError("Layer still loads after removal or probe executable changed")
                print("Registration removed: forced activation no longer loads ReShade; probe executable unchanged.")
            finally:
                try:
                    if registered:
                        subprocess.run([*wine, "reg", "delete", KEY, "/v", MANIFEST, "/f"], env=env, timeout=10, check=False)
                finally:
                    try:
                        subprocess.run([server, "-k"], env=env, timeout=10, check=False)
                    finally:
                        xvfb.terminate()


def check_managed(base, steam, prefix, game, assets, wine, server, env, asi_fixture):
    apps = steam / "steamapps"
    (apps / "libraryfolders.vdf").write_text('"libraryfolders" {}', encoding="utf-8")
    (apps / "appmanifest_1174180.acf").write_text(
        '"AppState" { "appid" "1174180" "installdir" "Fixture RDR2" }', encoding="utf-8")
    documents = prefix / "drive_c/users/steamuser/Documents"
    if documents.is_symlink():  # replace only the disposable Wine template's Documents link
        documents.unlink()
    settings = documents / "Rockstar Games/Red Dead Redemption 2/Settings"
    settings.mkdir(parents=True, exist_ok=True)
    (settings / "system.xml").write_text(
        "<Settings><advancedGraphics><API>kSettingAPI_Vulkan</API></advancedGraphics></Settings>", encoding="utf-8")

    commands = base / "bin"
    commands.mkdir()
    uri_file = base / "steam-uri.txt"
    (commands / "xdg-mime").write_text("#!/bin/sh\nprintf 'fixture-steam.desktop\\n'\n", encoding="utf-8")
    (commands / "xdg-open").write_text('#!/bin/sh\nprintf "%s\\n" "$1" > "$RHI_STEAM_URI_FILE"\n', encoding="utf-8")
    for command in commands.iterdir():
        command.chmod(0o700)
    env = {**env, "PATH": str(commands) + ":" + env["PATH"], "RHI_STEAM_URI_FILE": str(uri_file)}

    def profile(verb, *flags):
        return json.loads(run([*CLI, "vulkan-" + verb, "--steam-root", str(steam), "--json", *flags], env=env))

    foreign = game / "dinput8.dll"
    foreign.write_bytes(b"fixture ASI marker")
    refused = profile("preview", "--steam-options", "")
    if not any("dinput8.dll" in issue for issue in refused["blockers"]):
        raise RuntimeError("The unverified ASI loader was not flagged")
    forbidden = subprocess.run([*CLI, "vulkan-install", "--steam-root", str(steam), "--json", "--steam-options", "",
                                "--review-token", refused["reviewToken"], *assets, "--confirm-offline"], env=env,
                               timeout=45, capture_output=True, text=True)
    if forbidden.returncode != 3 or "dinput8.dll" not in forbidden.stderr or (game / "vulkan-1.dll").exists():
        raise RuntimeError("Blocked RDR2 installation did not fail before writing")
    foreign.unlink()  # only the artificial marker created above

    asi_links = {}
    original_options = ""
    if asi_fixture:
        sources = base / "approved ASI sources"
        sources.mkdir()
        for name in ("dinput8.dll", "Fixture.asi"):
            target = sources / name
            shutil.copyfile(asi_fixture, target)
            link = game / name
            link.symlink_to(target)
            asi_links[link] = (target, digest(target))
        original_options = 'WINEDLLOVERRIDES="dinput8=n,b" %command%'
        env.update(RHI_TEST_EXISTING_ASI="1",
                   WINEDLLOVERRIDES="winemenubuilder.exe,mscoree,mshtml=d;dinput8=n,b;vulkan-1=n")
    asi_flags = ["--keep-asi-from", str(sources)] if asi_fixture else []
    review = profile("preview", "--steam-options", original_options, *asi_flags)
    if review["blockers"] or (game / "vulkan-1.dll").exists():
        raise RuntimeError("Preview was not clean and read-only: " + repr(review["blockers"]))
    if asi_fixture and ('dinput8=n,b;vulkan-1=n' not in review["steamOptions"]["proposal"]
                        or len(review["preservedAsiMods"]) != 2):
        raise RuntimeError("The reviewed launch options or ASI set do not preserve the loader")
    installed = profile("install", "--steam-options", original_options, "--review-token", review["reviewToken"], *assets,
                        *asi_flags, "--confirm-offline")
    if installed["inventory"]["phase"] != "installed" or not installed["inventory"]["wineVulkanRegistryValue"]:
        raise RuntimeError("RDR2 installation and its activation were not committed together")
    profile("config-init", "--confirm-offline")
    launched = profile("launch", "--steam-options", review["steamOptions"]["proposal"], "--confirm-offline")
    if launched["steamUri"] != "steam://rungameid/1174180" or uri_file.read_text().strip() != launched["steamUri"]:
        raise RuntimeError("The expected Steam URI was not delivered to the fixture handler")

    log = game / "ReShade.log"
    exe = "Z:" + str(game / "RDR2.exe").replace("/", "\\")
    for activation in ("0", "1"):
        output = run([*wine, exe], cwd=game, env={**env, "RHI_VULKAN_RDR2": activation})
        if "swapchain=created; no frame presented" not in output:
            raise RuntimeError("No swapchain: " + output)
        if activation == "0" and log.exists():
            raise RuntimeError("The managed Vulkan layer loaded without explicit activation")
        if asi_fixture and "asi-fixture=loaded" not in output:
            raise RuntimeError("The fixture ASI modules did not load alongside the profile")
    content = log.read_text(encoding="utf-8", errors="replace")
    if 'Registered add-on "RenoDX"' not in content or "Recreated runtime environment" not in content:
        raise RuntimeError("The managed Vulkan layer did not load ReShade and RenoDX")
    subprocess.run([server, "-k"], env=env, timeout=10, check=False)
    run([server, "-w"], env=env, timeout=20)

    if not asi_fixture:
        foreign.write_bytes(b"fixture ASI marker added after install")
    kept = {path: digest(path) for path in (game / "RDR2.exe", game / "ReShade.ini", log, foreign)}
    restored = profile("remove", "--confirm-offline")
    if restored["inventory"]["phase"] != "removed" or any((game / name).exists() for name in MANAGED_FILES):
        raise RuntimeError("Managed files were not completely removed")
    if any(digest(path) != expected for path, expected in kept.items()):
        raise RuntimeError("Foreign or user-owned files changed during removal")
    if any(not link.is_symlink() or link.readlink() != target or digest(target) != expected
           for link, (target, expected) in asi_links.items()):
        raise RuntimeError("An existing ASI link or target changed")
    if asi_fixture:
        print("ASI fixture: both game-local linked modules loaded; links and target bytes preserved on removal.")
    value = installed["inventory"]["wineVulkanRegistryValue"]
    query = subprocess.run([*wine, "reg", "query", KEY, "/v", value], env=env, timeout=25, capture_output=True)
    if query.returncode != 1:
        raise RuntimeError("The registry value was not removed")
    print("RDR2 CLI: collision refused, reviewed install, config, Steam URI, Proton load and removal passed.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    def existing_path(value):
        return Path(value).resolve(strict=True)

    for option in ("probe", "xvfb", "icd", "reshade-zip", "loader-zip", "renodx-addon"):
        parser.add_argument("--" + option, required=True, type=existing_path)
    runner = parser.add_mutually_exclusive_group(required=True)
    runner.add_argument("--wine-bin", type=existing_path)
    runner.add_argument("--proton-dir", type=existing_path, help="copy this Proton distribution into the fixture")
    parser.add_argument("--managed", action="store_true", help="exercise the RDR2 Steam profile CLI with a fake Steam client")
    parser.add_argument("--asi-fixture-dll", type=existing_path, help="harmless DLL built from tools/fixtures/asi-probe.c")
    args = parser.parse_args()
    if args.asi_fixture_dll and not args.managed:
        parser.error("--asi-fixture-dll requires --managed")
    if args.managed and not args.proton_dir:
        parser.error("--managed requires --proton-dir")
    with tempfile.TemporaryDirectory(prefix="rhi-vulkan-probe-") as temporary:
        check(args, Path(temporary))


if __name__ == "__main__":
    main()
