"""Clean Windows builds using STM32CubeIDE and Nordic's matching toolchain. Never flashes."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
FIRMWARE = ROOT / "firmware"
BOARD = "nrf5340dk/nrf5340/cpuapp"
NCS_VERSION = "v3.4.3"
ST_PROJECT = "flashdock_example"


def run(command, cwd, log, env=None):
    print(f"Building in {cwd}, log: {log}", flush=True)
    with log.open("wb") as stream:
        result = subprocess.run(command, cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT)
    if result.returncode:
        print(log.read_text(errors="replace")[-3000:], file=sys.stderr)
        sys.exit(f"Build failed ({result.returncode}), see {log}")


def build_stm32(out, fixture=False):
    ide = os.environ.get("STM32CUBEIDE_CLI")
    if not ide:
        matches = list(Path("C:/ST").glob("*/STM32CubeIDE/stm32cubeidec.exe"))
        if len(matches) != 1:
            sys.exit("Set STM32CUBEIDE_CLI to the full path of stm32cubeidec.exe")
        ide = matches[0]
    # A private copy keeps Eclipse from touching an open IDE workspace or its outputs.
    project = out / "firmware/stm32" / ST_PROJECT
    shutil.copytree(FIRMWARE / "stm32" / ST_PROJECT, project,
                    ignore=shutil.ignore_patterns("Debug", "Release", ".metadata", "*.launch"))
    shutil.copytree(FIRMWARE / "common", out / "firmware/common")
    if fixture:
        # Keep the IDE project and ordinary bench builds passive.
        header = project / "Core/Inc/instrument_board.h"
        header.write_bytes(b"#define FD_FIXTURE_OUTPUTS 1\n" + header.read_bytes())
        print("Fixture build with external outputs. Do not flash without verified wiring.")
    run([ide, "--launcher.suppressErrors", "-nosplash", "-application",
         "org.eclipse.cdt.managedbuilder.core.headlessbuild", "-data", out / "workspace",
         "-import", project, "-build", ST_PROJECT + "/Debug", "-build", ST_PROJECT + "/Release"],
        ROOT, out / "cubeide.log")
    for mode in ("Debug", "Release"):
        image = project / mode / (ST_PROJECT + ".elf")
        if not image.is_file():
            sys.exit(f"Missing {image}, check cubeide.log")
        print(image)


def build_nordic(out, project="nrf5340"):
    base = Path(os.environ.get("NCS_ROOT", "C:/ncs")).resolve()
    sdk = base / NCS_VERSION
    tools = base / "toolchains"
    index = json.loads((tools / "toolchains.json").read_text(encoding="utf-8-sig"))
    bundles = [entry["identifier"]["bundle_id"] for group in index for entry in group["toolchains"]
               if NCS_VERSION in entry["ncs_versions"]]
    if len(bundles) != 1:
        sys.exit(f"Expected one installed toolchain for {NCS_VERSION}, found {bundles}")
    tc = tools / bundles[0]
    env = os.environ.copy()
    # Use the same environment manifest as the SDK manager, scoped to this process.
    for item in json.loads((tc / "environment.json").read_text())["env_vars"]:
        key = item["key"]
        if item["type"] == "relative_paths":
            value = os.pathsep.join(str(tc / path) for path in item["values"])
        else:
            value = item["value"]
        if item.get("existing_value_treatment") == "prepend_to" and key in env:
            value += os.pathsep + env[key]
        env[key] = value
    env["ZEPHYR_BASE"] = str(sdk / "zephyr")
    run([tc / "opt/bin/python.exe", "-m", "west", "build", "--sysbuild", "-b", BOARD,
         "-d", out / project, FIRMWARE / project], sdk, out / "west.log", env)
    check_nordic(out, project)


def check_nordic(out, project):
    zephyr = out / project / project / "zephyr"
    if f'CONFIG_BOARD_TARGET="{BOARD}"' not in (zephyr / ".config").read_text().splitlines():
        sys.exit("Unexpected Nordic board target")
    if project == "ble_observer":
        app = (zephyr / ".config").read_text().splitlines()
        radio = out / project / "ipc_radio/zephyr"
        net = (radio / ".config").read_text().splitlines()
        if not {"CONFIG_BT_OBSERVER=y", "CONFIG_BT_HCI_IPC=y"}.issubset(app) or not {
            'CONFIG_BOARD_TARGET="nrf5340dk/nrf5340/cpunet"', "CONFIG_BT_OBSERVER=y"
        }.issubset(net):
            sys.exit("Unexpected BLE observer configuration")
        for path in (zephyr, radio):
            if not (path / "zephyr.hex").is_file():
                sys.exit(f"Missing image in {path}")
        print(radio / "zephyr.hex")
    print(zephyr / "zephyr.hex")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=["all", "stm32", "nrf5340", "ble_observer"], default="all", nargs="?")
    parser.add_argument("--out", type=Path, help="New directory for a fresh build")
    parser.add_argument("--fixture-outputs", action="store_true",
                        help="STM32 only. Compile the isolated fixture drivers for external outputs")
    args = parser.parse_args()
    if args.fixture_outputs and args.target != "stm32":
        parser.error("--fixture-outputs requires the stm32 target")
    if args.out:
        out = args.out.resolve()
        if out.is_relative_to(FIRMWARE) or out.exists():
            sys.exit("Select a new output directory outside firmware/")
        out.mkdir(parents=True)
    else:
        (ROOT / "build").mkdir(exist_ok=True)
        out = Path(tempfile.mkdtemp(prefix="m1-", dir=ROOT / "build"))
    print(f"Output: {out}", flush=True)
    if args.target in ("all", "stm32"):
        build_stm32(out, args.fixture_outputs)
    if args.target != "stm32":
        build_nordic(out, "ble_observer" if args.target == "ble_observer" else "nrf5340")


if __name__ == "__main__":
    try:
        main()
    except OSError as exc:
        sys.exit(str(exc))
