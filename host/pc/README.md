# FlashDock Studio

Windows x64 desktop preview for multi-port UART and [live software protocol analysis](BUS_STREAMS.md), recording, configurable replies and offline replay. The solution uses C# on .NET 10 and Avalonia 12.2.2. Recording and Protocol configuration work without a board. Linux and macOS have no builds or qualification yet.

## Run the preview

Open `build/Studio-UART-win-x64/FlashDock.Studio.exe` from the repository root after publishing. Keep the executable with its supporting files. The folder is local build output and the app is unsigned.

Choose an analyser from **Tools**. The [live packet guide](BUS_STREAMS.md) covers I²C, SPI, CAN, CAN FD, Ethernet, LIN, Modbus RTU/TCP, BLE and NFC. These software streams stop when you leave the tool. In UART, switch between **Live**, **Recording** and **Protocol configuration** in the top bar. Live connections, recording, periodic sends and armed replies continue when you switch views. Disconnect first if you need all output stopped. Closing the main window ends every connection. Export offline work before closing.

### BLE advertising sniffer

Open **Tools → Open BLE → Advertising sniffer → Demo**. Select a row to inspect advertising data. Save the captured rows locally with **Save capture**. **Open replay** plays the recording at the recorded intervals without opening a port. A new demo or capture clears the previous view, so save first. The separate **GATT values** tab retains software packet simulation and rules.

For an approved bench session with the [dedicated dual-core observer](../../firmware/ble_observer/README.md), release the DK port in UART, choose **Refresh**, select its USB serial port and enter the current address of your own test advertiser. Choose **Capture 60 s**. Only after the observer banner does Studio send the address request. **Stop view** and switching tabs disconnect the desktop. The DK ends its passive scan on its own timer. A changing advertiser address requires a new capture with the new address. The original heartbeat firmware cannot receive reports.

The view holds up to 4096 legacy advertising reports. DK uptime, address type, RSSI, event type and payload are available. This cannot follow a connection or record GATT traffic. Queue drops and rejected reports are shown while attached. Keep recordings private. The local ASCII `.fdadv` format uses a first line of `FDADV1 DEMO` or `FDADV1 DK` and ordered FD1 ADV lines, up to 512 KiB. File labels describe provenance and are not authenticated.

### Signal lab

Choose **Tools → Open lab**. This local simulation uses no board pins. Any existing UART sessions continue independently. Choose a source to load its defaults. Edit the values and press **Single** for one window from time zero or **Run** to advance by one horizontal division every 100 ms of nominal UI time. **Stop** freezes the window. Run resumes unchanged settings. Leaving the lab pauses the simulation. The time scale describes simulated time.

- **Sine, triangle, square, sawtooth and DC** feed an ideal 12-bit DAC into an 8, 10, 12 or 16-bit ADC with a shared 3.3 V reference. Try 1 kHz, 2 Vpp and 1.65 V offset. Expect approximately 0.65–2.65 V. RMS includes the DC component. Frequency uses rising crossings of the midpoint between observed extremes.
- **Complementary PWM** delays both rising edges. At 1 kHz, 40% duty and 50 µs dead time the first output is high for 350 µs and the inverse for 550 µs. Both remain low for two 50 µs gaps. The readout shows the sampled high fraction of the first channel.
- **GPIO pattern** repeats one byte per clock tick, D0 first in the display. Try `01 03 07 0F`. Use 1–64 space-separated hex bytes.
- **Quadrature encoder** uses A cycles per mechanical revolution. **Hall feedback** uses pole pairs and repeats the example states 1, 5, 4, 6, 2, 3 with H1 as bit zero. Negative RPM reverses rotation. Zero holds position. Sampled speed is an unsigned estimate from the first channel. These are ideal signals without load or motor dynamics.

Use 16–4096 samples per window. Raise the sample rate to resolve short pulses and increase the sample count to see at least two rising edges. Undersampling can give a plausible but incorrect measurement. Model limits are independent of hardware capabilities.

**Export CSV** saves the displayed window with seconds and either ADC codes and volts or individual digital channels. **JSON preset** shows the last applied settings. Copy the text to keep a preset or paste and apply a new one. For example, try `{"Kind":"Encoder","Rpm":-600,"CyclesPerRev":100,"RateHz":100000,"Samples":400}`. Omitted fields take model defaults. Presets describe source settings only, separate from the packet reply rules.

