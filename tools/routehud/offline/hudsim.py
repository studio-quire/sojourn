"""tools/routehud/recorder.lsl in Python, line for line, for check.py: what the HUD would write from a drive's samples,
to set beside the app's own FromSamples. A change to the script is made here too, or check.py checks the old one.
Times in seconds; places in metres from the first region's corner. Written by Claude Opus 5.5, 2026-12-31."""
import math


class Recorder:
    TICK = 0.25; TOL = 0.5; SPEED_W = 0.6; HEIGHT_W = 0.25; APART = 30.0; STILL = 1.5; STILL_FOR = 2.0
    MOST_WAIT = 3600; AROUND = 0.5; MAX_BUF = 80; PAGE = 8000; MOST = 62000; EDGE = 20.0; FAR = 60.0; FAR_FOR = 3.0
    AWAY_FOR = 2.0

    def __init__(self, **kw):
        for k, v in kw.items():
            setattr(self, k, v)
        self.store = {}
        self.said = []
        self.recording = False

    # --- text
    @staticmethod
    def f1(f):
        i = int(math.floor(f * 10.0 + 0.5))   # llRound
        s = ""
        if i < 0:
            s = "-"; i = -i
        s += str(i // 10)
        if i % 10:
            s += "." + str(i % 10)
        return s

    @staticmethod
    def lengthWords(m):
        r = lambda x: int(math.floor(x + 0.5))
        if m < 1.0: return "under a metre"
        if m < 20.0:
            w = r(m); return "1 metre" if w == 1 else f"{w} metres"
        if m < 1000.0: return f"{r(m / 10.0) * 10} metres"
        k = r(m / 100.0)
        s = str(k // 10)
        if k % 10: s += "." + str(k % 10)
        return s + " kilometres"

    @staticmethod
    def waitWords(secs):
        if secs >= 3600 and secs % 3600 == 0: return "1 hour" if secs == 3600 else f"{secs // 3600} hours"
        if secs < 60: return "1 second" if secs == 1 else f"{secs} seconds"
        m, s = secs // 60, secs % 60
        w = "1 minute" if m == 1 else f"{m} minutes"
        if s == 1: w += " 1 second"
        elif s: w += f" {s} seconds"
        return w

    def flush(self):
        if self.chunk == "": return
        self.store[f"rr:c{self.chunks + 1}"] = self.chunk
        self.chunks += 1
        self.chunk = ""

    def endPage(self):
        self.flush()
        secs = max(1, int(math.floor(self.pageSecs + 0.5)))
        self.store[f"rr:p{self.pages}"] = f"{self.pageFirst}|{self.chunks}|//drive {self.lengthWords(self.pageLen)}, about {self.waitWords(secs)}:"
        self.store["rr:pages"] = str(self.pages)

    def newPage(self, x, y):
        self.pages += 1
        self.pageFirst = self.chunks + 1
        self.fx = math.floor(x / 256.0) * 256.0
        self.fy = math.floor(y / 256.0) * 256.0
        self.lz = -1
        self.anyPoint = False
        self.pageChars = 0; self.pagePoints = 0; self.pageLen = 0.0; self.pageSecs = 0.0

    def write(self, x, y, z, v, wait):
        if self.anyPoint:
            d = math.hypot(x - self.lx, y - self.ly)
            m = max(0.5, (self.lv + v) / 2.0)
            self.pageLen += d; self.allLen += d
            self.pageSecs += d / m + wait; self.allSecs += d / m + wait
        w = " " + self.f1(x - self.fx) + "," + self.f1(y - self.fy) + "," + self.f1(v)
        if wait > 0: w += f",w{wait}"
        h = max(0, int(math.floor(z + 0.5)))
        if h != self.lz:
            w += f",z{h}"; self.lz = h
        self.chunk += w
        self.pageChars += len(w); self.total += len(w); self.points += 1; self.pagePoints += 1
        self.lx, self.ly, self.lv = x, y, v
        self.anyPoint = True
        if len(self.chunk) >= 900: self.flush()

    def point(self, x, y, z, v, wait):
        self.write(x, y, z, v, wait)
        if self.pageChars < self.PAGE or wait or self.pagePoints < 2: return
        cx = x - math.floor(x / 256.0) * 256.0
        cy = y - math.floor(y / 256.0) * 256.0
        edge = self.EDGE
        if self.pageChars > self.PAGE + self.PAGE // 4: edge = 2.0
        if cx < edge or cx > 256.0 - edge or cy < edge or cy > 256.0 - edge: return
        self.endPage()
        self.newPage(x, y)
        self.write(x, y, z, v, 0)

    def sample(self, x, y, z, v, force):
        if not self.haveA:
            self.ax, self.ay, self.az, self.av = x, y, z, v
            self.haveA = True; self.buf = []
            self.point(x, y, z, v, 0)
            return
        n = len(self.buf)
        dx, dy = x - self.ax, y - self.ay
        l2 = dx * dx + dy * dy
        keep = l2 > self.APART ** 2 or n >= self.MAX_BUF
        i = 0
        while i < n and not keep:
            qx, qy, qz, qv = self.buf[i]
            u = ((qx - self.ax) * dx + (qy - self.ay) * dy) / l2 if l2 > 0 else 0.0
            u = min(1.0, max(0.0, u))
            ex = qx - (self.ax + u * dx)
            ey = qy - (self.ay + u * dy)
            ez = self.HEIGHT_W * (qz - (self.az + u * (z - self.az)))
            ev = self.SPEED_W * (qv - (self.av + u * (v - self.av)))
            if ex * ex + ey * ey + ez * ez + ev * ev > self.TOL ** 2: keep = True
            i += 1
        if keep and n > 0:
            self.ax, self.ay, self.az, self.av = self.buf[-1]
            self.point(self.ax, self.ay, self.az, self.av, 0)
            self.buf = []
        if force:
            self.ax, self.ay, self.az, self.av = x, y, z, v
            self.buf = []
            return
        bx, by, bv = self.ax, self.ay, self.av
        if n > 0 and not keep:
            bx, by, _, bv = self.buf[-1]
        if (x - bx) ** 2 + (y - by) ** 2 < 0.01 and abs(v - bv) < 0.3: return
        self.buf.append((x, y, z, v))

    def release(self):
        for q in self.held:
            self.sample(*q, False)
        self.held = []

    def weigh(self, x, y, z, v, t):
        if (x - self.sx) ** 2 + (y - self.sy) ** 2 <= self.STILL ** 2:
            if self.stopped: return
            if t - self.st < self.STILL_FOR:
                self.held.append((x, y, z, v))
                return
            self.stopped = True
            self.waits = not self.first
            self.held = []
            self.sample(self.sx, self.sy, self.sz, 0.0, self.waits)
            return
        if self.stopped:
            self.stopped = False
            w = min(self.MOST_WAIT, int(math.floor(t - self.st + 0.5)))
            if self.waits: self.point(self.sx, self.sy, self.sz, 0.0, w)
        else:
            self.release()
        self.sx, self.sy, self.sz, self.st, self.first = x, y, z, t, False
        self.held = [(x, y, z, v)]

    def speedAt(self, m):
        raw = self.raw
        n = len(raw)
        t = raw[m][0]
        lo = m
        while lo > 0 and raw[lo - 1][0] >= t - self.AROUND: lo -= 1
        if lo == m and m > 0: lo = m - 1
        hi = m
        while hi < n - 1 and raw[hi + 1][0] <= t + self.AROUND: hi += 1
        if hi == m and m < n - 1: hi = m + 1
        ln = sum(math.hypot(raw[i][1] - raw[i - 1][1], raw[i][2] - raw[i - 1][2]) for i in range(lo + 1, hi + 1))
        dt = raw[hi][0] - raw[lo][0]
        return ln / dt if dt > 0 else 0.0

    def weighReady(self, all_):
        n = len(self.raw)
        last = self.raw[-1][0] if self.raw else 0.0
        while self.next < n and (all_ or self.raw[self.next][0] + self.AROUND < last):
            t, x, y, z = self.raw[self.next]
            self.weigh(x, y, z, self.speedAt(self.next), t)
            self.next += 1
        frm = self.raw[self.next][0] if self.next < n else last
        while self.next > 1 and self.raw[1][0] < frm - self.AROUND:
            del self.raw[0]; self.next -= 1

    def start(self, p, wall):
        self.store = {k: v for k, v in self.store.items() if not k.startswith("rr:")}
        self.store["rr:start"] = f"Starts in R, at {round(p[0])}, {round(p[1])}, {round(p[2])}."
        self.clock0 = wall; self.shift = 0.0; self.awayAt = -1.0; self.farAt = -1.0
        self.rt = 0.0; self.rx, self.ry = p[0], p[1]; self.haveR = False; self.taken = 0; self.skipped = 0
        self.raw = []; self.next = 0
        self.haveA = False; self.buf = []
        self.sx, self.sy, self.sz = p; self.st = 0.0; self.first = True; self.held = []; self.stopped = False; self.waits = False
        self.chunk = ""; self.chunks = 0; self.pages = 0; self.total = 0; self.points = 0; self.allLen = 0.0; self.allSecs = 0.0
        self.newPage(p[0], p[1])
        self.recording = True; self.paused = False

    def finish(self):
        self.recording = False
        if self.raw: self.weighReady(True)
        if self.stopped:
            if self.waits: self.write(self.sx, self.sy, self.sz, 0.0, 0)
        else:
            self.release()
            if len(self.buf) >= 1:
                x, y, z, v = self.buf.pop()
                self.sample(x, y, z, v, True)
                self.write(x, y, z, v, 0)
        self.buf = []; self.raw = []; self.held = []; self.next = 0
        if self.points < 2:
            self.store = {}
            return
        if self.pagePoints < 2:
            self.chunk = ""; self.pages -= 1
        else:
            self.endPage()

    def tick(self, wall, here, seated=True):
        """A timer event at wall-clock seconds `wall`; here: the wearer's place from the first region's corner, or None
        (not in this region)."""
        if not self.recording: return
        if here is None: return
        t = wall - self.clock0 - self.shift
        if not seated:
            if self.paused: return
            if self.awayAt < 0: self.awayAt = t
            if t - self.awayAt < self.AWAY_FOR: return
            self.paused = True
            if self.raw: self.weighReady(True)
            self.raw = []; self.next = 0
            self.said.append("waits")
            return
        self.awayAt = -1.0
        g = here
        if self.paused:
            self.paused = False
            self.shift += t - self.rt - self.TICK
            t = self.rt + self.TICK
            self.haveR = False
            self.said.append("again")
        if self.haveR and math.hypot(g[0] - self.rx, g[1] - self.ry) > self.FAR * (t - self.rt) + 5.0:
            if self.farAt < 0: self.farAt = t
            if t - self.farAt < self.FAR_FOR:
                self.skipped += 1
                return
        self.farAt = -1.0
        self.haveR = True
        self.rt, self.rx, self.ry = t, g[0], g[1]
        self.raw.append((t, g[0], g[1], g[2]))
        self.taken += 1
        self.weighReady(False)
        if self.total >= self.MOST: self.finish()

    def page(self, p):
        pages = int(self.store.get("rr:pages", "0"))
        if p < 1 or p > pages: return ""
        a, b, head = self.store[f"rr:p{p}"].split("|", 2)
        t = head
        if p == 1: t = self.store["rr:start"] + "\n" + t
        for i in range(int(a), int(b) + 1): t += self.store.get(f"rr:c{i}", "")
        return t + "\n"

    def pages_text(self):
        return [self.page(p) for p in range(1, int(self.store.get("rr:pages", "0")) + 1)]
