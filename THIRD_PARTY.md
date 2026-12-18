# Third-party notices

Studio uses [System.IO.Ports](https://www.nuget.org/packages/System.IO.Ports/10.0.16) for serial input and [System.Management](https://www.nuget.org/packages/System.Management/10.0.16) for Windows device metadata.

The [desktop preview](host/pc/README.md) uses [.NET 10](https://github.com/dotnet/runtime), [Avalonia Desktop](https://www.nuget.org/packages/Avalonia.Desktop/12.2.2) and [Fluent themes](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.2.2). Tests use [Avalonia Headless](https://www.nuget.org/packages/Avalonia.Headless/12.2.2). Review the [application dependency lock](host/pc/FlashDock.Studio/packages.lock.json), native libraries and bundled runtime notices before any binary distribution.

STM32CubeMX 6.19.0 generated the NUCLEO-H563ZI project using [STM32CubeH5 v1.7.0](https://github.com/STMicroelectronics/STM32CubeH5/tree/v1.7.0). The project includes selected SDK sources. Retain the copyright and license notices in the files. See the [package inventory](https://github.com/STMicroelectronics/STM32CubeH5/blob/v1.7.0/LICENSE.md).

| Component | Terms and notices |
|---|---|
| CMSIS core and device headers | [Apache-2.0](firmware/stm32/flashdock_example/Drivers/CMSIS/LICENSE.txt) and [device notice](firmware/stm32/flashdock_example/Drivers/CMSIS/Device/ST/STM32H5xx/LICENSE.txt) |
| STM32H5 HAL/LL, Nucleo BSP | [BSD-3-Clause](firmware/stm32/flashdock_example/Drivers/BSD-3-Clause.txt), [HAL notice](firmware/stm32/flashdock_example/Drivers/STM32H5xx_HAL_Driver/LICENSE.txt) and [BSP notice](firmware/stm32/flashdock_example/Drivers/BSP/STM32H5xx_Nucleo/LICENSE.txt) |

The Nordic SDK, Zephyr and toolchains are external build inputs. Check [NCS terms](https://github.com/nrfconnect/sdk-nrf/blob/v3.4.3/LICENSE) and the component licenses of the exact modules used before distributing any binary. No project-wide license has been chosen for the original application code.
