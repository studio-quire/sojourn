"""The route recorder HUD's way of keeping a drive beside the app's own, offline (python tools/routehud/offline/check.py):
synthetic drives, each recorded both ways, the app's DriveTrack.FromSamples at about 20 Hz (drivecheck, built against
the Release build: python tools/access.py build first) and the HUD's recorder (hudsim, recorder.lsl in Python) at its
timer's 4 Hz and OpenSim's 2 Hz; the two lines compared as tools/routehud.py compares them on the grid, and the HUD's
pages joined by the app's own JoinMeeting. The drives: the grid's (a turn, a 4 s stop, over a border), with a
crossing's moment in the wrong frame; 4 km over 19 regions with three stops, in pages of 8000 and 600; 40 short ones in
pages of 40 (every page two points or more, joined into one); a stop stood up at; a place far off for 4 s. Exit code:
the checks failed. Some 2 minutes. Written by Claude Opus 5.5, 2026-12-31."""
import math
import random
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(ROOT / "tools"))
import hudsim  # noqa: E402
import routehud as rh  # noqa: E402
from buildenv import DOTNET  # noqa: E402

HARNESS = ROOT / "local" / "routehud" / "drivecheck"
CORNER = (256000.0, 256000.0)


def built():
    """drivecheck, built again when the app's Release build is newer."""
    app = ROOT / "src" / "Sojourn.Access" / "bin" / "Release" / "net10.0-windows10.0.22621.0" / "SojournAccess.dll"
    dll = HARNESS / "drivecheck.dll"
    if not app.exists():
        sys.exit("no Release build of the app: python tools/access.py build")
    if not dll.exists() or dll.stat().st_mtime < app.stat().st_mtime:
        subprocess.run([str(DOTNET), "build", str(HERE / "drivecheck.csproj"), "-c", "Release", "-o", str(HARNESS), "-nologo", "-v", "q"], check=True)
    return dll


class FakeRun:
    def __init__(self):
        self.fails = []

    def check(self, name, cond, detail=""):
        if not cond:
            self.fails.append(name)
        print(f"  {'ok  ' if cond else 'FAIL'} {name}: {detail}")
        return bool(cond)


def harness(cmds):
    out = subprocess.run([str(DOTNET), str(built())], input="\n".join(cmds) + "\n", capture_output=True, text=True, check=True).stdout
    return out.splitlines()


def smooth(way, step=0.2):
    """A path through the waypoints, rounded (Catmull-Rom), as points every ~step metres with their heights."""
    pts = []
    w = [way[0]] + way + [way[-1]]
    for i in range(1, len(w) - 2):
        p0, p1, p2, p3 = w[i - 1], w[i], w[i + 1], w[i + 2]
        n = max(2, int(math.dist(p1[:2], p2[:2]) / step))
        for k in range(n):
            t = k / n
            pts.append(tuple(0.5 * ((2 * p1[j]) + (-p0[j] + p2[j]) * t + (2 * p0[j] - 5 * p1[j] + 4 * p2[j] - p3[j]) * t * t
                                    + (-p0[j] + 3 * p1[j] - 3 * p2[j] + p3[j]) * t ** 3) for j in range(3)))
    pts.append(way[-1])
    s = [0.0]
    for a, b in zip(pts, pts[1:]):
        s.append(s[-1] + math.dist(a[:2], b[:2]))
    return pts, s


def at(pts, s, d):
    lo, hi = 0, len(s) - 1
    if d <= 0: return pts[0]
    if d >= s[-1]: return pts[-1]
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if s[mid] <= d: lo = mid
        else: hi = mid
    t = (d - s[lo]) / max(1e-9, s[hi] - s[lo])
    return tuple(pts[lo][j] + (pts[hi][j] - pts[lo][j]) * t for j in range(3))


def motion(way, vmax, stops=(), acc=3.0, dec=4.0, lead=1.0, tail=2.0, dt=0.01):
    """The vehicle along the path: (t, x, y, z) every dt, standing lead s first and tail s at the end, cruising at vmax
    (a function of distance), stopping at the distances in stops for their seconds."""
    pts, s = smooth(way)
    L = s[-1]
    out, t, d, v = [], 0.0, 0.0, 0.0
    stops = sorted(stops)
    while t < lead:
        out.append((t, *at(pts, s, 0))); t += dt
    wait_until = None
    stops = list(stops)
    while d < L - 0.01:
        nxt = stops[0][0] if stops else L
        if wait_until is not None:
            if t < wait_until:
                out.append((t, *at(pts, s, d))); t += dt
                continue
            wait_until = None
            stops.pop(0)
            nxt = stops[0][0] if stops else L
        target = min(vmax(d) if callable(vmax) else vmax, math.sqrt(max(0.0, 2 * dec * (nxt - d))))
        if v < target: v = min(target, v + acc * dt)
        else: v = max(target, v - dec * dt)
        if stops and d + v * dt >= nxt - 0.02:
            d, v = nxt, 0.0
            wait_until = t + stops[0][1]
        else:
            d += max(v, 0.05) * dt
        out.append((t, *at(pts, s, d))); t += dt
    end = t + tail
    while t < end:
        out.append((t, *at(pts, s, L))); t += dt
    return out


