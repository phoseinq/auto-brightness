#!/usr/bin/env python3
"""Protocol v1 host checker (PROTOCOL.md): live read, validate, print accepted frames, count rejects.

  frames.py LABEL [SECONDS=30] [PORT=auto] [--beeps T1,T2,...]   -> captures/LABEL-<time>.bin + .json
  frames.py --selftest

--beeps: play a PC beep at those seconds (cues for the cover / flashlight test).
Runs on the ESP8266 core's bundled python3 + pyserial; opens with DTR/RTS low (no reset).
"""
import glob, json, os, sys, time

FIELDS = ("ver", "boot", "seq", "t_ms", "als", "white", "lux", "gain", "it_ms", "st")


def crc16(b, c=0xFFFF):  # CRC-16/CCITT-FALSE
    for x in b:
        c ^= x << 8
        for _ in range(8):
            c = ((c << 1) ^ 0x1021) & 0xFFFF if c & 0x8000 else (c << 1) & 0xFFFF
    return c


class Checker:
    def __init__(self):
        self.n = dict(ok=0, crc_fail=0, malformed=0, duplicate=0, lost=0, reboot=0, noise_lines=0)
        self.boot = self.seq = None

    def feed(self, line):
        """One received line (bytes, without '\\n') -> accepted frame dict, or None."""
        i = line.rfind(b"$")
        if i < 0:
            self.n["noise_lines"] += bool(line.strip())
            return None
        f = line[i + 1:].rstrip(b"\r")
        body, star, crc = f.rpartition(b"*")
        if len(f) > 80 or not star:
            self.n["malformed"] += 1
            return None
        try:
            good = len(crc) == 4 and crc16(body) == int(crc, 16)
        except ValueError:
            good = False
        if not good:
            self.n["crc_fail"] += 1
            return None
        p = body.decode("ascii", "replace").split(",")
        if len(p) != len(FIELDS) or p[0] != "V1":
            self.n["malformed"] += 1
            return None
        fr = dict(zip(FIELDS, p))
        try:
            seq = int(fr["seq"])
            fr.update(t_ms=int(fr["t_ms"]), als=int(fr["als"]), white=int(fr["white"]),
                      lux=float(fr["lux"]), st=int(fr["st"], 16), seq=seq)
        except ValueError:
            self.n["malformed"] += 1
            return None
        if fr["boot"] != self.boot:
            if self.boot is not None:
                self.n["reboot"] += 1
            self.boot, self.seq = fr["boot"], None
        elif seq <= self.seq:
            self.n["duplicate"] += 1
            return None
        elif seq > self.seq + 1:
            self.n["lost"] += seq - self.seq - 1
        self.seq = seq
        self.n["ok"] += 1
        return fr


def frame(body):
    return b"$" + body + b"*%04X" % crc16(body)


def selftest():
    assert crc16(b"123456789") == 0x29B1
    assert frame(b"V1,3F2A,42,21034,1245,2210,83.66,1,100,00").endswith(b"*33AC")
    k = Checker()
    f = lambda boot, seq: frame(b"V1,%s,%d,%d,500,900,230.40,1/8,100,00" % (boot, seq, seq * 500))
    assert k.feed(b"\x8c\x1c garbage boot rom") is None                 # noise
    assert k.feed(f(b"AAAA", 0) + b"\r")["seq"] == 0
    assert k.feed(f(b"AAAA", 1))["lux"] == 230.40
    assert k.feed(f(b"AAAA", 1)) is None                                # replayed full frame
    assert k.feed(f(b"AAAA", 2)[:25]) is None                           # truncated
    assert k.feed(f(b"AAAA", 2)[-20:]) is None                          # replayed tail fragment (no '$')
    bad = bytearray(f(b"AAAA", 2)); bad[12] ^= 0x01
    assert k.feed(bytes(bad)) is None                                   # 1-bit flip
    assert k.feed(f(b"AAAA", 5))["seq"] == 5                            # 2,3,4 lost
    assert k.feed(b"xx" + f(b"BBBB", 0))["boot"] == "BBBB"              # reboot, leading junk
    n = k.n
    assert (n["ok"], n["duplicate"], n["lost"], n["reboot"], n["noise_lines"]) == (4, 1, 3, 1, 2), n
    assert (n["crc_fail"], n["malformed"]) == (1, 1), n
    print("selftest OK")


def main(label, secs=30, port="auto", beeps=()):
    sys.path.insert(0, sorted(glob.glob(os.path.expandvars(
        r"%LOCALAPPDATA%\Arduino15\packages\esp8266\hardware\esp8266\*\tools\pyserial")))[-1])
    import serial
    from serial.tools import list_ports
    import winsound
    info = next(p for p in list_ports.comports() if p.vid == 0x0403 and port in ("auto", p.device))
    s = serial.Serial()
    s.port, s.baudrate, s.timeout = info.device, 115200, 0.05
    s.dtr = s.rts = False
    s.open()
    k, raw, rows, buf = Checker(), bytearray(), [], b""
    beeps, t0 = sorted(beeps), time.monotonic()
    print("host_s   seq  t_ms     als   white  lux       st")
    while time.monotonic() - t0 < secs:
        if beeps and time.monotonic() - t0 >= beeps[0]:
            beeps.pop(0)
            winsound.Beep(1175, 250)
        d = s.read(4096)
        raw += d
        buf += d
        *lines, buf = buf.split(b"\n")
        for ln in lines:
            fr = k.feed(ln)
            if fr:
                fr["host_s"] = round(time.monotonic() - t0, 3)
                rows.append(fr)
                print("%7.3f %5d %7d %6d %6d %9.2f %02X" % (fr["host_s"], fr["seq"], fr["t_ms"], fr["als"],
                                                           fr["white"], fr["lux"], fr["st"]), flush=True)
    s.close()
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "captures")
    os.makedirs(out, exist_ok=True)
    base = os.path.join(out, "%s-%s" % (label, time.strftime("%Y%m%d-%H%M%S")))
    open(base + ".bin", "wb").write(bytes(raw))
    summary = dict(label=label, port=info.device, seconds=secs, bytes=len(raw),
                   expected_frames=int(secs * 1000 // 200), **k.n)   # firmware period 200 ms
    json.dump(dict(summary=summary, frames=rows), open(base + ".json", "w"))
    print(json.dumps(summary))


if __name__ == "__main__":
    a = sys.argv[1:]
    if a == ["--selftest"]:
        selftest()
    else:
        beeps = ()
        if "--beeps" in a:
            i = a.index("--beeps")
            beeps = [float(x) for x in a[i + 1].split(",")]
            del a[i:i + 2]
        main(a[0], float(a[1]) if len(a) > 1 else 30, *a[2:3], beeps=beeps)