#### Motor controller tester

Select **Motor controller tester** and choose **Single**. The default 400 ms window starts at rest, targets 600 RPM and reaches about 599 RPM. Try initial speed 300 and target −300 to see reversal. **Run** advances beyond the initial ramp. Choose **Single** to restart.

The simulated controller multiplies the signed speed error by the gain in inverse seconds and limits acceleration in RPM/s. Integrated shaft position produces A and B at the selected cycles per mechanical revolution and H1 to H3 at the selected pole pair count. Phase sets the initial mechanical angle. The speed readout and CSV rpm column come from the simulated shaft. This ideal feedback model omits electrical drive, load, friction and sensor faults.

#### Trigger and cursors

For digital sources, scroll down to **Edge trigger**, select a channel and rising or falling, then choose **Trigger once**. The search starts at time zero across up to eight overlapping windows. Cursor 1 marks the first matching edge with up to 25% of a window before it. If no match occurs the previous capture stays visible. On any trace, click twice to place two cursors at sample positions. A click during scrolling freezes the view. Read the absolute times, interval and reciprocal interval. The reciprocal is the signal frequency only if the interval spans one period.

#### JSON test sequences

Choose **Test sequence → Run tests** to try the built-in motor ramp and PWM checks. Select a row and **Inspect trace** to load its capture and settings. The first failing check is selected automatically. Use **Export CSV** from the trace for its samples. **Save JSON** and **Open JSON** store and load validated sequences. Opening a file replaces the editor without running the tests.

Each step uses an independent source with the same fields as a JSON preset. `StartSample` defaults to 0 and can select a later window, up to 1,000,000,000. For example, check the last 100 ms of the default ramp with this sequence.

~~~json
[
  {
    "Name": "Speed after acceleration",
    "Signal": {
      "Kind": "MotorTester", "InitialRpm": 0, "Rpm": 600,
      "AccelRpmPerSec": 3000, "GainPerSec": 20,
      "CyclesPerRev": 8, "PolePairs": 4, "RateHz": 4000, "Samples": 400
    },
    "StartSample": 1200, "Metric": "FinalRpm", "Min": 598, "Max": 600
  }
]
~~~

| Metric | Meaning |
|---|---|
| `FrequencyHz` | Rising crossing estimate on the analogue signal or first digital channel |
| `HighPercent` | Percentage of first digital channel samples high |
| `MinV`, `MaxV`, `RmsV` | Analogue sample statistics in volts |
| `FinalRpm`, `ErrorRpm` | Motor tester signed final speed or absolute final speed error |

Use 1–32 steps and up to 32,768 characters. Limits are inclusive. Sampling warnings and unavailable measurements fail the affected check. Invalid sequences are rejected before execution. Steps do not carry state across captures or send hardware commands.

### I²C analyser

Choose **Tools → Open I²C → Live capture** for the [software streaming workflow](BUS_STREAMS.md). Choose **Signals & registers** for the logic analyser. The first example reads the virtual thermometer at 0x48. Both the simulator and CSV importer decode SCL and SDA logic levels. The analyser runs offline. Switching tools leaves any active UART sessions running.

1. Click **Scan bus**. The simulator probes 112 seven-bit addresses from 0x08 through 0x77. **Last scan** shows the two responding devices. **All transfers** also includes probes that received an address NACK.
2. Select **0x48 Thermometer** and **Read**. The first row writes register 00. The second starts with a repeated START and reads `09 E6`, or 25.34 °C. Register 0F holds the ID 42. Write one byte to register 02 to change the mode. Other writes receive a data NACK.
3. Choose **0x50 Memory**. Set register 10, enter `AB CD`, click **Write**, set the read count to 2 and click **Read**. Expect `AB CD`. **Clear log** keeps the simulated register values. **Reset devices** restores the demo.
4. Select a transfer to inspect its waveform and raw bytes including the address byte and ACK bits. Filter by address, direction or issues. The simulator offers 100 and 400 kHz, a one-byte register pointer and 1–32 data bytes per operation. The virtual clock is independent of PC time.

