"""How a route's flight went, from a log (a tester's, or the app's own): python tools/flightfit.py LOG

For each flown drive in it: how far off its track (the route: lines, 2 s apart), and how the vehicle moves (the flight:
lines, half a second apart, since then): its turn under the turn keys, its push, drag and slide, each a time
constant as tools/routecheck/Carpet.cs has them, so a model there can be made of it. Region-crossing gaps are left out.
Claude Opus 5.6."""
import math, re, sys
import numpy as np

def wrap(a): return (a + math.pi) % (2 * math.pi) - math.pi

def looks(lines):
    out = []
    for line in lines:
        m = re.search(r"flight: each half second, [^:]*: (.*)", line)
        for one in m.group(1).split(" | ") if m else []:
            w = re.fullmatch(r"([-\d.]+),([-\d.]+),([-\d.]+) (-?\d+) ([-\d.]+),([-\d.]+) (\S+)\s*", one)
            if not w: continue
            keys = {k: int(n) / 10 for k, n in re.findall(r"([ulr])(\d+)", w[7])}
            out.append((float(w[1]), float(w[2]), math.radians(int(w[4])), float(w[5]), float(w[6]), keys.get("u", 0), keys.get("l", 0) - keys.get("r", 0), "d" in w[7]))
    return out

def fit(rows):
    turn, push, slide = [], [], []
    for a, b, c in zip(rows, rows[1:], rows[2:]):
        if max(math.dist(p[:2], q[:2]) for p, q in ((a, b), (b, c))) > 15: continue
        r0, r1 = wrap(b[2] - a[2]) / .5, wrap(c[2] - b[2]) / .5
        turn.append(((r1 - r0) / .5, (b[6] + c[6]) / 2, -(r0 + r1) / 2))
        if c[7] or b[7]: continue
        # the velocity a push would keep, on the axes it has halfway
        yaw = b[2] + wrap(c[2] - b[2]) / 2
        f, s = (math.cos(yaw), math.sin(yaw)), (-math.sin(yaw), math.cos(yaw))
        along = [q[3] * f[0] + q[4] * f[1] for q in (b, c)]; aside = [q[3] * s[0] + q[4] * s[1] for q in (b, c)]
        push.append(((along[1] - along[0]) / .5, c[5], -c[5] * sum(along) / 2, -(1 - c[5]) * sum(along) / 2))
        slide.append(((aside[1] - aside[0]) / .5, -c[5] * sum(aside) / 2, -(1 - c[5]) * sum(aside) / 2))
    solve = lambda rows: np.linalg.lstsq(np.array(rows)[:, 1:], np.array(rows)[:, 0], rcond=None)[0]
    over = lambda x: f"{1 / x:.1f} s" if x > .02 else "not seen"
    if len(turn) < 30: return "too little of it for a fit"
    gains, loses = solve(turn)
    p, up, free = solve(push)
    su, sf = solve(slide)
    return (f"{len(turn)} half seconds: a turn key adds {math.degrees(gains):.0f} degrees a second each second, the turn dies in {over(loses)}: {math.degrees(gains / max(loses, .05)):.0f} at most; "
            f"Up toward {p / max(up, .02):.0f} m/s in {over(up)}, let go it slows in {over(free)}; its slide dies in {over(su)} with Up, {over(sf)} without")

def main():
    lines = open(sys.argv[1], encoding="utf-8", errors="replace").read().splitlines()
    starts = [i for i, l in enumerate(lines) if "convoy: driving the route:" in l or "convoy: driving to the waypoints" in l]
    for i, end in zip(starts, starts[1:] + [len(lines)]):
        part = lines[i:end]
        # (from where it first came within 3 m of the track: it may begin well off it)
        off = [float(m[1]) for l in part if "flown" in l and "up to it first" not in l and "down to it first" not in l and ", waiting" not in l and (m := re.search(r"route: .* along of \d+, ([\d.]+) m off it", l))]
        first = next((k for k, o in enumerate(off) if o < 3), 0)
        off = sorted(off[first:])
        if not off: continue
        print(lines[i][:160])
        print(f"  off its track: a median {off[len(off) // 2]:.1f} m, nine in ten within {off[int(len(off) * .9)]:.1f}, {off[-1]:.1f} at most ({len(off)} looks)")
        if rows := looks(part): print("  " + fit(rows))
        for l in part:
            if "flight: how it turns: a key" in l: told = l
        if any("flight: how it turns: a key" in l for l in part): print("  as the app learned it: " + told.split("how it turns: ")[1])

main()
