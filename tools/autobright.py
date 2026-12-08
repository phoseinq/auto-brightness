#!/usr/bin/env python3
r"""Apple-style auto-brightness v2: VEML7700 lux (protocol v1) -> monitor brightness AND contrast over DDC/CI.

  autobright.py            live (the AutoBrightness service runs it as SYSTEM, also on the sign-in screen)
  autobright.py --dry      never writes the monitor
  autobright.py --selftest

Model: one personal curve per channel, pct = a + b*log10(lux), ridge-fitted to the user's own adjustments and
pulled toward a prior (brightness: default rising curve; contrast: flat at the monitor's own value). Points fade
with a 30-day half-life; on day 1 they are kept after 5 s instead of 15 s and weigh double.
Motion: log-domain lux smoothing + hysteresis, then a critically damped follower in perceived-lightness space,
capped at ~1 % per DDC write. Fn keys / Windows slider (keyevents.ps1) and the app's sliders fade over 0.7 s.
Fullscreen apps (reported by the user's app): slow, big room-light changes only.
Data dir %ProgramData%\AutoBrightness (users: read only): autobright.json (points, settings), status.json, log.
cmd\cmd.txt (users: write) carries the app's commands; every value is validated (SYSTEM parses user input).
"""
import ctypes, ctypes.wintypes as w, glob, json, math, os, queue, subprocess, sys, threading, time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import frames  # noqa: E402  (protocol v1 checker)

DATA = os.path.join(os.environ.get("ProgramData", r"C:\ProgramData"), "AutoBrightness")
CFG = os.path.join(DATA, "autobright.json")
STATUS = os.path.join(DATA, "status.json")
CMD = os.path.join(DATA, "cmd", "cmd.txt")   # the only user-writable place; the engine only reads/renames there

B0 = 90 / (3 - math.log10(0.5))   # prior slope, % per decade: default curve 0.5 lx -> 10 %, 1000 lx -> 100 %
PRIOR = (10 - B0 * math.log10(0.5), B0)
LAMBDA_A, LAMBDA_B = 0.01, 1.0     # brightness prior strength; LAMBDA_B = LOO-best on the 16-point session
LAMBDA_B_CON = 1.0                 # contrast: same as brightness (5 flattened two clear points 60/85 to 69/76;
                                   # one point alone stays practically flat: -0.3 %/decade, tested)
HALF_LIFE_DAYS = 30
MIN_SLOPE, MIN_PCT = 5.0, 5        # brightness must rise with light; never fully black
CON_LO, CON_HI = 20, 100           # contrast never driven into an unreadable range
SAME_LIGHT = 0.02                  # decades (~ +/-5 % lux): a save closer than this replaces the old point
DAY1_S = 7 * 86400                 # first week: faster, heavier learning (user: one week, 2026-12-05; was 1 day)
COMMIT_S, COMMIT_DAY1_S = 15.0, 5.0
WEIGHT_DAY1 = 2.0

FS_TAU_MULT, FS_SMOOTH_TIME, FS_HYST = 4.0, 3.0, 10   # fullscreen app: slow and only for big changes
FS_BOOST = 10                      # movie: default +% brightness over the curve (setting fs_boost). Colors: the app
HOLD_DECADES = 0.15                # a manual change is held until room light moves > ~40 % (x/÷ 1.41)
WIN_KEY_STEP = 10                  # Windows moves its brightness 10 % per brightness key press
GRACE_S = 30.0                     # after start / wake: outside changes are adopted, never held or learned
KEY_FADE_S = 0.7                   # s, Fn key / slider change fades over this
ECHO_S = 3.0                       # s, a WMI event equal to our own windows_sync value is our echo
TICK = 0.06                        # s per loop (serial read timeout)
LEARN_POLL = 2.0                   # s between DDC read-backs (changes by other programs)
DDC_RETRY = 5.0                    # s between monitor re-enumerations after a failed write
SAT_LUX = 120000                   # firmware v2 auto-range ceiling (gain 1/8, IT 25 ms)
VCP_BRI, VCP_CON = 0x10, 0x12

# response speed -> lux smoothing up/down (s), follower smooth time (s), max %/s (~1 % per DDC write at 18)
SPEEDS = {"calm": (1.6, 3.2, 1.0, 10.0), "balanced": (0.8, 1.6, 0.6, 18.0), "fast": (0.4, 0.8, 0.35, 30.0)}
TAU_UP, TAU_DOWN, SMOOTH_TIME, MAX_SPEED = SPEEDS["balanced"]
RATES = {"saver": 1000, "normal": 200, "fast": 100}     # sensor frame period (ms), sent to the board
USB_SERIAL = (0x0403, 0x1A86, 0x10C4)               # FTDI, CH340, CP210x USB vendor ids, tried in this order


def _choice(opts):
    def p(v):
        if v not in opts:
            raise ValueError(v)
        return v
    return p


def _int(lo, hi):
    def p(v):
        n = int(v)
        if not lo <= n <= hi:
            raise ValueError(v)
        return n
    return p


def _float(lo, hi):
    def p(v):
        x = float(v)
        if not (lo <= x <= hi) or x != x:
            raise ValueError(v)
        return round(x, 3)
    return p


# user settings: key -> (default, validator). Nothing else is ever accepted from cmd.txt.
SETTINGS = {
    "mode": ("smart", _choice({"smart", "manual"})),
    "speed": ("balanced", _choice(SPEEDS)),
    "min_change": (2, _int(1, 10)),
    "bri_min": (5, _int(0, 100)),
    "bri_max": (100, _int(0, 100)),
    "contrast_learn": (1, _int(0, 1)),
    "fs_slow": (1, _int(0, 1)),
    "hud": (0, _int(0, 1)),
    "sensor_rate": ("normal", _choice(RATES)),
    "lux_scale": (1.0, _float(0.5, 2.0)),
    "lang": ("en", _choice({"fa", "en"})),
    "color": (1, _int(0, 1)),      # read by the app: warmer at night, movie look (GPU ramp + NVIDIA vibrance)
    "fs_boost": (FS_BOOST, _int(0, 30)),       # movie: + % brightness
    "key_step": (2, _int(1, 10)),             # % per brightness key press (Windows itself uses 10; user: 2)
    "night_k": (4500, _int(3000, 6500)),      # app: white point at night, K
    "movie_lift": (20, _int(0, 30)),          # app: shadow lift at full room light, % of the exponent
    "movie_punch": (30, _int(0, 60)),         # app: highlight punch, %
    "movie_vib": (15, _int(0, 40)),           # app: NVIDIA Digital Vibrance over the user's own, of 63
}


def apply_setting(cfg, key, value):
    """Validated update of one setting; returns True if accepted. Keeps bri_min <= bri_max."""
    if key not in SETTINGS:
        return False
    try:
        cfg[key] = SETTINGS[key][1](value)
    except (ValueError, TypeError):
        return False
    if key == "bri_min" and cfg["bri_min"] > cfg["bri_max"]:
        cfg["bri_max"] = cfg["bri_min"]
    if key == "bri_max" and cfg["bri_max"] < cfg["bri_min"]:
        cfg["bri_min"] = cfg["bri_max"]
    return True