def pos_at(mo, t):
    i = min(len(mo) - 1, max(0, int(round(t / 0.01))))
    return mo[i][1:]


def record(mo, tick=0.25, jitter=0.03, page=8000, cross_glitch=False, stand=None, seed=1, app_rate=0.05):
    """Both recordings of one motion: the app's line, and the HUD's pages."""
    rng = random.Random(seed)
    T = mo[-1][0]
    # the app: each ~50 ms while it moves, each 250 ms while it's still
    cmds = [f"F {int(CORNER[0])} {int(CORNER[1])}"]
    last, t = None, 0.0
    while t <= T:
        x, y, z = pos_at(mo, t)
        if last is None or math.dist(last[1:3], (x, y)) >= 0.05 or t - last[0] >= 0.25:
            if stand is None or not (stand[0] <= t < stand[1]):
                cmds.append(f"S {int(t * 1000)} {x + rng.gauss(0, 0.02):.3f} {y + rng.gauss(0, 0.02):.3f} {z:.2f}")
            last = (t, x, y)
        t += app_rate * (0.7 + 0.6 * rng.random())
    # the HUD
    r = hudsim.Recorder(PAGE=page, TICK=tick)
    x, y, z = pos_at(mo, 0)
    wall0 = 1000.0
    r.start((x - CORNER[0], y - CORNER[1], z), wall0)
    t = tick
    crossed = None
    while t <= T:
        x, y, z = pos_at(mo, t)
        here = (x - CORNER[0], y - CORNER[1], z)
        seated = stand is None or not (stand[0] <= t < stand[1])
        if cross_glitch and crossed is None and x - CORNER[0] > 256:
            crossed = t
            t += 1.5   # (the HUD in transit: no timer)
            x, y, z = pos_at(mo, t)
            r.tick(wall0 + t, (x - CORNER[0] - 256, y - CORNER[1], z))   # a moment in the wrong frame
            t += tick
            r.tick(wall0 + t, None)
            t += tick
            continue
        r.tick(wall0 + t, here, seated)
        t += tick + rng.uniform(-jitter, jitter)
    r.finish()
    cmds.append("GO")
    pages = r.pages_text()
    for p in pages:
        for l in p.splitlines():
            if l.startswith("//drive"):
                cmds.append("L " + l)
    cmds.append("GO")
    out = harness(cmds)
    app = next(l[4:] for l in out if l.startswith("APP "))
    joined = [l[5:] for l in out if l.startswith("JOIN ")]
    return app, pages, joined, r


def scenario(name, mo, **kw):
    print(f"\n== {name}")
    app, pages, joined, r = record(mo, **kw)
    run = FakeRun()
    a = rh.track(app, CORNER)
    pts, meets = rh.pages_track(pages, CORNER)
    print(f"  (app: {len(app)} chars, {len(a)} points; HUD: {len(pages)} pages of {[len(p) for p in pages]} chars, "
          f"{r.taken} samples, {r.skipped} passed over, said {r.said}; joined by the app into {len(joined)} line(s))")
    if meets:
        run.check("pages meet, each read in the region the last ended in", max(g for g, _ in meets) <= 0.2, str([round(g, 2) for g, _ in meets]))
    run.check("JoinMeeting makes them one line", len(joined) == 1, str(len(joined)))
    j = rh.track(joined[0], CORNER) if joined else []
    if pts and j:
        run.check("joined as pages_track reads them", len(j) == len(pts) and max(math.dist(p[:2], q[:2]) for p, q in zip(j, pts)) < 0.11,
                  f"{len(j)} and {len(pts)} points")
    rh.compare(run, "app", a, "HUD", j or pts, CORNER, name)
    return run.fails, app, pages


