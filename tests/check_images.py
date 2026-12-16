"""Offline checks for one or more full tools/build.py output directories."""
import argparse
import hashlib
from pathlib import Path
import struct
from elftools.elf.elffile import ELFFile


def check(path, base, flash_kb, ram_kb, banner):
    with path.open("rb") as stream:
        elf = ELFFile(stream)
        segments = {segment["p_paddr"]: segment.data() for segment in elf.iter_segments()
                    if segment["p_type"] == "PT_LOAD" and segment["p_filesz"]}
        if base not in segments or any(start < base or start + len(data) > base + flash_kb * 1024
                                       for start, data in segments.items()):
            raise ValueError(f"{path}: unexpected flash address")
        stack, reset = struct.unpack_from("<II", segments[base])
        if stack % 8 or not 0x20000000 < stack <= 0x20000000 + ram_kb * 1024:
            raise ValueError(f"{path}: invalid initial stack")
        if not reset & 1 or not any(a <= reset - 1 < a + len(d) for a, d in segments.items()):
            raise ValueError(f"{path}: invalid Thumb reset handler")
        for text in (banner, b"Heartbeat: %lu", b"Button pressed"):
            if not any(text in data for data in segments.values()):
                raise ValueError(f"{path}: missing {text!r}")

        # Compare flash bytes and addresses, excluding build paths in debug information.
        digest = hashlib.sha256()
        for address, data in sorted(segments.items()):
            digest.update(struct.pack("<II", address, len(data)))
            digest.update(data)
        print(path, digest.hexdigest())
        return digest.digest()


def verify(out):
    st = out / "firmware/stm32/flashdock_example"
    results = [check(st / mode / "flashdock_example.elf", 0x08000000, 2048, 640,
                     b"FlashDock NUCLEO-H563ZI v0.1.0 READY") for mode in ("Debug", "Release")]
    zephyr = out / "nrf5340/nrf5340/zephyr"
    results.append(check(zephyr / "zephyr.elf", 0, 1024, 448,
                         b"FlashDock nRF5340DK cpuapp v0.1.0 READY"))
    config = (zephyr / ".config").read_text(encoding="utf-8").splitlines()
    for flag in ('CONFIG_BOARD_TARGET="nrf5340dk/nrf5340/cpuapp"', "CONFIG_SOC_NRF5340_CPUAPP=y",
                 "CONFIG_UART_CONSOLE=y", "CONFIG_PRINTK=y", "# CONFIG_BT is not set"):
        if flag not in config:
            raise ValueError(f"Unexpected Nordic configuration, expected {flag}")
    return tuple(results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("outputs", nargs="+", type=Path)
    if len({verify(out) for out in parser.parse_args().outputs}) != 1:
        raise SystemExit("Loadable images differ across builds")
    print("Image checks passed. Hardware execution still required.")