# ---- model -----------------------------------------------------------------------------------------
def fit(samples, now=None, prior=PRIOR, lam_b=LAMBDA_B, min_slope=MIN_SLOPE):
    """Ridge fit of pct = a + b*log10(lux) to [lux, pct, unix_t(, weight)] samples, pulled toward `prior`.
    Closed-form 2x2 normal equations; weight = sample weight x 0.5 ** (age / half-life)."""
    now = time.time() if now is None else now
    a0, b0 = prior
    s = sx = sxx = sy = sxy = 0.0
    for p in samples:
        lux, pct, t = p[0], p[1], p[2]
        wt = (p[3] if len(p) > 3 else 1.0) * 0.5 ** (max(0.0, now - t) / 86400 / HALF_LIFE_DAYS)
        x = math.log10(max(lux, 0.01))
        s, sx, sxx, sy, sxy = s + wt, sx + wt * x, sxx + wt * x * x, sy + wt * pct, sxy + wt * x * pct
    m11, m12, m22 = s + LAMBDA_A, sx, sxx + lam_b
    r1, r2 = sy + LAMBDA_A * a0, sxy + lam_b * b0
    det = m11 * m22 - m12 * m12
    a, b = (r1 * m22 - m12 * r2) / det, (m11 * r2 - m12 * r1) / det
    if min_slope is not None and b < min_slope:   # inverted data: pin the slope, refit the offset only
        b = min_slope
        a = (r1 - m12 * b) / m11
    return a, b


def curve(model, lux, lo=MIN_PCT, hi=100):
    """Value for lux from the fitted model, clamped to [lo, hi]."""
    a, b = model
    return min(float(hi), max(float(lo), a + b * math.log10(max(lux, 0.01))))


def learn(samples, lux, pct, now=None, weight=1.0):
    """Add an adjustment. Only a re-adjustment at the same light (lux within ~5 %, sensor noise) replaces
    the older point; anything else is new data and is kept."""
    now = time.time() if now is None else now
    x = math.log10(max(lux, 0.01))
    keep = [p for p in samples if abs(math.log10(max(p[0], 0.01)) - x) >= SAME_LIGHT]
    p = [round(lux, 2), int(pct), round(now)] + ([weight] if weight != 1.0 else [])
    return sorted(keep + [p])


def loo_rms(samples, now=None, **kw):
    """Leave-one-out RMS error (%): how well the curve predicts a light level it was not taught."""
    if not samples:
        return None
    lo, hi = kw.pop("lo", MIN_PCT), kw.pop("hi", 100)
    errs = [p[1] - curve(fit(samples[:i] + samples[i + 1:], now, **kw), p[0], lo, hi) for i, p in enumerate(samples)]
    return math.sqrt(sum(e * e for e in errs) / len(errs))


def describe(model, lo=MIN_PCT, hi=100):
    return ", ".join("%g lx->%d%%" % (l, round(curve(model, l, lo, hi))) for l in (1, 10, 100, 1000))


def load_state():
    if not os.path.exists(CFG):
        return {}
    st = json.load(open(CFG))
    if "samples" not in st and "anchors" in st:   # oldest format: keep only taught points
        st["samples"] = [[l, p, round(time.time())] for l, p in st["anchors"] if l not in (0.5, 40, 1000)]
    return st


def save_state(st):
    tmp = CFG + ".tmp"
    with open(tmp, "w") as f:
        json.dump(st, f)
    os.replace(tmp, CFG)


# ---- motion ----------------------------------------------------------------------------------------
def still_holding(hold, lf):
    """A manual choice made at log-lux `hold` stays in force until the room light really changes. Without this
    the curve, averaged over many points, pulls the screen straight back (bug found 2026-12-04)."""
    return hold is not None and abs(lf - hold) <= HOLD_DECADES


