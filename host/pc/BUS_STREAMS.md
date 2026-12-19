# Live software capture in FlashDock Studio

The packet tools work with simulated devices and with software on the same PC. No board firmware, physical pins, network interface, BLE radio or NFC reader is used. **UART** retains its separate live COM workflow. The new tools model transaction bytes and routing. Their clock, baud and service-port fields describe the capture and do not set physical timing.

## First run

1. Open **CAN** and choose **Classic CAN**. For I²C choose **Live capture** next to **Signals & registers**. The Modbus tool switches between RTU and TCP.
2. Select **Simulator**. Set the request and response IDs, request payload and interval or leave the defaults. Choose **Start live**. Inspect RX bytes and the complete frame in the bottom pane. Clear **Follow latest** to inspect an earlier packet.
3. Choose **JSON protocol**. The example is applied at startup. Use **Review replies** and then **Arm replies** for a simulated response. With the default CAN example each accepted request produces a response with an incrementing speed byte.
4. Choose **Record**, select a private file and let it run for a few seconds. Select **Stop recording** and wait for confirmation. **Stop live** also closes the recording and cancels pending replies. **Clear view** clears only the visible history and counts.
5. Choose **Open recording**. Playback starts immediately. Pause, resume or change speed. **Replay** starts the loaded recording again. Playback uses the current applied decoder and the recorded channel settings. It never opens a socket, arms a rule or sends a packet.
6. Stop the stream before changing parameters. Leaving the tool or changing protocol stops software capture, flushes any recording and disarms replies. UART channels remain independent and may still be sending.

## Connect another program

Select **Local UDP feed** and **Start live**. Only IPv4 loopback is bound, at the selected UDP port. Each datagram carries one complete frame as bytes. No text conversion, delimiter or length prefix is added by the feed. A matching armed rule sends a binary response to the originating local socket. Local programs can send data to that port. Use trusted test programs and disarm before switching fixtures. UDP can lose data under load. Packet times reflect when Studio processes the data.

For a round trip, open Classic CAN with its defaults and local UDP port 41402, start, review and arm the example. From the repository root run

```powershell
python tools/stream_example.py can
```

The example sends one local packet, waits up to two seconds and prints the response. On a freshly armed profile expect `00 00 07 E8 03 41 0D 00`. Pass another profile ID from the table or use `--port` to match a changed local port. No external Python packages are needed.

## Profiles and packet formats

The same frames work in the UDP feed and CSV imports. Configured endpoints are validated. A packet with a wrong route, length or checksum is marked rejected and cannot trigger a reply. The simulator's input box takes **only the payload**. Studio adds the appropriate envelope. The packet list shows the payload and the bottom pane shows the entire software frame.

| Profile ID | Default UDP port | Frame and controls |
|---|---:|---|
| i2c | 41400 | One seven-bit address shifted left with direction in bit zero, then 1–64 bytes. Model a register pointer write followed by a read response of the configured length. For actual ACK bits and repeated START inspection use Signals & registers. |
| spi | 41401 | 1–64 bytes, RX MOSI and TX MISO. One configured chip select, SPI mode and clock. The returned data is a logical response, without synchronous edge timing. |
| can | 41402 | Four-byte big-endian identifier then 1–8 data bytes. Set request ID, reply ID and nominal rate. IDs up to 29 bits. |
| can-fd | 41403 | Same ID envelope with 1–8, 12, 16, 20, 24, 32, 48 or 64 bytes. Select the data rate. Both CAN profiles omit physical flags, arbitration and wire CRC. |
| ethernet | 41404 | Ethernet II destination MAC, source MAC, big-endian EtherType and 1–1500 payload bytes. Replies swap MACs. Logical frames omit preamble, padding and FCS. No NIC sniffing. |
| lin | 41405 | Protected ID, 1–8 data bytes and classic or enhanced checksum. IDs 3C and 3D require classic. No break or sync byte. |
| modbus-rtu | 41406 | Unit address, PDU and Modbus CRC low byte first. Configure unit, baud and parity. JSON starts at the function code. |
| modbus-tcp | 41407 | MBAP header and PDU. Replies preserve the transaction ID. The service port is metadata. The local test transport remains UDP. |
| ble | 41408 | GATT characteristic value only. Configure 16-bit service and characteristic UUIDs and ATT MTU. RX models a write, TX a notification. No link-layer packets. |
| nfc | 41409 | Type 2 tag command bytes or response data. The example models a four-page READ from page 04. Select the page range and tag label. No RF framing. |

## Recordings and imports

Studio saves UTF-8 JSON Lines in **.fdlog** files. A header identifies the transport, source, UTC start and settings. The remaining lines contain elapsed milliseconds, RX or TX, and hex bytes. The view keeps 512 packets. Recording stops at 100,000 packets, 32 MiB or 24 hours, whichever comes first. The writer queue holds 512 packets. Check the status for incomplete files. Large or bursty recordings can play more slowly than their recorded rate.

Choose **Open recording** for an existing file or one of the [sample CSVs](examples/streams). The active profile and parameter settings supply missing metadata for CSV. Use UTF-8, the exact header below, elapsed whole milliseconds in nondecreasing order, RX or TX and hex with or without spaces. Example for the Classic CAN defaults

```csv
time_ms,direction,hex
0,RX,00 00 07 E0 02 01 0D
100,TX,00 00 07 E8 03 41 0D 00
```

For earlier I²C signal CSVs, use **Signals & registers → Open CSV → Replay transfers**. This walks through the filtered waveforms every 500 ms for visual inspection. UART CSV and binary captures use **UART → Recording**.

## JSON rules

Use the [v1 schema](examples/protocol.schema.json) with the exact profile ID as `transport`. **Example** puts a template in the editor. **Apply JSON** validates and disarms replies. Save the applied definition separately from recordings. Importing or editing never arms output. A failed validation retains the last valid decoder.

```json
{
  "version": 1,
  "name": "Vehicle speed",
  "transport": "can",
  "messages": [{
    "name": "Speed request",
    "pattern": "02 01 ??",
    "fields": [{"name": "PID", "type": "u8", "offset": 2}],
    "replyIf": {"offset": 2, "equals": 13},
    "replyHex": "03 41 {2} {counter}",
    "replyDelayMs": 100
  }]
}
```

One incoming payload must match one complete rule. Matching never crosses packet boundaries. Address and protocol envelopes are outside the match. The [UART definition limits and field syntax](README.md#v1-limits) apply, including the 64-byte maximum for JSON matching and response generation. Larger frames are still available for inspection and recording within profile limits. Replies must fit the selected protocol. The simulator sends a request every 100–60,000 ms. Automatic output is limited to one response per 100 ms and eight pending replies. Rapid retrigger, queue overflow or an invalid response disarms output. There is no real-time timing guarantee.
