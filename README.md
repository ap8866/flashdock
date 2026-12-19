# FlashDock

[FlashDock Studio for Windows](host/pc/README.md) includes [software live capture and replay](host/pc/BUS_STREAMS.md) for I²C, SPI, CAN, CAN FD, Ethernet, LIN, Modbus RTU/TCP, BLE and NFC, plus an [I²C logic analyser](host/pc/README.md#i²c-analyser). The [Signal lab](host/pc/README.md#signal-lab) simulates DAC and ADC waveforms, PWM, GPIO, encoders and Hall feedback. It also supports concurrent UART windows with a combined RX/TX terminal, recording, plots, presets, periodic TX, live JSON decoding, opt-in replies and offline replay.

Independent development-board bring-up for a portable embedded engineering tool. Both firmware images blink a status LED at 1 Hz, print a numbered heartbeat and toggle a second LED on a debounced button press. No target, inter-board link, radio service or external power is required.

[STM32 instruments](host/pc/README.md#stm32-instruments) in bench 0.4.0 support two passive UART receivers, short I²C and SPI traces and ADC sampling. A separate fixture build contains controller, sensor, DAC and PWM drivers. Physical verification is pending.

Bench firmware 0.3.0 adds two live GPIO inputs per kit, button and LED readback, and a two-second onboard LED pulse. In Studio, open **UART → Live**, connect each kit on its own channel and choose **Identify → Open GPIO monitor**. Leave the headers disconnected. Unconnected inputs can float. Both kits also support [binary UART test commands](protocol/uart-bench.md) and the [Studio bench workflow](host/pc/README.md#verify-the-dev-kits) over their onboard debugger USB ports.

A separate [nRF5340 DK BLE advertising observer](firmware/ble_observer/README.md) provides a passive capture path for Studio. It requires its own dual-core build and is pending physical verification.

## First bench test

Connect **one board at a time** to its onboard debugger with a data cable. Leave all expansion headers disconnected. Check the board, probe identity, existing firmware and recovery path before programming. Programming replaces firmware. Stop if a utility asks to unlock, recover, change protection or mass erase.

| Project | USB and controls | Expected result |
|---|---|---|
| [STM32CubeIDE guide](firmware/stm32/README.md) | NUCLEO-H563ZI, ST-LINK CN1, blue USER button | Green blinks, yellow toggles |
| [nRF Connect for VS Code guide](firmware/nrf5340/README.md) | nRF5340 DK, interface MCU USB, Button 1 | LED1 blinks, LED2 toggles |

Open the board's virtual serial port at **115200 baud, 8N1, no flow control**. After programming, resume execution if the debugger stops at main. Reset the board with the terminal open. Look for its version and READY line followed by one heartbeat per second. A press lasting at least 50 ms should yield one `Button pressed` message. Holding the button should not repeat it.

For each board, record the board revision and image, capture 60 seconds on three cold boots, check halt/resume and confirm that a known-good image can be restored. Builds and offline checks alone do not establish hardware operation.

## Windows automation

Use STM32CubeIDE 2.3.0 and the complete nRF Connect SDK 3.4.3 with its matching toolchain. The IDE projects also build independently. From the repository root with Python 3.12+ run

~~~powershell
python tools/build.py --out build/check-a
python tools/build.py --out build/check-b
& C:\ncs\toolchains\5f5ef0cea0\opt\bin\python.exe tests/check_images.py build/check-a build/check-b
~~~

Each output path must be new. Without `--out` the script creates a fresh directory under `build`. Select one target with `python tools/build.py stm32` or `python tools/build.py nrf5340`. The script runs CubeIDE headlessly against an isolated copy and runs Nordic west in the installed SDK environment. It never flashes a board.

Override `STM32CUBEIDE_CLI` with the absolute path to `stm32cubeidec.exe` if there are multiple installations or the IDE is outside `C:\ST`. Override `NCS_ROOT` for an SDK Manager directory outside `C:\ncs`. Adjust the toolchain path above if needed. The image test uses pyelftools from Nordic's Python environment and compares loadable contents only. Run `tests/test_button.c` with a host C11 compiler and assertions enabled for button timing tests.

## Source boundaries

Board initialization lives in CubeMX-generated files and Zephyr board descriptions. [Shared code](firmware/common/bringup.h) handles debouncing and the firmware version. Keep both projects in this directory layout. See [third-party notices](THIRD_PARTY.md) for SDK provenance.