def key_step(v, before, cur, step):
    """A brightness key moved Windows by a multiple of 10 from what we last set it to: use it as a direction only,
    `step` % per press from where the monitor is. Anything else (the Windows slider, other apps) is taken as is."""
    d = v - before
    if d and d % WIN_KEY_STEP == 0:
        return max(0, min(100, cur + d // WIN_KEY_STEP * step))
    return v


class KeySteps:
    """Brightness keys at our own step, with Windows' own bar riding along: each press moves the monitor `step` %,
    and Windows is set to that same value at once, so its bar moves 2 by 2 too (user, 2026-12-05). A press is
    measured from what we last set Windows to, or, if Windows had not applied that yet, from its own last value."""

    def __init__(self):
        self.win, self.prev = None, None

    def peek(self, v, cur, step):
        """The value a key press to `v` means, or None when it is not a key press. Changes nothing."""
        for base in (self.win, self.prev):
            if base is not None and v != base and (v - base) % WIN_KEY_STEP == 0:
                return max(0, min(100, cur + (v - base) // WIN_KEY_STEP * step))
        return None

    def press(self, v, cur, step):
        """Returns (value for the monitor, set Windows to it now?)."""
        stepped = self.peek(v, cur, step)
        self.prev = v
        return (v, False) if stepped is None else (stepped, True)   # None: the Windows slider or another app

    def synced(self, v):
        self.win = int(v)

def smooth(lf, lux, dt, mult=1.0, up=None, down=None):
    """Log-domain EMA; returns new filtered log10(lux)."""
    x = math.log10(max(lux, 0.01))
    if lf is None:
        return x
    tau = ((up or TAU_UP) if x > lf else (down or TAU_DOWN)) * mult
    return lf + (x - lf) * (1 - math.exp(-dt / tau))


class Follower:
    """Critically damped spring (SmoothDamp) toward the target, in perceived-lightness space (cube root
    of luminance): starts and stops gently, low steps stay small, keeps its speed when the target moves."""

    def __init__(self, pct):
        self.u, self.v = max(pct, 0) ** (1 / 3), 0.0

    @property
    def pct(self):
        return self.u ** 3

    def step(self, target, dt, smooth_time, max_speed=None):
        tgt = max(target, 0) ** (1 / 3)
        om = 2.0 / smooth_time
        x = om * dt
        e = 1.0 / (1 + x + 0.48 * x * x + 0.235 * x * x * x)
        change = self.u - tgt
        temp = (self.v + om * change) * dt
        self.v = (self.v - om * temp) * e
        u = tgt + (change + temp) * e
        if (tgt - self.u > 0) == (u > tgt):         # never overshoot
            u, self.v = tgt, 0.0
        old = self.pct                              # speed cap: DDC takes ~62 ms per write (measured)
        lim = (max_speed or MAX_SPEED) * dt
        if abs(u ** 3 - old) > lim:
            u = (old + math.copysign(lim, u ** 3 - old)) ** (1 / 3)
            self.v = (u - self.u) / dt
        self.u = u
        return self.pct

    def settled(self, target):
        """Within 1 % (one DDC step): the caller snaps to the target (the spring's tail would linger)."""
        return abs(self.pct - target) < 1.0


class KeyFade:
    """Fade for a Fn key / slider change: time-based over KEY_FADE_S whatever the size, ease-in-out; a new key
    mid-fade continues from where it is with ease-out only, so repeated presses never stall."""

    def __init__(self, start, goal, now, ease_in=True):
        self.start, self.goal, self.t0, self.ease_in = start, goal, now, ease_in

    def value(self, now):
        u = min(1.0, (now - self.t0) / KEY_FADE_S)
        k = u * u * (3 - 2 * u) if self.ease_in else 1 - (1 - u) * (1 - u)
        return self.start + (self.goal - self.start) * k

    def done(self, now):
        return now - self.t0 >= KEY_FADE_S


# ---- DDC/CI ----------------------------------------------------------------------------------------
class _PM(ctypes.Structure):
    _fields_ = [("h", w.HANDLE), ("d", w.WCHAR * 128)]


def ddc_handles():
    dx, u32 = ctypes.WinDLL("dxva2"), ctypes.WinDLL("user32")
    proc = ctypes.WINFUNCTYPE(w.BOOL, w.HMONITOR, w.HDC, ctypes.POINTER(w.RECT), w.LPARAM)
    dw = ctypes.POINTER(w.DWORD)                          # argtypes: 64-bit handles must not be truncated
    dx.GetNumberOfPhysicalMonitorsFromHMONITOR.argtypes = [w.HMONITOR, dw]
    dx.GetPhysicalMonitorsFromHMONITOR.argtypes = [w.HMONITOR, w.DWORD, ctypes.POINTER(_PM)]
    dx.GetVCPFeatureAndVCPFeatureReply.argtypes = [w.HANDLE, w.BYTE, ctypes.c_void_p, dw, dw]
    dx.SetVCPFeature.argtypes = [w.HANDLE, w.BYTE, w.DWORD]
    u32.EnumDisplayMonitors.argtypes = [w.HDC, ctypes.c_void_p, proc, w.LPARAM]
    hs = []

    def cb(hm, hdc, rc, lp):
        n = w.DWORD()
        if dx.GetNumberOfPhysicalMonitorsFromHMONITOR(hm, ctypes.byref(n)) and n.value:
            arr = (_PM * n.value)()
            if dx.GetPhysicalMonitorsFromHMONITOR(hm, n, arr):
                hs.extend(p.h for p in arr)
        return True
    u32.EnumDisplayMonitors(None, None, proc(cb), 0)
    return dx, [h for h in hs if ddc_get(dx, h) is not None]


def ddc_get(dx, h, code=VCP_BRI):
    cur, mx = w.DWORD(), w.DWORD()
    for _ in range(3):
        if dx.GetVCPFeatureAndVCPFeatureReply(h, code, None, ctypes.byref(cur), ctypes.byref(mx)):
            return cur.value
        time.sleep(0.05)
    return None


def ddc_set(dx, hs, v, code=VCP_BRI):
    return sum(bool(dx.SetVCPFeature(h, code, int(v))) for h in hs)


class Bus:
    """The monitors' DDC handles plus one lock: one transaction on the bus at a time, for both channels."""

    def __init__(self, dx, hs):
        self.dx, self.hs, self.lock, self.last_retry = dx, hs, threading.Lock(), 0.0

    def read(self, code):
        with self.lock:
            return ddc_get(self.dx, self.hs[0], code) if self.hs else None

    def write(self, code, v):
        with self.lock:
            return bool(self.hs) and ddc_set(self.dx, self.hs, v, code) > 0

    def refresh(self):                      # monitor slept / display reconfigured
        if time.monotonic() - self.last_retry > DDC_RETRY:
            self.last_retry = time.monotonic()
            with self.lock:
                self.dx, self.hs = ddc_handles()


class DdcWriter(threading.Thread):
    """Writes the newest wanted value of one VCP code as fast as DDC allows (~62 ms per write, measured)
    without blocking the main loop; intermediate values that went stale meanwhile are skipped."""

    def __init__(self, bus, code, level, dry):
        super().__init__(daemon=True)
        self.bus, self.code, self.dry = bus, code, dry
        self.cv = threading.Condition()
        self.want = self.written = level

    def set(self, v):
        with self.cv:
            self.want = int(v)
            self.cv.notify()

    def adopt(self, v):                     # the monitor already shows v (changed elsewhere): no write
        with self.cv:
            self.want = self.written = int(v)

    def idle(self):
        return self.want == self.written

    def read(self):
        return self.bus.read(self.code) if self.bus else None

    def run(self):
        while True:
            with self.cv:
                while self.want == self.written:
                    self.cv.wait()
                v = self.want
            if self.dry or self.bus.write(self.code, v):
                self.written = v
            else:
                self.bus.refresh()
                time.sleep(0.2)


# ---- channel: one learned, smoothly driven monitor setting -----------------------------------------
class Channel:
    """Brightness or contrast: learned points + model, follower for automatic moves, a fade for manual moves,
    and the hold / commit rules for manual changes (held at once, learned only if kept)."""

    def __init__(self, name, writer, samples, prior, lam_b, min_slope, lo, hi):
        self.name, self.wr, self.samples = name, writer, samples
        self.prior, self.lam_b, self.min_slope, self.lo, self.hi = prior, lam_b, min_slope, lo, hi
        self.model = self.refit()
        self.cur = writer.want
        self.target = self.cur
        self.fol, self.fade = Follower(self.cur), None
        self.hold = self.pending = None
        self.moving = False
        self.boost = 0                      # added on top of the curve (movie mode); never learned

    def refit(self, now=None):
        self.model = fit(self.samples, now, self.prior, self.lam_b, self.min_slope)
        return self.model

    def goal(self, lf, lo=None, hi=None):
        hi = self.hi if hi is None else hi
        return min(hi, int(round(curve(self.model, 10 ** lf, self.lo if lo is None else lo, hi))) + self.boost)

    def manual(self, v, lf, now, learn_it, commit_s, undo=2):
        """The user set v (key, slider, other program). Fade there; hold it; learn it after commit_s.
        Putting it back near what auto wants within the window is an undo: nothing is learned."""
        v = max(0, min(100, int(v)))
        base = self.fade.value(now) if self.fade is not None else float(self.wr.want)
        self.fade = KeyFade(base, v, now, ease_in=self.fade is None)
        self.moving, self.fol, self.cur = False, Follower(v), v
        if not learn_it or lf is None:
            return "set"
        if abs(v - self.target) <= undo:
            undone = self.hold is not None
            self.hold = self.pending = None
            return "undone" if undone else "auto"
        self.hold, self.pending = lf, (max(0, v - self.boost), lf, now, commit_s)   # learn the curve's value
        return "held"

    def adopt(self, v, lf, now, learn_it, commit_s):
        """Same as manual(), for a change another program already made on the monitor (no fade)."""
        res = self.manual(v, lf, now, learn_it, commit_s)
        self.fade = None
        self.wr.adopt(v)
        return res

    def tick(self, now, dt, lf, drive, hyst, smooth_time, max_speed):
        """One loop step: fade a manual change, or follow the curve. Returns True when an automatic move ended."""
        if self.fade is not None:
            self.wr.set(int(round(self.fade.value(now))))
            if self.fade.done(now):
                self.fade = None
            return False
        if not drive or self.hold is not None:
            return False
        if not self.moving and abs(self.target - self.wr.want) >= hyst:
            self.moving = True
        if self.moving:
            self.cur = int(round(self.fol.step(self.target, dt, smooth_time, max_speed)))
            self.wr.set(self.cur)
            if self.fol.settled(self.target):
                self.moving, self.fol, self.cur = False, Follower(self.target), self.target
                self.wr.set(self.target)
                return True
        return False

    def commit(self, now, weight):
        """Learn a held manual value once it has stayed long enough; returns the learned (lux, pct) or None."""
        if self.pending is None or now - self.pending[2] < self.pending[3]:
            return None
        v, lf = self.pending[0], self.pending[1]
        self.samples = learn(self.samples, 10 ** lf, v, weight=weight)
        self.refit()
        self.pending = None
        return 10 ** lf, v

    def release_hold(self, lf):
        if self.hold is not None and not still_holding(self.hold, lf):
            self.hold = None
            return True
        return False


# ---- Windows glue ----------------------------------------------------------------------------------
PS = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), r"System32\WindowsPowerShell\v1.0\powershell.exe")


class WinSync:
    """Tell Windows the new level (WMI brightness of the laptop panel) so the Fn keys and the Windows slider start
    from where the monitor really is. One PowerShell stays open and sets each value as it arrives on stdin: a fresh
    PowerShell per value took 0.5-1 s, long enough for Windows' bar to show the laptop's own +10 first and then
    visibly jump (user, 2026-12-05). The WMI event comes back as an echo, which run() ignores."""

    SCRIPT = ("$m = Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightnessMethods -EA SilentlyContinue; "
              "while ($null -ne ($l = [Console]::In.ReadLine())) { if ($l -match '^\\d+$') { try { "
              "$m | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{Timeout=[uint32]1; Brightness=[byte][int]$l} "
              "-EA Stop | Out-Null } catch { $m = Get-CimInstance -Namespace root/wmi -ClassName "
              "WmiMonitorBrightnessMethods -EA SilentlyContinue } } }")

    def __init__(self, bind):
        self.bind, self.p, self.lock = bind, None, threading.Lock()

    def __call__(self, v):
        with self.lock:                                       # the key thread and the main loop both write
            self._send(v)

    def _send(self, v):
        for _ in range(2):                                    # a dead helper (WMI hiccup, session change): restart once
            try:
                if self.p is None or self.p.poll() is not None:
                    self.p = subprocess.Popen([PS, "-NoProfile", "-NonInteractive", "-Command", self.SCRIPT],
                                              stdin=subprocess.PIPE, creationflags=0x08000000)
                    self.bind(self.p)
                self.p.stdin.write(b"%d\n" % int(v))
                self.p.stdin.flush()
                return
            except OSError:
                self.p = None

class _JobLimits(ctypes.Structure):          # JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64 layout)
    _fields_ = [("PerProcessUserTimeLimit", ctypes.c_int64), ("PerJobUserTimeLimit", ctypes.c_int64),
                ("LimitFlags", w.DWORD), ("MinimumWorkingSetSize", ctypes.c_size_t),
                ("MaximumWorkingSetSize", ctypes.c_size_t), ("ActiveProcessLimit", w.DWORD),
                ("Affinity", ctypes.c_size_t), ("PriorityClass", w.DWORD), ("SchedulingClass", w.DWORD),
                ("IoInfo", ctypes.c_uint64 * 6), ("ProcessMemoryLimit", ctypes.c_size_t),
                ("JobMemoryLimit", ctypes.c_size_t), ("PeakProcessMemoryUsed", ctypes.c_size_t),
                ("PeakJobMemoryUsed", ctypes.c_size_t)]


def kill_with_us():
    """A job object that kills every process in it when this engine dies. The service stops the engine with
    TerminateProcess, so without it keyevents.ps1 would be left running as an orphan after every restart."""
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateJobObjectW.restype = w.HANDLE
    job = k32.CreateJobObjectW(None, None)
    info = _JobLimits(LimitFlags=0x2000)        # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    k32.SetInformationJobObject.argtypes = [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD]
    k32.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info))   # JobObjectExtendedLimitInformation
    k32.AssignProcessToJobObject.argtypes = [w.HANDLE, w.HANDLE]
    return lambda proc: k32.AssignProcessToJobObject(job, int(proc._handle))