**Save signals** exports every sample for **Open CSV**. **Save log** exports only the visible decoded transfers for a spreadsheet. Imported signals remain separate from the simulated log.

The input is UTF-8 CSV with the header `time_us,scl,sda`. Each subsequent row contains an increasing timestamp in microseconds (decimal point), then clock and data levels of 0 or 1. Include idle before START. Capture edges separately. Changes on both lines in the same interval are ambiguous and rejected. Limit files to 4 MiB, 100,000 samples and 4,096 transfers.

The decoder follows [NXP UM10204, Rev. 7.0 (1 October 2021), sections 3.1.4–3.1.11](https://www.nxp.com/docs/en/user-guide/UM10204.pdf). S marks START and Sr marks repeated START. A controller NACK on the final read byte is normal. Ten-bit prefixes are flagged without resolving the extended address. This preview does not sample dev kit pins, drive a physical bus or validate electrical timing.

### Live UART analyser

1. Close other programs holding the desired COM ports. Connect each dev kit via its debugger USB only, leaving the expansion headers disconnected.
2. Choose **Open UART**. Select the STLink virtual COM port or a JLink CDC UART port. Hover over the details for the Windows instance ID. Adapter names and IDs do not identify the firmware. Studio lists ports without opening them.
3. Choose **Restore dev kit defaults** for 115200 baud, 8N1 and no flow control. Select **Connect**. In Text mode the FlashDock demos print a numbered heartbeat each second. If J-Link is silent, disconnect and try its other VCOM port.
4. Choose **Dev kit example**. It recognises the first ten bytes of the heartbeat and button messages. Look for Heartbeat under **Frame log**. The numeric counter remains in the raw text. Try USER on the Nucleo or Button 1 on the DK.
5. Choose **+ Add channel** for another port. Use the channel picker to switch among up to eight channels. With two or more channels in the main window, choose **Open in window** to move the selected channel to its own window. Closing that window returns it to Studio and keeps the connection open. Each retains its own settings, receive history, decoder and send controls. Duplicate ownership is blocked. A pair of COM ports does not automatically forward traffic.
6. **Disconnect** releases the selected port and disarms its rules. Reconnecting is manual. Disconnect before closing a channel.

**Terminal · RX + TX** shows reads and successful driver writes in order with local PC timestamps. Look for RX, TX (manual or preset), TX timer or TX auto. Each row represents a read or write, so a message can span rows. Text escapes line endings. Choose **Raw RX only** for continuous received text. The combined view retains up to 512 blocks and 8 KiB. Use hex for byte accuracy across split UTF-8 characters.

Display formats are UTF-8, ASCII with escaped nonprintable bytes, hex, unsigned decimal and binary. UTF-8 can replace invalid sequences. The raw display keeps 8 KiB per channel. The event view retains 128 entries with local PC processing times. Counters report rolled-off history and serial errors. Timestamps describe PC processing and cannot measure exact wire timing. **Pause view** freezes rendering only. **Clear** resets preview history and counters without interrupting the decoder or disabling automatic replies.

### STM32 instruments

Use the standard STM32 0.4.x firmware for the first check. Leave headers disconnected. In **UART → Live**, select the ST-LINK debugger port, restore dev kit defaults and connect. Choose **Identify → STM32 instruments**. Check for **Passive firmware** before starting. The Nordic board remains independent. Only one instrument can run on a given STM32 at a time. Close the instrument window to resume normal bench commands.

- **UART A, B or two directions** uses independent RX lines at 9600 or 115200 baud. A and B indicate the two sides of a passively observed conversation. The board does not bridge or transmit on either line. Use **Save CSV** and the UART **Recording** page to replay up to 4,096 error-free captured bytes against a JSON decoder. Live bench TX/RX also includes control messages.
- **I²C or SPI trace** takes one 20 ms polled burst. Start before the transfer on a verified fixture. I²C uses the existing edge decoder and exports its signal CSV. SPI uses active-low select, MSB first, eight-bit words and the chosen mode. Capture can miss fast or simultaneous transitions.
- **ADC** plots raw 12-bit samples. Start at 100 samples/s. Idle inputs may float. A changing value on an unconnected pin cannot establish accuracy.
- **Fixture modes** require the [separate firmware](../../firmware/stm32/README.md#fixture-build) and USER held when starting. Controllers perform one transfer. I²C supports a wrapping writable register bank. SPI shifts out repeating bytes with a continuous cursor. Neither sensor executes desktop JSON on the wire. DAC supports DC, sine and triangle. PWM controls frequency and duty. Command acknowledgements do not measure physical outputs.

The board stops periodic activity after about ten seconds. **Stop** requests early termination and reads buffered data. Closing or losing the connection may discard pending records. The debugger link limits sustained traffic. The board queues 4,096 records, drops new records on overflow and reports losses. The last 160 events appear newest first. The plot shows up to 512 samples. Save before starting the next run. See the [instrument protocol](../../protocol/stm32-instruments.md) for rate ranges and CSV field meanings.

### Verify the dev kits

Keep the expansion headers disconnected. Use the onboard debugger USB ports with the bench firmware. Leave other serial terminals closed.

1. In **Live**, choose the debugger COM port, restore the dev kit defaults and connect. Use **+ Add channel** for the other kit. The FlashDock bench controls appear on the supported ST-LINK and J-Link adapter interfaces at the default settings.
2. Select **Bench decoder** and **Identify**. Both select hex display. Identify sends one request. Confirm the expected board before continuing. Choose **Echo test** to check a binary round trip. With bench firmware 0.2.0 or later, choose **Read device status** for the firmware version, supported commands, uptime and receive diagnostics. Repeat after a few seconds to see time advance. Firmware 0.1.0 still supports Identify and Echo but ignores the status request.
3. Choose CSV and **Record**. Pick a private file. Review the [bench decoder](examples/bench.flashdock.json) using **Review replies**. Arm replies only for this isolated test. Click **Challenge** twice about a second apart. Look for an incoming Challenge, a TX auto entry and a Counter accepted frame for each request. The first two counter values should be 00 and 01. Disarm replies.
4. On the STM32, select 9600 or 115200 under LPUART1 and choose **Apply RX**, then **Read RX settings**. Check again after 11 seconds for Off. The control port stays at 115200. Only receive mode is configured. The app does not stream data from the external pins.
5. Press **Stop**, wait for Recording saved and disconnect. Open **Recording**, import `examples/bench.flashdock.json` beside the executable and choose **Apply to replay**. Use **Load recording** to reopen your CSV. Device replies decode on A. PC commands are raw on B. You can also record binary in either direction.

With firmware **0.3.0**, leave repeat and automatic replies off. Choose **Open GPIO monitor** after **Identify** on each channel. Move the two windows side by side. Hold USER or Button 1 to see the button trace and choose **Pulse LED · 2 s** to check red or LED3. Pause suspends new requests. Close the window to resume other bench commands. Disconnecting closes the monitor.

The ten-second plot uses each board’s own clock. Studio waits 100 ms between replies and new requests. Short transitions may be missed, and gaps over 500 ms break the trace. PE7/PE8 and P1.06/P1.07 have no pulls. Unconnected levels have no defined value. The UART recorder can save the raw exchange for terminal replay.

See the [wire format and vectors](../../protocol/uart-bench.md). A USB adapter ID alone cannot confirm which firmware is running. Studio never sends Identify on its own.

### Record and plot

- Choose CSV for UTC time, direction, length and hex per block, or binary for the exact bytes in one direction. Select **Record**, choose a local file and use **Stop** before closing. Recording continues while paused or hidden and through Clear. Keep private captures outside the repository. Check for an incomplete recording warning after a disconnect, serial error or slow disk.
- Switch **Frame log** to **Signal plot** and select a decoded numeric field. Studio keeps the latest 512 samples per signal. The dev kit example recognises text prefixes only. Use a definition with numeric fields such as the thermometer for plotting.

### Load a live definition

Use **Load JSON** on a channel or **Use editor draft** to take a snapshot from the shared editor. The definition applies to future RX bytes only. Editing the offline draft does not change a live channel. Invalid definitions preserve the previous parser and leave replies off. The included [dev kit](examples/devkit.flashdock.json), [thermometer](examples/thermometer.flashdock.json) and [request/reply](examples/echo-test.flashdock.json) files are also published under examples next to the executable.

### Transmit only to known test equipment

- For manual TX, check the COM name on the Send button. Select UTF-8 or ASCII with no ending, LF, CR or CRLF. Hex accepts spaced two-digit bytes with no automatic suffix. The maximum is 1,024 bytes. Successful driver writes appear as TX events. This does not guarantee delivery.
- Enter a message, choose its format and ending, enter a preset name and select **Add preset**. Each button sends its saved bytes immediately. Hover to inspect the bytes. **Save set** and **Load set** transfer up to 16 buttons as a JSON object mapping names to hex strings. Loading replaces this channel's buttons without sending.
- **Repeat** takes a copy of the message and sends it after each interval of 100 to 3,600,000 ms. It skips missed intervals. Use **Stop repeat** before changing a running message. Repeat and automatic replies operate independently and continue when hidden or paused.
- Set **replyHex** to 1–64 space-separated uppercase hex bytes or byte references. In the [dynamic example](examples/dynamic.flashdock.json), an incoming `AA 01 37 55` matches `AA 01 ?? 55`. The template `AA 81 {2} 55` copies byte 2 (zero-based decimal) and sends `AA 81 37 55` after a requested 250 ms. **replyDelayMs** defaults to zero and accepts whole milliseconds through 60,000.
- Review every response with **Review replies** and explicitly select **Arm replies** on the intended port. Import, replay, connect and manual TX never arm a rule. The parser restarts at arming. Only received data triggers replies. An externally echoed transmission can reappear as RX.
- Armed channels continue operating while hidden or paused. **Disarm replies** cancels queued automatic responses. An in-flight write may finish. Disconnect, decoder changes, driver errors, full TX queue on an automatic response or two response triggers less than 100 ms apart stop automatic replies. Check the log before rearming. Up to eight writes can wait per port. Timing depends on Windows, driver buffering and the equipment. No real-time response guarantee.
- The bench firmware accepts binary test commands alongside heartbeat text. Use only a controlled fixture. Opening a port may affect modem control lines.

### Protocol configuration and recording

- **Protocol configuration** shows the JSON v1 message definitions by byte. Select a message to see fixed bytes, wildcards, mapped fields and scale. Import or edit a definition, then choose **Check draft**. **Save checked** saves only a validated draft. Checking a draft leaves the active UART replay unchanged.
- **Recording** uses the same editor. Choose **Apply to replay** to update the active protocol and replay the trace. An invalid definition or malformed input leaves the last successful replay intact.

In **Recording**, choose **Load recording** to open a Studio CSV or BIN file. CSV maps RX to A and all TX to B. Binary uses A for the whole stream. Replay follows file order without reproducing delays or sending anything. It uses the last decoder applied to replay. To use the draft on a live channel, switch to **Live**, select that channel and choose **Use editor draft**.

Import accepts up to 4,096 data bytes and a file size of 256 KiB. Larger recordings remain available for external analysis. The importer rejects oversized files without truncating them.

### Try replay without a board

1. Choose **Open UART** and then **Recording** and check the initial **Interleaved traffic** demo. Expect one raw group from B, Flags = 3 from B and Temperature = 25.34 °C from A.
2. Select **Missing data**. The A gap clears only the A partial frame. B still reports Flags = 3. Filter the events by direction.
3. Choose **Import JSON** to load [the sample](examples/thermometer.flashdock.json) or edit the draft. Change the scale to 0.1 and choose **Apply to replay**. Invalid drafts preserve the working definition and previous results. **Save applied** writes the last accepted decoder.
4. Paste the following into Input blocks and choose **Replay trace**. With the original example the readings are −1 °C and 25.34 °C.

~~~text
A AA 01 FF FF 9C 55
B AA 01 07 09 E6 55
~~~

**Export replay** saves the entire last successful run including both directions, the input, the decoded events and the applied JSON text. The SHA-256 covers the UTF-8 bytes of definitionJson without BOM. To repeat a trace, copy the decoded input string back into the trace editor. A replay export is distinct from a decoder file. Reset demo replaces both editors. Save your changes before resetting or closing.

## V1 limits

Use [the schema](examples/protocol.schema.json) as the authoring reference. The C# parser validates the vocabulary and checks frame ambiguity, bounds and field overlaps. Use integral JSON literals for version and offsets. Scales use .NET decimal precision. Supported field types are u8, i8, u16be, i16be, u16le and i16le. Uppercase literal bytes and ?? consume one byte each. Start with a literal and use the same pattern width for all messages. Fields use zero-based offsets. Signed values use two's complement.

For variable frames, set the top-level **lengthOffset** to the index of a one-byte unsigned length within the pattern. That many payload bytes follow the pattern. Optional top-level **checksum** set to `"xor8"` adds a final XOR byte over the pattern and payload. The total must fit in 64 bytes. Invalid lengths and checksums discard the candidate without triggering a reply. Fields and byte references address the fixed pattern only.

A message can include `"replyIf": {"offset": 3, "equals": 1}` to require a matching byte before generating its reply. Within **replyHex**, `{counter}` starts at zero for each message and increments once per generated response modulo 256. Re-arming or resetting the decoder resets the counters. The final token `{xor8}` emits the XOR of all preceding response bytes. Scheduling uses PC time and has no hard deadline guarantee.

One definition is applied to two independent receive buffers. Enter one block per line with source A or B followed by hex bytes or GAP. Blocks mark decoding order, with no wire timing. Unmatched bytes stay visible. A gap row includes any discarded partial bytes. Limits are 64 KiB of decoder JSON, 32,768 input characters, 4,096 bytes and 4,096 events. The offline analyser does not transmit, capture live data or execute rules.

## Build and test

Use the .NET 10 SDK on Windows x64. Open FlashDock.slnx in an IDE supporting .NET 10 and set FlashDock.Studio as the startup project. A repository-local SDK is also supported through the following PowerShell session, starting at the repository root.

~~~powershell
if (Test-Path .deps/dotnet10/dotnet.exe) {
    $env:DOTNET_ROOT = (Resolve-Path .deps/dotnet10).Path
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}
Set-Location host/pc
dotnet restore FlashDock.slnx --locked-mode
dotnet build FlashDock.slnx -c Release --no-restore
dotnet run --project FlashDock.Tests -c Release --no-build
dotnet run --project FlashDock.Studio -c Release --no-build
~~~

To produce the self-contained folder from host/pc, run

~~~powershell
dotnet publish FlashDock.Studio -c Release -r win-x64 --self-contained true --no-restore -o ../../build/Studio-UART-win-x64
~~~

FlashDock.Core provides the parser and bounded replay model without UI references. FlashDock.Studio handles the desktop shell, storage pickers and virtualized results. FlashDock.Tests is an executable test harness with a nonzero exit on failure. It exercises the decoder, headless Skia rendering and UI state. Optional arguments after `--` give PNG output paths in order for the default and compact analyser, the default launcher and inspector, then the compact launcher and inspector, the default and compact UART views, the simulated reply view, signal plot, bench controls, default and compact I²C views, default and compact software streams and packet JSON editor. These screenshots use synthetic data.

By default the harness uses a simulated serial adapter and opens no physical port. The software stream tests use temporary IPv4 loopback UDP sockets. To opt in to a receive-only demo test, set FLASHDOCK_TEST_PROBE_PORT for that run only to one or more comma-separated known ST-LINK or J-Link COM names. The harness opens the selected adapters concurrently with the demo defaults, checks sequential heartbeats and live decoding after initial buffering, verifies zero TX and disconnects. Confirm the adapter identity before testing. An initial burst of previously buffered messages can appear on connection. The test does not reset or flash either board.

For a separate **active GPIO test** on isolated kits running bench 0.3.0, leave FLASHDOCK_TEST_PROBE_PORT unset and supply the confirmed debugger COM names in FLASHDOCK_TEST_GPIO_PORTS for one run only. After checking receive-only heartbeats, this sends Identify, status, GPIO queries and a two-second onboard LED pulse to each selected kit. It checks readback and expiry, then disconnects. Never select unrelated equipment.

Dependencies are recorded in the per-project NuGet lock files. Restore needs NuGet access or a populated package cache. Review third-party terms before distribution.
