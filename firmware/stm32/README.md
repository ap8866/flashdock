# STM32H563ZI · STM32CubeIDE

1. Open a separate STM32CubeIDE workspace. Import [flashdock_example](flashdock_example) as an existing STM32CubeIDE project and leave **Copy projects into workspace** unchecked. The project uses [shared headers](../common/bringup.h) outside the Eclipse project.
2. Select Debug and click the hammer. Confirm `Debug/flashdock_example.elf` is current. Release uses its own directory.
3. For an authorized test, connect the Nucleo's ST-LINK port CN1. Choose ST-LINK over SWD, check the board identity, set a breakpoint in main and launch Debug. This can program the device. Resume to run. Use the ST-LINK virtual COM port at 115200 8N1, no flow control. Reset with the terminal open.

~~~text
FlashDock NUCLEO-H563ZI v0.4.0 READY
Heartbeat: 0
Heartbeat: 1
Button pressed
~~~

The green LED blinks at 1 Hz. Press USER to toggle yellow. Studio can pulse red for two seconds. A persistent red LED can indicate a console transmission fault. The USER CODE block in MX_GPIO_Init sets PE7 and PE8 as digital inputs without pulls. Leave them disconnected. The STM32 BSP initializes COM1 on USART3 (PD8/PD9). No external UART wiring is needed.

[CubeMX project](flashdock_example/flashdock_example.ioc) generated with CubeMX 6.19.0 and CubeH5 1.7.0. Preserve USER CODE blocks in [main.c](flashdock_example/Core/Src/main.c) on regeneration. This configuration assumes TrustZone disabled and an 8 MHz HSE bypass input from the onboard debugger, with PLL output at 250 MHz. Verify board jumpers and clock routing against [UM3115](https://www.st.com/resource/en/user_manual/um3115-stm32h5-nucleo144-board-mb1404-stmicroelectronics.pdf) if startup stalls. Never change device protection to fit the build.

## Instruments on the development board

The standard CubeIDE build and `python tools/build.py stm32` include passive UART receivers, a short GPIO trace for I²C or SPI and raw ADC input. Use the [Studio walkthrough](../../host/pc/README.md#stm32-instruments) and [instrument contract](../../protocol/stm32-instruments.md). The nRF5340 application remains on its own v0.3.0 bench interface.

| Resource | Current development mapping |
|---|---|
| A and B RX | PB7 LPUART1 and PC11 UART4, no TX |
| I²C | PF1 SCL and PF0 SDA, GPIO trace and fixture controller, I2C2 sensor |
| SPI | PE11 CS, PE12 SCK, PE13 MISO, PE14 MOSI, GPIO trace and fixture controller, SPI4 sensor |
| ADC | PC0 ADC1 channel 10 |
| DAC and PWM | PA5 DAC1 channel 2 and PE9 TIM1 channel 1, fixture only |
| Timing | TIM2 timestamps, TIM6 ADC or DAC update, 250 MHz board clock assumed |

Board-specific setup lives in [instrument_board.c](flashdock_example/Core/Src/instrument_board.c) and [fixture.c](flashdock_example/Core/Src/fixture.c). Reserve these pins and peripherals when regenerating CubeMX. Check the [STM32H563ZI datasheet](https://www.st.com/resource/en/datasheet/stm32h563zi.pdf) and [UM3115](https://www.st.com/resource/en/user_manual/um3115-stm32h5-nucleo144-board-mb1404-stmicroelectronics.pdf) against the physical board. A compiled route does not establish connector access or electrical compatibility.

### Fixture build

`python tools/build.py stm32 --fixture-outputs --out build/fixture` compiles a separate copy with external drivers. Its startup banner includes **FIXTURE OUTPUTS**. To verify both variants run `python tests/check_images.py build/first build/second --fixture build/fixture` with two fresh full builds. This command checks images offline. Keep the fixture image off any unverified setup. Review board revision, loading, isolation, logic levels, pull-ups, target ownership and recovery before any active test. A USER-button check and software timeout cannot protect against a halted core or wiring fault. No motor or power load may be driven directly.

Follow the [bench checklist](../../README.md) and restore only a known-good compatible image.