class KeyEvents:
    """Brightness the user set with the Fn keys / Windows slider, from keyevents.ps1 (one WMI event per line).
    Restarted if it dies (WMI not ready at boot, service restart); dies with the engine (job object)."""

    def __init__(self, fast=None):
        self.q, self.p, self.next_try, self.fast = queue.Queue(), None, 0.0, fast
        try:
            self.bind = kill_with_us()
        except OSError:
            self.bind = lambda proc: None

    def poll(self):
        now = time.monotonic()
        if (self.p is None or self.p.poll() is not None) and now >= self.next_try:
            self.next_try = now + 5
            try:
                self.p = subprocess.Popen([PS, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                                           "-File", os.path.join(HERE, "keyevents.ps1")],
                                          stdout=subprocess.PIPE, creationflags=0x08000000)
                self.bind(self.p)
                threading.Thread(target=self._pump, args=(self.p,), daemon=True).start()
            except OSError:
                self.p = None
        out = []
        while True:
            try:
                out.append(self.q.get_nowait())
            except queue.Empty:
                return out

    def _pump(self, p):
        for ln in p.stdout:
            try:
                v = int(ln.strip())
            except ValueError:
                continue
            if self.fast:
                try:
                    self.fast(v)
                except Exception as e:                        # never lose the event over the shortcut
                    log("key shortcut failed: %s" % e)
            self.q.put(v)


class SessionEnd(threading.Thread):
    """Sign-out / shutdown: the sensor port must be closed before Windows kills the engine. Killed with the port open,
    the FTDI driver kept COM3 "open" with no handle anywhere until the board was replugged (2026-12-07/08).
    A hidden top-level window gets WM_QUERYENDSESSION (a message-only window would not: it is a broadcast; and with
    user32 loaded the console handler gets no CTRL_LOGOFF_EVENT); the console handler covers close / shutdown.
    Either sets `ending` and waits up to wait_s for the main loop to close the port and set `closed`."""

    def __init__(self, wait_s=3.0):
        super().__init__(daemon=True)
        self.wait_s, self.hwnd = wait_s, None
        self.ending, self.closed, self.ready = threading.Event(), threading.Event(), threading.Event()

    def _end(self):
        self.ending.set()
        self.closed.wait(self.wait_s)

    def run(self):
        u32, k32 = ctypes.WinDLL("user32"), ctypes.WinDLL("kernel32")
        LRESULT = ctypes.c_ssize_t
        WNDPROC = ctypes.WINFUNCTYPE(LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)
        u32.DefWindowProcW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
        u32.DefWindowProcW.restype = LRESULT
        u32.CreateWindowExW.restype = w.HWND
        u32.CreateWindowExW.argtypes = [w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, ctypes.c_int, ctypes.c_int,
                                        ctypes.c_int, ctypes.c_int, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID]

        def proc(hwnd, msg, wp, lp):
            if msg == 0x11:                       # WM_QUERYENDSESSION
                self._end()
                return 1
            if msg == 0x16 and not wp:            # WM_ENDSESSION(FALSE): cancelled, the sensor may come back
                self.ending.clear()
                self.closed.clear()
                return 0
            return u32.DefWindowProcW(hwnd, msg, wp, lp)

        class WNDCLASSW(ctypes.Structure):
            _fields_ = [("style", w.UINT), ("proc", WNDPROC), ("cls", ctypes.c_int), ("wnd", ctypes.c_int),
                        ("inst", w.HINSTANCE), ("icon", w.HICON), ("cursor", w.HANDLE), ("bg", w.HBRUSH),
                        ("menu", w.LPCWSTR), ("name", w.LPCWSTR)]
        self._proc = WNDPROC(proc)                # kept alive: ctypes callbacks die with their last reference
        name = "autobright-session-end-%d" % id(self)
        u32.RegisterClassW(ctypes.byref(WNDCLASSW(proc=self._proc, name=name)))
        self.hwnd = u32.CreateWindowExW(0, name, name, 0, 0, 0, 0, 0, None, None, None, None)   # never shown

        HANDLER = ctypes.WINFUNCTYPE(w.BOOL, w.DWORD)
        def ctrl(kind):                           # 2 close, 5 logoff, 6 shutdown; Ctrl+C/Break: Python's own
            if kind in (2, 5, 6):
                self._end()
            return False                          # then the default handler ends the process
        self._ctrl = HANDLER(ctrl)
        k32.SetConsoleCtrlHandler(self._ctrl, True)
        self.ready.set()
        msg = w.MSG()
        while u32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            u32.TranslateMessage(ctypes.byref(msg))
            u32.DispatchMessageW(ctypes.byref(msg))


def single_instance():
    """Global: one engine per machine (a stray user copy would open the sensor port and fight over DDC)."""
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateMutexW.restype = w.HANDLE
    h = k32.CreateMutexW(None, False, "Global\\autobright-veml7700")
    if ctypes.get_last_error() == 183:       # ERROR_ALREADY_EXISTS
        sys.exit("autobright is already running")
    return h


def read_cmds():
    """App commands, one per line. Rename-then-read so a line written meanwhile is not lost."""
    try:
        os.replace(CMD, CMD + ".proc")
        with open(CMD + ".proc") as f:
            return [ln.split()[:3] for ln in f.read(65536).splitlines() if ln.strip()]
    except OSError:
        return []


def put_status(**kv):
    try:
        with open(STATUS + ".tmp", "w") as f:
            json.dump(dict(kv, t=time.time()), f)
        os.replace(STATUS + ".tmp", STATUS)
    except OSError:
        pass


def log(msg):
    print(time.strftime("%H:%M:%S "), msg, flush=True)


def open_log(path):
    """A new, line-buffered log; the previous engine's one is kept as <path>.1 (its last lines say how it ended)."""
    try:
        os.replace(path, path + ".1")
    except OSError:
        pass
    return open(path, "w", buffering=1)