def edges(fails):
    C = CORNER
    bad = 0
    # pages of 40 characters (nearly every point a page) over many short random drives: every page two points or more, and
    # the app's JoinMeeting makes one line of them that reads as the pages do
    for seed in range(40):
        rng = random.Random(seed)
        x, y, h, way, hd = 256100.0, 256100.0, 22.0, [], rng.uniform(0, 6.3)
        for i in range(rng.randint(3, 12)):
            hd += rng.uniform(-0.8, 0.8); x += 20 * math.cos(hd); y += 20 * math.sin(hd); way.append((x, y, h + rng.uniform(-2, 2)))
        stops = [(rng.uniform(10, 60), rng.uniform(2.5, 6))] if seed % 2 else []
        mo = motion(way, rng.uniform(4, 15), stops=stops, tail=rng.choice([0.2, 1.0, 3.0]))
        app, pages, joined, r = record(mo, page=40, tick=rng.choice([0.25, 0.5]), seed=seed)
        few = [i for i, p in enumerate(pages) if len(rh.track(rh.drive_lines(p)[0], (0, 0))) < 2]
        pts, meets = rh.pages_track(pages, C)
        j = rh.track(joined[0], C) if joined else []
        ok = not few and len(joined) == 1 and pts and len(j) == len(pts) and (not meets or max(g for g, _ in meets) <= 0.2)
        bad += not ok
        if not ok:
            print("seed", seed, "pages", len(pages), "few", few, "joined", len(joined), len(j), len(pts or []), meets[:3])
    print("short drives in pages of 40:", 40 - bad, "of 40 fine")
    fails["short pages"] = ["pages"] * bad

    # stood up 10 s at a stop and sat again: the wait there leaves the 10 s out
    y = 74.0
    way = [(256222, 256000 + y, 22), (256236, 256000 + y, 22), (256260, 256000 + y, 21.5)]
    mo = motion(way, 8, stops=[(14.0, 16.0)])
    t_stop = next(t for t, px, *_ in mo if px - 256000 >= 235.99)
    app, pages, joined, r = record(mo, stand=(t_stop + 3, t_stop + 13))
    w = [p[3] for p in rh.track(joined[0], C) if p[3]]
    print(f"stood 10 s of a 16 s stop: HUD's waits {w} (16 with the time stood), said {r.said}")
    fails["stood"] = [] if len(w) == 1 and w[0] <= 8 and r.said == ["waits", "again"] else ["stood"]

    # a wrong-frame moment far away for 4 s (longer than FAR_FOR): taken after 3 s
    r2 = hudsim.Recorder()
    r2.start((100, 100, 22), 0.0)
    t = 0.25
    for i in range(60):
        x = 100 + min(t, 5) * 5
        far = 8 <= i < 24
        r2.tick(t, (x - 256 if far else x, 100, 22)); t += 0.25
    r2.finish()
    # (as the app's: past FAR_FOR it's believed, the gap going straight; and going back is far too, so waited out again)
    print("a far place lasting 4 s:", r2.skipped, "passed over;", r2.pages_text()[0].splitlines()[1][:200])
    fails["far"] = [] if r2.skipped >= 24 else ["far"]


if __name__ == "__main__":
    fails = {}
    # the grid's drive: east with a wiggle, a 4 s stop 14 m on, over the border, coasting to a stop 30 m in
    y = 74.0
    way = [(256222, 256000 + y, 22), (256228, 256000 + y, 22), (256230, 256000 + y + 1.5, 22), (256233, 256000 + y, 22),
           (256236, 256000 + y, 22), (256260, 256000 + y, 21.5), (256290, 256000 + y + 1, 21.2)]
    mo = motion(way, 10, stops=[(14.2, 4.0)])
    for tick in (0.25, 0.5):
        f, *_ = scenario(f"the grid's drive, HUD at {1 / tick:.0f} Hz", mo, tick=tick)
        fails[f"grid {tick}"] = f
        f, *_ = scenario(f"the grid's drive, HUD at {1 / tick:.0f} Hz, pages of 100", mo, tick=tick, page=100)
        fails[f"grid pages {tick}"] = f
    f, *_ = scenario("the grid's drive, a crossing's moment in the wrong frame, the HUD 1.5 s in transit", mo, cross_glitch=True)
    fails["glitch"] = f

    # a long drive round four regions and back, hills, curves, three stops, at 14 m/s (slower in the bends)
    rng = random.Random(7)
    way, x, yy, h = [], 256100.0, 256060.0, 22.0
    heading = 0.0
    for i in range(160):
        heading += rng.uniform(-0.5, 0.5) + (0.35 if i % 40 > 30 else 0)
        x += 25 * math.cos(heading); yy += 25 * math.sin(heading); h = max(0, h + rng.uniform(-1.5, 1.5))
        way.append((x, yy, h))
    mo = motion(way, lambda d: 14 if int(d / 300) % 2 else 9, stops=[(500.0, 5.0), (1500.0, 12.0), (2900.0, 3.0)])
    print(f"\n(the long drive: {len(mo) / 100:.0f} s; its regions: "
          f"{sorted({(int((p[1] - CORNER[0]) // 256), int((p[2] - CORNER[1]) // 256)) for p in mo[::100]})})")
    for page in (8000, 600):
        f, app, pages = scenario(f"a long drive, pages of {page}", mo, page=page)
        fails[f"long {page}"] = f
    edges(fails)
    print("\nfailed:", {k: v for k, v in fails.items() if v} or "none")
    sys.exit(sum(len(v) for v in fails.values()))
