# STM32 instrument verification

Use [the board guide](../../firmware/stm32/README.md) to identify the build and [the Studio steps](../../host/pc/README.md#stm32-instruments) for operation. Record the board and cable revision, firmware digest, measured reference levels, independent capture settings and pass/fail for each check. Keep raw traffic private. No step below is evidence of a physical pass.

## First check with only debugger USB

1. Confirm the probe identity and a verified rollback application. With permission to replace only the STM32 application, program and verify the standard Release image. Stop on any unlock, recovery, protection-change or mass-erase prompt. Keep the Nordic kit independent.
2. Check for the normal v0.4.0 READY banner, heartbeats, Identify and Echo. The instrument window must say **Passive firmware**. Confirm that controller, sensor, DAC and PWM starts are disabled.
3. Start ADC at 100 samples/s, stop early, save CSV and confirm the codes are within 0–4095. Repeat for a full lease. Check timestamps, drop counts and that the heartbeat continues. Floating inputs provide no evidence of accuracy.
4. Start each RX selection, stop and check legacy RX readback is off. Start both short capture modes and check that Studio returns to idle. Unconnected inputs can show noise. Disconnect during capture, wait for the lease to expire, reconnect and verify normal status and GPIO monitoring.

## Later checks with separate verified fixtures

Verify ground reference, loading, bus ownership, voltage limits and connector routing for each test. Start with passive modes. Never interconnect the two development kits based on this checklist.

| Test | Stimulus and evidence |
|---|---|
| UART A and B | Use known independent logic-level sources and short distinct byte sequences. Check direction, order, errors and replay at both rates. Increase traffic to exercise overflow and recovery. |
| I²C trace | Use an independent reference capture and a slow periodic transaction with known pull-ups. Compare address, repeated START, ACK/NACK, data and STOP. Reopen signal CSV in the analyser. |
| SPI trace | Compare short transfers with independent reference traces in all four clock modes. Check chip-select alignment and incomplete transfers. |
| ADC | Compare stable reference levels and a slow waveform against a calibrated instrument. Measure interval error and missed conversions. |
| Controllers | Only with the approved fixture image and a single controller. Verify USER gate, read/write, I²C NACK and stuck-clock timeout, SPI clock phase and return bytes. Confirm idle pins after completion. |
| Sensors | Use a known controller. Check I²C pointer, write, read and wrap. Check SPI preload and cursor continuity. Exercise Stop and lease expiry. |
| DAC and PWM | Use high-impedance measurement equipment only. Verify code versus measured level, duty, frequency, Stop and lease expiry after host loss. Do not connect any motor or power load. |

Return to the passive image after an authorized active session. Review unexplained errors before increasing speed or adding another fixture.