class PortPicker:
    """Which USB-serial ports to try for the sensor. A port that opened but sent no sensor frames is another device:
    parked for REJECT_S. A port that would not open (held by another program, or a stale handle the driver only drops
    on replug: 2026-12-07) is retried every attempt, its reason logged once. A parked port that disappears and comes
    back (replugged) is tried at once."""
    REJECT_S = 300

    def __init__(self):
        self.rejected = {}     # device -> monotonic time it showed no sensor frames
        self.error = None      # "COM3: <reason>" while the last attempt failed to open a port, for the app

    def candidates(self, ports, now):
        """ports: [(device, usb vid)] as enumerated now -> devices to try, FTDI before CH340 before CP210x."""
        present = {d for d, _ in ports}
        self.rejected = {d: t for d, t in self.rejected.items() if d in present}
        return [d for d, vid in sorted((p for p in ports if p[1] in USB_SERIAL), key=lambda p: USB_SERIAL.index(p[1]))
                if now - self.rejected.get(d, -1e9) > self.REJECT_S]

    def busy(self, device, reason):
        """The port would not open. True if this is news (worth a log line)."""
        err = "%s: %s" % (device, reason)
        news, self.error = err != self.error, err
        return news

    def no_frames(self, device, now):
        self.rejected[device] = now

    def ok(self, device):
        self.rejected.pop(device, None)
        self.error = None


def pyserial_path():
    local = os.path.join(HERE, "pyserial")
    if os.path.isdir(local):
        return local
    return sorted(glob.glob(os.path.expandvars(
        r"%LOCALAPPDATA%\Arduino15\packages\esp8266\hardware\esp8266\*\tools\pyserial")))[-1]


