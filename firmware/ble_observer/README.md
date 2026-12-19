# FlashDock BLE advertising observer

Optional, separate nRF5340 DK build for [Studio](../../host/pc/README.md#ble-advertising-sniffer). The existing UART bench project and the default all-target build stay independent. No flashing is performed.

From the repository root with NCS v3.4.3 and its matching Nordic toolchain installed, run

~~~powershell
python tools/build.py ble_observer --out build/check-observer
~~~

Use a fresh output directory. In nRF Connect for VS Code, open this folder as its own application with sysbuild enabled, board `nrf5340dk/nrf5340/cpuapp`, default configuration. Check both images under the sysbuild directory.

- `ble_observer/zephyr/zephyr.hex` is the application-core observer.
- `ipc_radio/zephyr/zephyr.hex` is Nordic's network-core controller for HCI IPC.

**Bench release pending.** This project needs both cores. Programming would replace the existing application and change the network core. The bench application's restoration image alone cannot restore the network core. Verify the DK identity and both recovery paths and obtain separate programming approval before a physical test. No unlock, recovery or mass erase is part of this build.

## Interface

The onboard debugger UART uses 115200 baud, 8N1 with no flow control. The board idles after Bluetooth initialization. Studio waits for a complete `FD1 READY` line and requests a single address using `FD1 AA:BB:CC:DD:EE:FF` followed by LF. The DK compares address bytes, reports public or random type and never resolves changing private addresses. A match is a filter, not identity authentication.

The receiver requests passive legacy scanning without duplicate filtering for 60 seconds. It sends a status once a second with the queue drop count. The finite queue can lose reports, including pending records at expiry. Neither the radio nor the UART guarantees complete reception. Example output with synthetic data follows.

~~~text
FD1 READY
FD1 ACTIVE C0:00:00:00:00:01 0
FD1 ADV 42 C0:00:00:00:00:01 1 -58 0 02010603094142
FD1 READY
~~~

Each ADV line carries a wrapping 32-bit uptime in milliseconds, address, address type, RSSI in dBm (127 unavailable), legacy event type 0–3 and up to 31 bytes of advertising data in hex or a dash for empty data. Time is taken at the application callback. There is no channel, CRC, link-layer header, scan response, extended payload or connection following. The firmware does not issue connection or scan requests. `FD1 ERROR` marks an initialization or scanning failure.

## Evidence and limits

Reviewed 18 December 2026 against the installed NCS v3.4.3 and Zephyr 4.4.2 headers, the [Nordic Zephyr observer example](https://github.com/nrfconnect/sdk-zephyr/tree/ncs-v3.4.3/samples/bluetooth/observer) and [Nordic IPC radio](https://github.com/nrfconnect/sdk-nrf/tree/v3.4.3/applications/ipc_radio). This uses the passive scan API. [Nordic's Wireshark sniffer setup](https://academy.nordicsemi.com/courses/bluetooth-low-energy-fundamentals/lessons/lesson-6-bluetooth-le-sniffer/topic/nrf-sniffer-for-bluetooth-le/) lists different supported hardware. Builds and mock serial tests do not establish radio reception, timing or USB behaviour on the DK.
