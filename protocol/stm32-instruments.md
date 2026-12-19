# STM32 instruments · bench 0.4.x

Command 09 uses [bench v1 framing](uart-bench.md). Only use this command on identified STM32 bench 0.4.x firmware. The original command mask remains eight bits wide. Do not send instrument commands to the Nordic console. The standard image supports passive modes 1–6. Separate fixture firmware supports modes 7–12 and checks the blue USER button at every active start.

## Requests

The first byte selects the operation. Send exactly one byte for 00 (inspect), 02 (read up to four records) or 03 (stop and retain queued records). Operation 01 starts a new run and replaces any prior stopped capture. Each start contains six bytes followed by at most 16 data bytes.

| Offset | Meaning |
|---|---|
| 0 | 01 |
| 1 | Mode number, decimal below |
| 2 | Parameter P |
| 3 | Option O |
| 4–5 | Rate, unsigned little endian |
| 6 onward | Data |

| Mode | P | O | Rate | Data |
|---|---|---|---|---|
| 1 UART A, 2 UART B, 3 both | A baud profile | B baud profile | 0 | None |
| 4 I²C trace | 0 | 0 | 0 | None |
| 5 SPI trace | Clock mode 0–3 | 0 | 0 | None |
| 6 ADC | 0 | 0 | 1–1000 samples/s | None |
| 7 I²C controller | 7-bit address 0x08–0x77 | Read count 0–16 | 10 or 25 kHz | Optional write bytes. Read or write at least one byte |
| 8 SPI controller | Clock mode 0–3 | 0 | 10 or 25 kHz | 1–16 MOSI bytes |
| 9 I²C sensor | 7-bit address 0x08–0x77 | 0 | 0 | 1–16 initial register bytes |
| 10 SPI sensor | Clock mode 0–3 | 0 | 0 | 1–16 repeating MISO bytes |
| 11 DAC | 0 DC, 1 sine, 2 triangle | 0 | 1–500 Hz, ignored for DC | 12-bit peak code in two little-endian bytes |
| 12 PWM | 0 | Duty 1–99% | 20–10000 Hz | None |

Both UART profiles are mandatory even when only one line is active. Profile 1 selects 9600 and 2 selects 115200 baud, 8N1. An existing command 05 RX lease blocks Start. Stop that lease with 05 profile 00 first.

## Replies

Response 89 contains an eight-byte header and zero to four six-byte records. Every multibyte integer is unsigned little endian. Do not retry an uncertain start automatically. A timeout may follow a completed transfer.

| Byte | Meaning |
|---|---|
| 0 | Result 0 OK, 1 invalid, 2 locked, 3 busy, 4 hardware fault, 5 I²C NACK, 6 timeout |
| 1 | Mode 0 idle or most recent accepted mode |
| 2 | Bit 0 running, bit 1 output-capable fixture image. Neither bit confirms external signal levels |
| 3 | 1 if records remain, 0 otherwise |
| 4–7 | Cumulative drops during this run. Includes missed ADC conversions. UART error records are separate |
| 8 onward | Each record has four timestamp bytes, one key byte and one value byte |

TIM2 counts 100 ns ticks from Start. Timestamps describe firmware observation time. For ADC this is the read of the previous conversion. UART keys 1 and 2 identify A and B. Keys 81 and 82 hex indicate an error with the low four USART ISR bits in the value. Trace key 0 contains I²C SDA and SCL in bits 0 and 1, or SPI CS, SCK, MISO and MOSI in bits 0–3. ADC uses the key as the high byte and value as the low byte. Controller/sensor keys 1 and 2 represent controller-to-sensor and sensor-to-controller bytes. I²C controller output includes address bytes. SPI sensor logs received bytes. DAC and PWM produce no readback records.

Use 02 until running and more both clear. A read consumes records even if the response is lost. No lease renewal, retransmission or flow control is provided. A 4,096-record ring discards new records on overflow. Runs end after a nominal ten seconds of main-loop time or explicit Stop. Capture bursts and controller transfers finish earlier. The software timeout depends on executing firmware and cannot protect a load during a CPU halt.

## Examples

- Inspection with sequence 01 sends `A5 09 01 01 00 AC`.
- Start dual UART at 9600 on both lines using `A5 09 02 06 01 03 01 01 00 00 AA`.
- Read with sequence 07 using `A5 09 07 01 02 A8`.
- Stop with sequence 08 using `A5 09 08 01 03 A6`.

See the [bench workflow](../host/pc/README.md#stm32-instruments) for capture limitations and replay.
