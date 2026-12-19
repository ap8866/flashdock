# STM32H563ZI · STM32CubeIDE

1. Open a separate STM32CubeIDE workspace. Import [flashdock_example](flashdock_example) as an existing STM32CubeIDE project and leave **Copy projects into workspace** unchecked. The project uses [shared headers](../common/bringup.h) outside the Eclipse project.
2. Select Debug and click the hammer. Confirm `Debug/flashdock_example.elf` is current. Release uses its own directory.
3. For an authorized test, connect the Nucleo's ST-LINK port CN1. Choose ST-LINK over SWD, check the board identity, set a breakpoint in main and launch Debug. This can program the device. Resume to run. Use the ST-LINK virtual COM port at 115200 8N1, no flow control. Reset with the terminal open.

~~~text
FlashDock NUCLEO-H563ZI v0.3.0 READY
Heartbeat: 0
Heartbeat: 1
Button pressed
~~~

The green LED blinks at 1 Hz. Press USER to toggle yellow. Studio can pulse red for two seconds. A persistent red LED can indicate a console transmission fault. The USER CODE block in MX_GPIO_Init sets PE7 and PE8 as digital inputs without pulls. Leave them disconnected. The STM32 BSP initializes COM1 on USART3 (PD8/PD9). No external UART wiring is needed.

[CubeMX project](flashdock_example/flashdock_example.ioc) generated with CubeMX 6.19.0 and CubeH5 1.7.0. Preserve USER CODE blocks in [main.c](flashdock_example/Core/Src/main.c) on regeneration. This configuration assumes TrustZone disabled and an 8 MHz HSE bypass input from the onboard debugger, with PLL output at 250 MHz. Verify board jumpers and clock routing against [UM3115](https://www.st.com/resource/en/user_manual/um3115-stm32h5-nucleo144-board-mb1404-stmicroelectronics.pdf) if startup stalls. Never change device protection to fit the build.

Follow the [bench checklist](../../README.md) and restore only a known-good compatible image.
