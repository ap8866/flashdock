"""Send one bundled example request to FlashDock Studio on this computer."""
import argparse
import csv
from pathlib import Path
import socket

DEFAULTS = {
    "i2c": 41400, "spi": 41401, "can": 41402, "can-fd": 41403,
    "ethernet": 41404, "lin": 41405, "modbus-rtu": 41406,
    "modbus-tcp": 41407, "ble": 41408, "nfc": 41409,
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=DEFAULTS)
    parser.add_argument("--port", type=int, help="Local UDP port selected in Studio")
    args = parser.parse_args()
    port = args.port if args.port is not None else DEFAULTS[args.profile]
    if not 1024 <= port <= 65535:
        parser.error("Choose a local port between 1024 and 65535.")
    folder = Path(__file__).resolve().parents[1] / "host/pc/examples/streams"
    with (folder / f"{args.profile}.csv").open(encoding="utf-8", newline="") as stream:
        request = bytes.fromhex(next(csv.DictReader(stream))["hex"])
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as client:
        client.settimeout(2)
        client.connect(("127.0.0.1", port))
        client.send(request)
        print("Sent", request.hex(" ").upper())
        try:
            print("Received", client.recv(1514).hex(" ").upper())
        except (TimeoutError, ConnectionRefusedError, ConnectionResetError):
            parser.exit(1, "No response. Check the local feed, port, applied JSON and arming state.\n")


if __name__ == "__main__":
    main()
