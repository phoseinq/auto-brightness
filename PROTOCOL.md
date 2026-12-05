# Serial protocol v1 — ESP8266 -> Windows (VEML7700 telemetry)

Goal: the host must never accept a duplicated, truncated or corrupted reading as real data.
Driven by B1.6: the USB bridge sometimes replays the last USB packet hundreds of times (found while testing a clone board).
One-way telemetry, no ACK / retransmit (a lost sample is counted, not recovered).

## Frame
```
$V1,<boot>,<seq>,<t_ms>,<als>,<white>,<lux>,<gain>,<it_ms>,<st>*<crc>\r\n
```
| Field | Type | Meaning |
|---|---|---|
| `$` | literal | frame start; anything before it on a line is discarded |
| `V1` | literal | protocol version; host rejects unknown versions |
| `boot` | 4 hex, uppercase | random per power-up/reset (`ESP.random()`), tells a reboot apart from a replay |
| `seq` | uint32 decimal, starts at 0 | +1 per frame, never reused within one boot |
| `t_ms` | uint32 decimal | `millis()` when the sample was read |
| `als` | uint16 decimal | raw ALS register (0x04) |
| `white` | uint16 decimal | raw WHITE register (0x05) |
| `lux` | decimal, 2 places | lux as computed on the device (library, with its correction) |
| `gain` | `1/8`, `1/4`, `1`, `2` | ALS gain used for this sample |
| `it_ms` | 25..800 | integration time used |
| `st` | 2 hex | bit0 = I2C read error (fields after `t_ms` invalid), bit1 = ALS saturated (65535) |
| `*` | literal | end of checked region |
| `crc` | 4 hex, uppercase | CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no reflect, xorout 0) over the bytes **between `$` and `*`**, exclusive |

Example (CRC computed and checked):
```
$V1,3F2A,42,21034,1245,2210,83.66,1,100,00*33AC
```
Test vector for both sides: CRC-16/CCITT-FALSE(`123456789`) = `29B1`.

Line length <= 80 bytes; at 5 Hz (200 ms period since 2026-12-04, was 2 Hz) that is ~400 B/s, ~3.5% of a
115200-baud link.

## Why these choices
- **CRC-16, not 8-bit**: a replay flood produces thousands of mis-framed candidates; an 8-bit check lets ~1 in 256
  through, CRC-16 ~1 in 65,536, and it catches every 1–2 bit error and every burst of 16 bits or less.
- **uint32 seq, not 3 digits**: 3 digits wrap every ~8 min at 2 Hz, which makes "old" and "new" ambiguous.
- **boot id**: after a reset seq restarts at 0; without the id the host would drop the new session as duplicates.
- **Text, not binary**: readable in any serial monitor, which is what we debug with today.

## Host rules (in order)
1. Split on `\n`; strip `\r`. Take the substring from the last `$`. Reject if longer than 80 B or no `*`.
2. Recompute CRC over `$`..`*` (exclusive) -> mismatch: count `crc_fail`, drop.
3. Parse 10 fields; wrong count or version != `V1` -> count `malformed`, drop.
4. `boot` differs from the last accepted one -> count `reboot`, reset seq tracking, accept.
5. Same boot and `seq <= last_seq` -> count `duplicate`, drop.
6. Same boot and `seq > last_seq + 1` -> add `seq - last_seq - 1` to `lost`, accept.
7. `st` bit0 set -> keep the frame for counters, do not use its sensor fields.
   `st` bit1 set (ALS = 65535) -> light is above range; `lux` is NOT a measurement (the correction polynomial
   returns nonsense there, e.g. 346,034 lx in test B5c). Show "above range", never the number.
8. Open the port once and keep it open: the clone bridge replays stale data at port open.

The host shows the counters (`ok, crc_fail, malformed, duplicate, lost, reboot`); a validation run passes only with
`crc_fail = malformed = lost = 0` on a clean link, and with the replay flood fully absorbed into `crc_fail`/`duplicate`.

## Out of scope for v1
Commands host -> device, retransmission, binary framing: add only if a real need appears.
