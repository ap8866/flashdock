# FlashDock UART bench protocol v1

The two isolated kits accept one PC request at a time through the onboard debugger VCOM at 115200 baud, 8N1 with no flow control. Keep expansion headers disconnected. The STM32 owns the test UART. The nRF5340 application core only answers bench requests. No radio, cross-board wiring, native USB endpoints or hardware forwarding are involved.

## Wire format

| Offset | Meaning |
|---|---|
| 0 | A5 hex |
| 1 | Command byte, OR with 80 hex for the response |
| 2 | Sequence byte copied into the response |
| 3 | Unsigned payload length, 0 to 32 bytes |
| 4 onward | Payload followed by one XOR of all previous frame bytes |

Incoming frames with a bad checksum, unsupported command or invalid size receive no response. A partial input expires after more than 200 ms between parser calls. Wait at least 250 ms before retrying a truncated request. Studio waits up to two seconds for a matching command and sequence. A timeout does not guarantee that the operation was skipped. Heartbeats and button text can occur between frames. XOR provides limited corruption detection and no authentication.

| Command in hex | Request | Response payload |
|---|---|---|
| 01 Identify | Empty | 01 for STM32 or 02 for Nordic followed by version 01 |
| 02 Echo | 0–32 bytes | Same bytes |
| 03 Challenge | Empty | Board ID. The armed [bench definition](../host/pc/examples/bench.flashdock.json) can answer this response with command 04. |
| 04 Counter | One byte | Same byte, with response opcode 84 |
| 05 Apply RX | STM32 only, one profile byte | Applied profile or FF on failure |
| 06 Read RX | STM32 only, empty | Current profile from register checks or FF for inconsistent settings |
| 07 Device status | Empty, firmware 0.2.0 onward | 20-byte snapshot, no changes to outputs or monitor lease |
| 08 GPIO | Firmware 0.3.0 onward. Empty to sample, or one byte 01 to pulse and sample | Board ID, state byte, 32-bit little-endian millisecond tick |

LPUART1 profiles are 00 off, 01 receive-only at 9600, 02 receive-only at 115200. Both rates use 8N1. The ten-second lease starts on application. Readback does not extend it. The debugger link remains at 115200. This experiment configures the peripheral without exposing received pin data to Studio. No external pin connection or electrical performance is qualified.

## Device status payload

| Byte offset | Meaning |
|---|---|
| 0, 1 | Board ID and bench protocol version, same as Identify |
| 2–4 | Firmware major, minor and patch as individual bytes |
| 5 | Supported commands. Bit 0 represents command 01 through bit 7 for 08. Firmware 0.2.0 reports 7F on STM32 and 4F on Nordic. Firmware 0.3.0 reports FF and CF respectively. |
| 6 | Maximum bench payload in bytes, currently 32 |
| 7 | Monitor profile, FF on inconsistent register settings, FE when unavailable |
| 8–11 | Millisecond tick at processing time |
| 12–15 | Malformed frames observed since startup |
| 16–19 | Console receive recovery events since startup |

The final three fields are unsigned little-endian 32-bit values and wrap modulo 2³². Tick time is local to each board and wraps after about 49.7 days. A length over 32, failed checksum or incomplete frame expiring on a subsequent byte counts once. Noise before a header and well-framed unsupported commands do not count. STM32 counts console fault recoveries. Nordic counts receive queue overflow recoveries. Each recovery can discard multiple bytes. These counters do not measure all losses.

STM32 firmware 0.4.x also accepts [instrument command 09](stm32-instruments.md). Command 07 retains its original eight-bit mask.

## GPIO snapshots

Check status bit 7 before polling. A 01 payload starts or restarts a two-second onboard indicator pulse. Firmware expires it locally even if the PC stops polling. Empty requests leave it unchanged. No request enables an expansion output.

| State bit | NUCLEO-H563ZI | nRF5340 DK | Value 1 |
|---|---|---|---|
| 0 | PE7 | P1.06 (D4) | Raw high |
| 1 | PE8 | P1.07 (D5) | Raw high |
| 2 | USER | Button 1 | Pressed, instantaneous |
| 3 | Green | LED1 | Heartbeat on |
| 4 | Red | LED3 | Indicator on |

State FF means a GPIO error. Other bits are reserved and must be zero. LED and button values are logical, including on active-low hardware. The header inputs have no internal pulls and can float. Leave them disconnected during USB-only checks. Samples are sequential reads with a local processing timestamp. The two boards have independent clocks. Short pulses can be missed.

## Golden vectors

- On firmware 0.2.0, request status with sequence 03 using `A5 07 03 00 A1`. At tick 0x12345678 with zero counters and STM32 profile 02, expect `A5 87 03 14 01 01 00 02 00 7F 20 02 78 56 34 12 00 00 00 00 00 00 00 00 62`.
- For the same tick and counters on Nordic, expect `A5 87 03 14 02 01 00 02 00 4F 20 FE 78 56 34 12 00 00 00 00 00 00 00 00 AD`.

- With firmware 0.3.0, the same status request returns `A5 87 03 14 01 01 00 03 00 FF 20 02 78 56 34 12 00 00 00 00 00 00 00 00 E3` or `A5 87 03 14 02 01 00 03 00 CF 20 FE 78 56 34 12 00 00 00 00 00 00 00 00 2C` respectively.
- Read GPIO with `A5 08 03 00 AE`. Pulse and sample with `A5 08 02 01 01 AF`.
- Identify with sequence 07 sends `A5 01 07 00 A3`. Expect `A5 81 07 02 01 01 21` on STM32 and `A5 81 07 02 02 01 22` on nRF5340.
- `A5 83 10 01 01 36` is a valid STM32 challenge response. An armed, freshly reset rule generates `A5 04 10 01 00 B0` after a requested 150 ms. Expect `A5 84 10 01 00 30`.
- Changing the final checksum to an incorrect value must suppress the automatic reply.

See the [Studio walkthrough](../host/pc/README.md#verify-the-dev-kits) for recording and replay.
