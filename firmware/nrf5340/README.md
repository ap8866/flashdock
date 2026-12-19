# nRF5340 DK · nRF Connect for VS Code

1. Install the Nordic extension pack and matching full [SDK v3.4.3](https://github.com/nrfconnect/sdk-nrf/releases/tag/v3.4.3) and toolchain. Open the repository root in VS Code. If needed, use **Open an existing application** on `firmware/nrf5340`.
2. Add a build configuration for **nrf5340dk/nrf5340/cpuapp**. Select the matching toolchain, sysbuild, default `prj.conf`, no extra overlay and the application-local `build` directory. Reload the window if an old target is displayed. The checked-in debug binding assumes this directory. Use a fresh configuration if the cache differs.
3. Click Build. Confirm the board in the build output and in `build/nrf5340/zephyr/.config`. The application folder name alone does not identify the selected board. Use only a newly built image for the correct target.
4. For an authorized test, connect the DK through the interface MCU's debug USB port. Verify the DK and probe identity, select the application core and launch Debug. Debug may flash the board. Resume if stopped at main. Do not select recover, erase all or network-core programming.
5. Open the interface MCU virtual serial port at 115200 8N1, no flow control. Try the other DK COM port if silent. Reset with the terminal open.

~~~text
FlashDock nRF5340DK cpuapp v0.3.0 READY
Heartbeat: 0
Heartbeat: 1
Button pressed
~~~

LED1 blinks at 1 Hz. Button 1 toggles LED2. Zephyr boot banners can precede READY. [Application code](src/main.c) uses Devicetree aliases led0, led1, led2 and sw0. The [bench overlay](app.overlay) assigns P1.06 and P1.07 (D4 and D5) as inputs with no pulls. Leave them disconnected. Studio can pulse LED3 for two seconds. Bluetooth is disabled and sysbuild generates only the application-core image. The project leaves network-core firmware alone.

Follow the [bench checklist](../../README.md). For board details see the [Nordic board definition](https://github.com/nrfconnect/sdk-zephyr/tree/ncs-v3.4.3/boards/nordic/nrf5340dk).