# ---- main loop -------------------------------------------------------------------------------------
def run(dry):
    mutex = single_instance()  # noqa: F841
    os.makedirs(os.path.dirname(CMD), exist_ok=True)
    sys.path.insert(0, pyserial_path())
    import serial
    from serial.tools import list_ports

    state = load_state()
    cfg = {k: d for k, (d, _) in SETTINGS.items()}
    for k, v in state.get("settings", {}).items():
        apply_setting(cfg, k, v)
    released_until = 0.0

    picker = PortPicker()

    def open_sensor():
        """The first USB-serial port (FTDI, CH340, CP210x: the bridges on NodeMCU-style boards) that sends valid
        sensor frames within 3 s; PortPicker decides what is tried again and when."""
        ports = [(p.device, p.vid) for p in list_ports.comports()]
        for dev in picker.candidates(ports, time.monotonic()):
            s = serial.Serial()
            s.port, s.baudrate, s.timeout = dev, 115200, TICK
            s.dtr = s.rts = False   # no reset; port stays open (the clone bridge replays data at open, B1.6)
            try:
                s.open()
            except (serial.SerialException, OSError) as e:
                if picker.busy(dev, str(e)):
                    log("%s will not open (another program has it? replug the board if it lasts): %s" % (dev, e))
                continue
            try:
                s.write(b"P%d\n" % RATES[cfg["sensor_rate"]])
                chk, data, t0 = frames.Checker(), b"", time.monotonic()
                while time.monotonic() - t0 < 3:
                    data += s.read(256)
                    *ls, data = data.split(b"\n")
                    if any(chk.feed(ln) for ln in ls):
                        picker.ok(dev)
                        log("sensor on %s, %d ms frames" % (dev, RATES[cfg["sensor_rate"]]))
                        return s
                log("%s: no sensor frames, skipped for %d min" % (dev, PortPicker.REJECT_S // 60))
            except (serial.SerialException, OSError) as e:
                log("%s: lost while checking (%s), skipped for %d min" % (dev, e, PortPicker.REJECT_S // 60))
            s.close()
            picker.no_frames(dev, time.monotonic())
        return None

    while True:
        dx, hs = ddc_handles()
        if hs:
            break
        put_status(sensor=False, monitor=False)
        time.sleep(2)
    bus = Bus(dx, hs)
    b0 = ddc_get(dx, hs[0], VCP_BRI)
    c0 = ddc_get(dx, hs[0], VCP_CON)
    b0 = 50 if b0 is None else b0
    contrast_ok = c0 is not None
    if "con_base" not in state:                        # contrast prior: whatever the user had before
        state["con_base"] = c0 if contrast_ok else 80
    if "day1_until" not in state:
        state["day1_until"] = time.time() + DAY1_S
    elif state.get("day1_s", 86400) != DAY1_S:         # period length changed: move the end, keep the start
        state["day1_until"] += DAY1_S - state.get("day1_s", 86400)
    state["day1_s"] = DAY1_S
    bri = Channel("brightness", DdcWriter(bus, VCP_BRI, b0, dry), state.get("samples", []),
                  PRIOR, LAMBDA_B, MIN_SLOPE, MIN_PCT, 100)
    con = Channel("contrast", DdcWriter(bus, VCP_CON, c0 if contrast_ok else state["con_base"], dry),
                  state.get("samples_c", []), (state["con_base"], 0.0), LAMBDA_B_CON, None, CON_LO, CON_HI)
    bri.wr.start()
    con.wr.start()
    # builds of 2026-12-05 raised the monitor's own saturation/gamma (DDC) in movies; put back what they saved
    old = state.pop("pic_base", {})
    if "sat_base" in state:
        old["sat"] = state.pop("sat_base")
    for key, code in (("sat", 0x8A), ("gamma", 0x72)):
        if key in old and not dry:
            bus.write(code, old[key])

    def save():
        state.update(samples=bri.samples, samples_c=con.samples, settings=cfg)
        if not dry:
            save_state(state)

    save()
    last_sync = None

    ks = KeySteps()
    try:
        windows_sync = WinSync(kill_with_us())
    except OSError:
        windows_sync = WinSync(lambda proc: None)

    def sync_win(v):
        nonlocal last_sync
        if not dry:
            windows_sync(v)
            last_sync = (int(v), time.monotonic())
            ks.synced(v)

    def fast_key(v):
        """Key thread: put Windows back the moment the laptop's +10 arrives. Waiting for the main loop (a tick, up
        to 60 ms, measured 65-80 ms in all) left the +10 on Windows' bar long enough to see (user, 2026-12-05).
        The main loop still does the rest (monitor, learning) with the same numbers."""
        now_ = time.monotonic()
        if dry or now_ < grace_until or (last_sync and v == last_sync[0] and now_ - last_sync[1] < ECHO_S):
            return
        stepped = ks.peek(v, bri.cur, cfg["key_step"])
        if stepped is not None:
            windows_sync(stepped)

    sync_win(b0)
    keys = KeyEvents(fast_key)
    log("start: brightness %d%%, contrast %s, model %s, %d+%d points, day 1 %s" % (
        b0, c0, describe(bri.model), len(bri.samples), len(con.samples),
        "on" if time.time() < state["day1_until"] else "over"))
    read_cmds()                                        # drop commands left from a previous run
    session_end = SessionEnd()
    session_end.start()
    s = open_sensor()
    k, buf, lf, last_t, lux, rng = frames.Checker(), b"", None, None, 0.0, ""
    teach = fs = False
    boot = None
    now = time.monotonic()
    grace_until = now + GRACE_S
    last_tick = next_learn = last_status = last_log = next_open = now
    logged = None
    try:
        while True:
            # ---- sensor -----------------------------------------------------------------------------
            if session_end.ending.is_set() and not session_end.closed.is_set():
                if s is not None:
                    s.close()
                    s, buf = None, b""
                    log("session ending: sensor port closed")
                session_end.closed.set()
            if s is None:
                time.sleep(TICK)
                if time.monotonic() >= max(next_open, released_until) and not session_end.ending.is_set():
                    next_open = time.monotonic() + 2
                    s = open_sensor()
            else:
                try:
                    buf += s.read(4096)
                except (serial.SerialException, OSError):
                    log("sensor lost, reconnecting")
                    s.close()
                    s, buf = None, b""
            now = time.monotonic()
            dt, last_tick = min(0.2, now - last_tick), now
            tu, td, st_, mx = SPEEDS[cfg["speed"]]
            slow = fs and cfg["fs_slow"]
            *lines, buf = buf.split(b"\n")
            for ln in lines:
                fr = k.feed(ln)
                if not fr:
                    continue
                if fr["boot"] != boot:
                    if boot is not None:
                        log("board restarted (boot %s -> %s): it lost power or was reset" % (boot, fr["boot"]))
                        grace_until = time.monotonic() + GRACE_S
                        s.write(b"P%d\n" % RATES[cfg["sensor_rate"]])   # period lives in the board's RAM
                    boot, last_t = fr["boot"], None
                if fr["st"] & 1:
                    continue
                lux = SAT_LUX if fr["st"] & 2 else fr["lux"] * cfg["lux_scale"]
                rng = "%s/%s" % (fr["gain"], fr["it_ms"])
                fdt = 0.2 if last_t is None else max(0.0, (fr["t_ms"] - last_t) / 1000)
                last_t = fr["t_ms"]
                lf = smooth(lf, lux, fdt, FS_TAU_MULT if slow else 1.0, tu, td)

            day1 = time.time() < state["day1_until"]
            commit_s = COMMIT_DAY1_S if day1 else COMMIT_S
            weight = WEIGHT_DAY1 if day1 else 1.0
            smart = cfg["mode"] == "smart" and not teach
            learn_con = cfg["contrast_learn"] == 1 and contrast_ok

            # ---- app commands -----------------------------------------------------------------------
            for op in read_cmds():
                cmd, arg = op[0], (op[1] if len(op) > 1 else "")
                if cmd == "quit":
                    raise KeyboardInterrupt
                if cmd == "set" and len(op) == 3:
                    if apply_setting(cfg, op[1], op[2]):
                        log("setting %s = %s" % (op[1], cfg[op[1]]))
                        if op[1] == "sensor_rate" and s is not None:
                            s.write(b"P%d\n" % RATES[cfg["sensor_rate"]])
                        if op[1] == "mode":
                            bri.hold = bri.pending = con.hold = con.pending = None
                        save()
                elif cmd == "pause":                              # old overlay: pause = manual mode
                    apply_setting(cfg, "mode", "manual" if arg == "on" else "smart")
                    save()
                elif cmd == "teach":
                    teach = arg == "on"
                    for ch in (bri, con):
                        ch.moving, ch.hold, ch.pending = False, None, None
                    log("teach %s" % ("on" if teach else "off"))
                elif cmd == "auto":                               # "Back to automatic"
                    for ch in (bri, con):
                        ch.hold, ch.pending = None, None
                    log("back to automatic; unlearned manual values dropped")
                elif cmd in ("bri", "con") and arg.isdigit() and lf is not None:   # app slider
                    ch = bri if cmd == "bri" else con
                    if ch is con and not contrast_ok:
                        continue
                    res = ch.manual(int(arg), lf, now, smart and (ch is bri or learn_con), commit_s)
                    if ch is bri:
                        sync_win(ch.cur)
                    log("app %s %s%%: %s" % (ch.name, arg, res))
                elif cmd == "nudge" and teach and len(op) > 1:
                    try:
                        bri.manual(bri.cur + int(arg), lf, now, False, commit_s)
                        sync_win(bri.cur)
                    except ValueError:
                        pass
                elif cmd in ("save", "undo") and lf is not None:  # teach panel
                    if cmd == "save":
                        bri.samples = learn(bri.samples, 10 ** lf, bri.cur, weight=weight)
                        if learn_con:
                            con.samples = learn(con.samples, 10 ** lf, con.cur, weight=weight)
                    else:
                        for ch in (bri, con):
                            if ch.samples:
                                ch.samples.remove(max(ch.samples, key=lambda p: p[2]))
                    bri.refit()
                    con.refit()
                    save()
                    log("%s at %.1f lux: brightness %s" % (cmd, 10 ** lf, describe(bri.model)))
                elif cmd == "reset_learning":
                    bri.samples, con.samples = [], []
                    state["day1_until"] = time.time() + DAY1_S
                    state["con_base"] = con.cur
                    con.prior = (con.cur, 0.0)
                    bri.refit()
                    con.refit()
                    save()
                    log("learning reset; day 1 starts again")
                elif cmd == "release":                            # free the sensor port for a firmware upload
                    try:
                        secs = max(1, min(300, int(arg)))
                    except ValueError:
                        secs = 60
                    if s is not None:
                        s.close()
                        s = None
                    released_until = time.monotonic() + secs
                    log("sensor port released for %d s" % secs)
                elif cmd == "fs":
                    if (arg == "on") != fs:
                        fs = arg == "on"
                        log("movie %s: brightness +%d" % ("on" if fs else "off", cfg["fs_boost"] if fs else 0))
                last_status = 0

            # ---- Fn keys / Windows slider -----------------------------------------------------------
            for v in keys.poll():
                if dry or (last_sync and v == last_sync[0] and now - last_sync[1] < ECHO_S):
                    continue                                  # our own windows_sync coming back
                if now < grace_until:                         # startup / wake: e.g. Twinkle re-applying
                    log("brightness event %d%% during startup grace: ignored" % v)
                    sync_win(bri.wr.want)
                    continue
                stepped, sync_now = ks.press(v, bri.cur, cfg["key_step"])
                # "back to automatic" only on the automatic value itself when a key step is that small: a 2 %
                # press away from it must not count as an undo
                res = bri.manual(stepped, lf, now, smart, commit_s, undo=min(2, cfg["key_step"] - 1) if stepped != v else 2)
                if sync_now:
                    sync_win(stepped)
                next_learn = now + LEARN_POLL + KEY_FADE_S
                if res in ("held", "undone"):
                    log("key %d%% -> %d%%: %s" % (v, stepped, res))


            # ---- automatic -------------------------------------------------------------------------
            if lf is not None:
                bri.boost = cfg["fs_boost"] if fs else 0          # every loop: a settings change applies at once
                bri.target = bri.goal(lf, cfg["bri_min"], cfg["bri_max"])
                con.target = con.goal(lf)
                for ch in (bri, con):
                    if smart and ch.release_hold(lf):
                        log("room light changed (%.1f lux): %s automatic again" % (10 ** lf, ch.name))
                hyst = FS_HYST if slow else cfg["min_change"]
                smt = FS_SMOOTH_TIME if slow else st_
                if bri.tick(now, dt, lf, smart, hyst, smt, mx):
                    sync_win(bri.target)
                con.tick(now, dt, lf, smart and learn_con, hyst, smt, mx)
                for ch in (bri, con):
                    got = ch.commit(now, weight)
                    if got:
                        save()
                        log("learned %s: %.1f lux -> %d%%  (day 1: %s)" % (ch.name, got[0], got[1], day1))

                # changes made by other programs (Twinkle, monitor OSD): only visible by reading DDC back
                idle = all(c.fade is None and not c.moving and c.wr.idle() for c in (bri, con))
                if idle and now >= next_learn and not dry:
                    next_learn = now + LEARN_POLL
                    for ch in ((bri, con) if contrast_ok else (bri,)):
                        real = ch.wr.read()
                        if real is None or real == ch.wr.written:
                            continue
                        time.sleep(0.4)                       # wait until it stops moving
                        if ch.wr.read() != real:
                            next_learn = time.monotonic() + 0.3
                            continue
                        if now < grace_until:
                            ch.wr.adopt(real)
                            ch.cur = real
                            log("%s changed to %d%% during startup grace: adopted" % (ch.name, real))
                            continue
                        res = ch.adopt(real, lf, now, smart and (ch is bri or learn_con), commit_s)
                        log("%s changed elsewhere to %d%%: %s" % (ch.name, real, res))

            # ---- status -----------------------------------------------------------------------------
            key_now = (bri.cur, bri.target, con.cur, con.target)
            if now - last_status > 1.0 or key_now != logged:
                if lf is not None and (key_now != logged or now - last_log > 30):
                    log("lux %7.1f [%s]  bri %3d->%3d  con %3d->%3d%s%s%s" % (
                        10 ** lf, rng, bri.cur, bri.target, con.cur, con.target,
                        "  [fullscreen]" if slow else "", "  [teach]" if teach else
                        "  [manual mode]" if cfg["mode"] == "manual" else "",
                        "  [held]" if bri.hold is not None or con.hold is not None else ""))
                    last_log = now
                logged, last_status = key_now, now
                pend = [ch.pending for ch in (bri, con) if ch.pending]
                xs = [10 ** (i / 4.0) for i in range(-4, 21)]          # 0.1 .. 100 k lux for the chart
                put_status(
                    sensor=s is not None and lf is not None, released=time.monotonic() < released_until,
                    sensor_error=None if s is not None else picker.error,
                    lux=round(lux, 1), smooth=None if lf is None else round(10 ** lf, 1), range=rng,
                    now=bri.cur, target=bri.target, con_now=con.cur, con_target=con.target,
                    contrast_ok=contrast_ok, moving=bri.moving or bri.fade is not None,
                    teach=teach, mode=cfg["mode"], fullscreen=bool(fs),
                    manual=bri.hold is not None, con_manual=con.hold is not None,
                    learn_in=None if not pend else max(0, round(min(p[3] - (now - p[2]) for p in pend))),
                    day1_left_h=max(0, round((state["day1_until"] - time.time()) / 3600, 1)),
                    loo=None if not bri.samples else round(loo_rms(bri.samples), 1),
                    loo_c=None if not con.samples else round(loo_rms(
                        con.samples, prior=con.prior, lam_b=LAMBDA_B_CON, min_slope=None, lo=CON_LO, hi=CON_HI), 1),
                    samples=[[p[0], p[1]] for p in bri.samples], samples_c=[[p[0], p[1]] for p in con.samples],
                    curve=[[round(x, 2), round(curve(bri.model, x, cfg["bri_min"], cfg["bri_max"])),
                            round(curve(con.model, x, CON_LO, CON_HI))] for x in xs],
                    settings=cfg)
    except KeyboardInterrupt:
        pass
    finally:
        if s is not None:
            s.close()
        put_status(sensor=False, quit=True)
        log("stopped; brightness %d%%, contrast %d%%" % (bri.wr.written, con.wr.written))


def selftest():
    T = 1.8e9
    p = fit([], T)                                            # no data -> prior curve
    assert abs(curve(p, 0.5) - 10) < 1e-6 and abs(curve(p, 1000) - 100) < 1e-6
    one = fit([[15.3, 35, T]], T)                             # one point: whole curve shifts through it
    assert abs(curve(one, 15.3) - 35) < 0.5 and abs(one[1] - B0) < 0.1 * B0 and curve(one, 40) < 50
    two = fit([[15, 35, T], [300, 75, T]], T)                 # spread data: slope learned from it
    assert abs(curve(two, 15) - 35) < 3 and abs(curve(two, 300) - 75) < 3
    inv = fit([[10, 60, T], [1000, 20, T]], T)                # inverted wishes: slope pinned, still rises
    assert inv[1] == MIN_SLOPE and curve(inv, 1000) > curve(inv, 10)
    old = fit([[15, 35, T - 90 * 86400], [15, 60, T]], T)     # 90-day-old point weighs 1/8 of a fresh one
    assert curve(old, 15) > 55
    heavy = fit([[15, 30, T], [15, 60, T, 2.0]], T)           # day-1 points weigh double
    assert abs(curve(heavy, 15) - 50) < 1.5, curve(heavy, 15)
    s = learn([[15.3, 35, T]], 16, 30, T + 1)                 # same light level -> replaces
    assert s == [[16, 30, T + 1]], s
    assert learn([], 16, 30, T, weight=2.0) == [[16, 30, T, 2.0]]
    g = [[15.3, 23, T]]                                       # regression: a gradual light sweep keeps all
    for i, (lx, pc) in enumerate([(33.3, 26), (43.9, 30), (54.9, 35)]):
        g = learn(g, lx, pc, T + i)
    assert [p[0] for p in g] == [15.3, 33.3, 43.9, 54.9], g
    assert loo_rms([]) is None
    good = [[3, 20, T], [30, 47, T], [300, 74, T]]
    bad = [[3, 20, T], [30, 80, T], [300, 74, T]]
    assert loo_rms(good, T) < 3 < loo_rms(bad, T)
    assert curve(fit([], T), 1e6) == 100 and curve(fit([], T), 1e-6) == MIN_PCT

    cp = fit([], T, (80, 0.0), LAMBDA_B_CON, None)            # contrast: flat at the user's own value
    assert abs(curve(cp, 1, CON_LO, CON_HI) - 80) < 1e-6 and abs(curve(cp, 1e4, CON_LO, CON_HI) - 80) < 1e-6
    cd = fit([[10, 60, T], [1000, 85, T]], T, (80, 0.0), LAMBDA_B_CON, None)
    assert curve(cd, 10, CON_LO, CON_HI) < 70 and curve(cd, 1000, CON_LO, CON_HI) > 78   # follows clear data
    c1 = fit([[100, 65, T]], T, (80, 0.0), LAMBDA_B_CON, None)    # one point: practically flat at it (-0.3 %/decade)
    assert abs(curve(c1, 1, CON_LO, CON_HI) - curve(c1, 1e4, CON_LO, CON_HI)) < 2 and abs(curve(c1, 100) - 65) < 0.5
    cn = fit([[10, 90, T], [1000, 60, T]], T, (80, 0.0), LAMBDA_B_CON, None)
    assert curve(cn, 1000, CON_LO, CON_HI) < curve(cn, 10, CON_LO, CON_HI)  # contrast may also fall with light

    cfg = {k: d for k, (d, _) in SETTINGS.items()}             # settings: only whitelisted, validated values
    assert apply_setting(cfg, "speed", "fast") and cfg["speed"] == "fast"
    assert not apply_setting(cfg, "speed", "warp") and cfg["speed"] == "fast"
    assert not apply_setting(cfg, "min_change", "0") and not apply_setting(cfg, "min_change", "x")
    assert not apply_setting(cfg, "lux_scale", "nan") and not apply_setting(cfg, "lux_scale", "9")
    assert not apply_setting(cfg, "__class__", "1") and not apply_setting(cfg, "day1_until", "0")
    assert apply_setting(cfg, "night_k", "4000") and not apply_setting(cfg, "night_k", "9000") and not apply_setting(cfg, "movie_vib", "41")
    assert apply_setting(cfg, "bri_max", "40") and apply_setting(cfg, "bri_min", "60") and cfg["bri_max"] == 60

    f, v, n = Follower(30), [30.0], 0                         # 30 -> 80 %
    while not f.settled(80):
        v.append(f.step(80, TICK, SMOOTH_TIME))
        n += 1
        assert n < 200
    st = [b - a for a, b in zip(v, v[1:])]
    assert all(x >= 0 for x in st) and v[-1] <= 80.0001 and st[0] < max(st) and st[-1] < 0.25 * max(st)
    assert max(st) <= MAX_SPEED * TICK + 1e-9 and n * TICK < 50 / MAX_SPEED + 1.5
    fast = Follower(30)
    assert fast.step(80, TICK, 0.35, 30.0) - 30 <= 30.0 * TICK + 1e-9   # speed setting caps differently

    class _Bus:                                               # writer thread + channel rules without hardware
        def write(self, code, v): return True
        def read(self, code): return None
        def refresh(self): pass
    wr = DdcWriter(_Bus(), VCP_BRI, 30, dry=True)
    wr.start()
    for x in range(31, 81):
        wr.set(x)
    t0 = time.monotonic()
    while not wr.idle() and time.monotonic() - t0 < 2:
        time.sleep(0.01)
    assert wr.idle() and wr.written == 80
    ch = Channel("t", wr, [], PRIOR, LAMBDA_B, MIN_SLOPE, MIN_PCT, 100)
    ch.target = 50
    lf0 = math.log10(130)
    assert ch.manual(70, lf0, 0.0, True, 15) == "held" and ch.hold == lf0 and ch.commit(10.0, 1.0) is None
    assert ch.commit(15.1, 2.0) == (10 ** lf0, 70) and ch.samples[0][3] == 2.0 and ch.pending is None
    ch.manual(65, lf0, 20.0, True, 15)
    assert ch.manual(51, lf0, 22.0, True, 15) == "undone" and ch.hold is None and ch.pending is None
    assert ch.manual(80, lf0, 30.0, False, 15) == "set" and ch.hold is None   # manual mode: nothing learned
    assert [key_step(60, 50, 50, 5), key_step(40, 50, 50, 5), key_step(70, 50, 50, 5)] == [55, 45, 60]   # keys: 5 % a press
    assert key_step(57, 50, 50, 5) == 57 and key_step(100, 95, 95, 5) == 100 and key_step(0, 10, 3, 5) == 0  # slider / ends
    ks = KeySteps()                                           # Windows rides along: each press 2 %, Windows set to it
    ks.synced(50)
    assert ks.press(60, 50, 2) == (52, True)
    ks.synced(52)
    assert ks.press(62, 52, 2) == (54, True)
    ks.synced(54)                                             # the engine sets Windows to 54 ...
    assert ks.press(72, 54, 2) == (56, True)                  # ... but Windows went 62 -> 72 before taking it
    ks.synced(56)
    assert ks.press(46, 56, 2) == (54, True) and ks.press(57, 54, 2) == (57, False)  # down; then the Windows slider
    assert ks.press(100, 98, 2) == (100, False)                                      # at the top, nothing odd
    ch.target, ch.hold, ch.pending = 50, None, None                # a 2 % key step away from auto is held, not undone
    assert ch.manual(52, lf0, 60.0, True, 15, undo=1) == "held" and ch.manual(50, lf0, 61.0, True, 15, undo=1) == "undone"
    plain = ch.goal(lf0)
    ch.boost = FS_BOOST                                       # movie: brighter, and a movie-time change
    assert ch.goal(lf0) == min(100, plain + FS_BOOST) and ch.goal(math.log10(1e5)) == 100   # ... is learned without it
    ch.target, ch.samples = ch.goal(lf0), []
    assert ch.manual(ch.target + 10, lf0, 40.0, True, 15) == "held" and ch.commit(55.1, 1.0)[1] == ch.target + 10 - FS_BOOST
    ch.boost = 0

    f, v = Follower(30), [30.0]                               # target moves mid-way: no restart stutter
    for i in range(60):
        v.append(f.step(60 if i < 10 else 80, TICK, SMOOTH_TIME))
    st = [b - a for a, b in zip(v, v[1:])]
    win = st[5:20]
    assert all(x >= 0 for x in st[:30]) and max(abs(b - a) for a, b in zip(win, win[1:])) < 0.1 * max(st)
    lf = smooth(None, 10, 0)
    up, down = smooth(lf, 1000, 0.5) - lf, lf - smooth(lf, 0.1, 0.5)
    assert 0 < down < up and smooth(lf, 1000, 0.5, FS_TAU_MULT) - lf < up / 2
    kf = KeyFade(50, 60, 0.0)
    kv = [kf.value(i * TICK) for i in range(int(KEY_FADE_S / TICK) + 2)]
    ks = [b - a for a, b in zip(kv, kv[1:])]
    assert kf.done(KEY_FADE_S) and abs(kv[-1] - 60) < 1e-9 and all(x >= 0 for x in ks) and ks[0] < max(ks) < 2.0
    kf2 = KeyFade(kf.value(0.3), 70, 0.3, ease_in=False)
    assert kf2.value(0.3 + TICK) > kf.value(0.3) and abs(kf2.value(0.3 + KEY_FADE_S) - 70) < 1e-9
    h = math.log10(130)
    assert not still_holding(None, h) and still_holding(h, math.log10(170)) and not still_holding(h, math.log10(200))

    pk = PortPicker()                                         # sensor port choice (2026-12-07: COM3 held elsewhere)
    ftdi, ch340 = ("COM3", 0x0403), ("COM5", 0x1A86)
    assert pk.candidates([("COM1", 0x8086), ch340, ftdi], 0.0) == ["COM3", "COM5"]   # bridges only, FTDI first
    assert pk.busy("COM3", "Access is denied") is True        # a port another program holds: logged once ...
    assert pk.busy("COM3", "Access is denied") is False       # ... not every 2 s
    assert pk.candidates([ftdi], 2.0) == ["COM3"]             # ... and retried at once, never parked for 5 min
    assert pk.error == "COM3: Access is denied"
    assert pk.busy("COM3", "Port is busy") is True            # a new reason is logged again
    pk.no_frames("COM5", 10.0)                                # another device on a bridge: parked for 5 min
    assert pk.candidates([ftdi, ch340], 20.0) == ["COM3"] and pk.candidates([ftdi, ch340], 311.0) == ["COM3", "COM5"]
    pk.no_frames("COM3", 400.0)
    assert pk.candidates([ch340], 401.0) == ["COM5"]          # unplugged ...
    assert pk.candidates([ftdi, ch340], 402.0) == ["COM3", "COM5"]   # ... and plugged back in: tried at once
    pk.ok("COM3")
    assert pk.error is None and pk.busy("COM3", "Access is denied") is True   # a fresh failure is logged again

    se = SessionEnd(wait_s=1.0)                               # sign-out: port closed before Windows kills us (2026-12-08)
    se.start()
    assert se.ready.wait(3) and se.hwnd
    def owner():                                              # the main loop's part: close the port, say so
        se.ending.wait(3)
        se.closed.set()
    threading.Thread(target=owner, daemon=True).start()
    u32 = ctypes.WinDLL("user32")
    u32.SendMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
    u32.SendMessageW.restype = ctypes.c_ssize_t
    t0 = time.monotonic()
    assert u32.SendMessageW(se.hwnd, 0x11, 0, 0x80000000) == 1   # WM_QUERYENDSESSION (logoff): allowed ...
    assert se.ending.is_set() and se.closed.is_set() and time.monotonic() - t0 < 0.5   # ... after the port is closed
    u32.SendMessageW(se.hwnd, 0x16, 0, 0x80000000)            # WM_ENDSESSION(FALSE): sign-out cancelled
    assert not se.ending.is_set() and not se.closed.is_set()  # the sensor may be opened again
    t0 = time.monotonic()                                     # nobody closes: Windows is not held up past wait_s
    assert u32.SendMessageW(se.hwnd, 0x11, 0, 0x80000000) == 1 and 0.9 < time.monotonic() - t0 < 2

    import tempfile                                           # log: the previous engine's log survives one restart
    with tempfile.TemporaryDirectory() as td:
        lp = os.path.join(td, "autobright.log")
        open_log(lp).close()                                  # first start: nothing to keep
        with open_log(lp) as f:
            f.write("run 1\n")
        with open_log(lp) as f:                               # next start: run 1 kept as .1, new log empty
            f.write("run 2\n")
        assert open(lp + ".1").read() == "run 1\n" and open(lp).read() == "run 2\n"
    print("selftest OK")


if __name__ == "__main__":
    if sys.argv[1:] == ["--selftest"]:
        selftest()
    else:
        if "--log" in sys.argv:
            os.makedirs(DATA, exist_ok=True)
            sys.stdout = sys.stderr = open_log(os.path.join(DATA, "autobright.log"))
        run(dry="--dry" in sys.argv)
