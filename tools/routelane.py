"""A route's drive along the road's lane (src/Sojourn.Access/Walk/WalkMode.RouteLane.cs) run offline over a ride from a Sojourn
Access session log: how far across the road she was, against where the drive would have kept her with the lane, and with it
off, by the session's own readings of the road.

  python tools/routelane.py LOG --from 12:25 --to 14:14       a ride's stretch (a route's drive along roads)
  python tools/routelane.py LOG --from 13:44 --to 13:48 --each   and each second's places, for a stretch
  python tools/routelane.py LOG ... --build                  build Sojourn Access first (tools/access.py's build; SOJOURN_BUILD_ROOT
                                                             builds and runs from a tree of its own)
  python tools/routelane.py LOG ... --keep middle --turn 0.8   the lane's side, and how fast the vehicle turns (rad/s)

LOG is a path, or part of a name in local/relay-logs, as tools/roadlog.py takes. What it does: her places in the log (the road
log's `at` lines and the model's, every 3 s each, a tenth of a metre) as the track (she rode a recorded route's drive to a few
tenths of a metre of its line), the `road: model` lines as the road (the middle each traced ahead, every 4 m, and the width
where she was); runs `SojournAccess --route-lane SCENE OUT` (Walk/WalkMode.RouteLaneReplay.cs: a vehicle driven along that track
at her pace by the session's own LaneLay and LaneAim, steered toward the aim), once with the lane and once without; and prints
how far right of the road's middle she was (the log), the drive without the lane and with it, each by the newest reading of the
road: the spread (tenth, middle and ninetieth hundredth), and how fast it wandered across (the median change over 10 s); how
much of the way the lane was taken, and why not where it wasn't; each time it was taken and given back.

What it can't say: how her horse or bike answers the keys (the vehicle turns at --turn at most, at her pace), what the model
would read a few metres across from where she was, what stood on the road (the model lines don't carry it), and anything
after a log's model lines stop (2500 a session, about two hours of a long drive). Written by Claude Opus 5.5.
"""
import argparse
import json
import re
import statistics
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import roadlog  # noqa: E402
from buildenv import DOTNET  # noqa: E402

OUT = ROOT / "local" / "routelane"
ENDS = re.compile(r"; known \d+ m, then ([^;]+)")


def secs(t):
    h, m, s = t.split(":")
    return int(h) * 3600 + int(m) * 60 + float(s)


def place_regions(log):
    """Regions the log didn't place (its `road: region` line written before the region's name came, so blank) placed by her
    crossings: her places either side of a border, a few seconds apart, are a region apart in the frames they're in."""
    seq = sorted((secs(a["t"]), a["region"], a["x"], a["y"]) for a in log.ats + log.models)
    for _ in range(50):
        added = 0
        for (ta, ra, xa, ya), (tb, rb, xb, yb) in zip(seq, seq[1:]):
            if ra == rb or tb - ta > 8 or (ra in log.regions) == (rb in log.regions):
                continue
            known, other = (ra, rb) if ra in log.regions else (rb, ra)
            (xk, yk), (xo, yo) = ((xa, ya), (xb, yb)) if known == ra else ((xb, yb), (xa, ya))
            gx, gy, size = log.regions[known]
            dx, dy = round((xk - xo) / 256), round((yk - yo) / 256)
            if (dx, dy) != (0, 0):
                log.regions[other] = (gx + dx, gy + dy, size)
                added += 1
        if not added:
            break


def scene(log, t0, t1, keep, turn):
    place_regions(log)

    def g(region, x, y):
        gx, gy, _ = log.regions[region]
        return gx * 256 + x, gy * 256 + y
    her = sorted({(secs(a["t"]), *g(a["region"], a["x"], a["y"])) for a in log.ats + log.models
                  if t0 <= a["t"] <= t1 and a["region"] in log.regions})
    if len(her) < 10:
        sys.exit("too few of her places in that time")
    track = [list(her[0][1:]) + [0.0]]
    last_t = her[0][0]
    for t, x, y in her[1:]:
        d = ((x - track[-1][0]) ** 2 + (y - track[-1][1]) ** 2) ** 0.5
        if d >= 1.0:
            track.append([x, y, round(min(20.0, d / max(0.5, t - last_t)), 2)])
            last_t = t
    track[-1][2] = 0.0
    models = []
    for m in log.models:
        if not (t0 <= m["t"] <= t1) or m["region"] not in log.regions or len(m["middle"]) < 2:
            continue
        e = ENDS.search(m["rest"])
        models.append(dict(t=secs(m["t"]), region=m["region"], x=m["x"], y=m["y"], heading=m["heading"], speed=m["speed"],
                           on=m["on"], off=m["off"], width=m["width"], middle=[list(p) for p in m["middle"]],
                           ends=e.group(1) if e else "", basis="; her floor a track:" if "her floor a track" in m["rest"] else ""))
    regions = [dict(name=n, gx=v[0], gy=v[1]) for n, v in log.regions.items()]
    return dict(regions=regions, track=track, her=[list(h) for h in her], models=models, keep=keep, turn=turn)


def run(scn, path, out, lane):
    import access
    scn = dict(scn, lane=lane)
    path.write_text(json.dumps(scn))
    p = subprocess.run([str(DOTNET), str(access.APP_DLL), "--route-lane", str(path), str(out)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    if p.returncode:
        sys.exit(f"the replay failed ({p.returncode}): {p.stderr[-2000:]}{p.stdout[-2000:]}")
    return [json.loads(line) for line in out.read_text(encoding="utf-8").splitlines() if line.strip()]


def clock(t):
    t = int(t)
    return f"{t // 3600:02}:{t // 60 % 60:02}:{t % 60:02}"


def spread(xs):
    if len(xs) < 5:
        return "too few"
    q = statistics.quantiles(xs, n=10)
    return f"{q[0]:+.1f} / {statistics.median(xs):+.1f} / {q[-1]:+.1f} m (spread {q[-1] - q[0]:.1f})"


def wander(rows, key):
    """The median change across the road over 10 s, from one second's row to the one ten on."""
    by = {round(r["t"]): r[key] for r in rows if key in r}
    ch = [abs(by[t + 10] - v) for t, v in by.items() if t + 10 in by]
    return f"{statistics.median(ch):.2f} m" if ch else "-"


def main():
    ap = argparse.ArgumentParser(description="A route's drive along the road's lane, offline over a ride from a log.")
    ap.add_argument("log", help="a path, or part of a name in local/relay-logs")
    ap.add_argument("--from", dest="t0", default="00:00:00")
    ap.add_argument("--to", dest="t1", default="23:59:59")
    ap.add_argument("--keep", default="right", choices=["right", "middle", "left"])
    ap.add_argument("--turn", type=float, default=1.2, help="how fast the vehicle turns at most, radians a second")
    ap.add_argument("--each", action="store_true", help="each second's places")
    ap.add_argument("--build", action="store_true", help="build Sojourn Access first")
    ap.add_argument("--out", help="where the scene and the replay's lines go")
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    t0, t1 = (t if t.count(":") == 2 else t + ":00" for t in (a.t0, a.t1))
    paths = roadlog.find(argparse.Namespace(logs=[a.log]))
    log = roadlog.Log(paths[0])
    if a.build:
        import access
        if access.build():
            sys.exit("the build failed")
    out_dir = Path(a.out) if a.out else OUT / paths[0].stem
    out_dir.mkdir(parents=True, exist_ok=True)
    scn = scene(log, t0, t1, a.keep, a.turn)
    tag = f"{t0.replace(':', '')}-{t1.replace(':', '')}"
    with_lane = run(scn, out_dir / f"scene-{tag}.json", out_dir / f"lane-{tag}.jsonl", True)
    without = run(scn, out_dir / f"scene-{tag}.json", out_dir / f"track-{tag}.jsonl", False)
    rows = [r for r in with_lane if "along" in r]
    rows0 = [r for r in without if "along" in r]
    length = scn["track"] and sum(((p[0] - q[0]) ** 2 + (p[1] - q[1]) ** 2) ** 0.5 for p, q in zip(scn["track"], scn["track"][1:]))
    print(f"== {paths[0].name} {t0} to {t1}: {len(scn['her'])} of her places, a track of {len(scn['track'])} points, {length:.0f} m; "
          f"{len(scn['models'])} readings of the road; keeping {a.keep}, turning {a.turn} rad/s at most")
    read = [r for r in rows if "across" in r]
    read0 = [r for r in rows0 if "across" in r]
    print(f"   right of the road's middle (tenth / middle / ninetieth), by the newest reading, {len(read)} seconds with one:")
    print(f"      she, as she rode:      {spread([r['her_across'] for r in read])}; wandering {wander(read, 'her_across')} in 10 s")
    print(f"      the drive, no lane:    {spread([r['across'] for r in read0])}; wandering {wander(read0, 'across')} in 10 s")
    print(f"      the drive, the lane:   {spread([r['across'] for r in read])}; wandering {wander(read, 'across')} in 10 s")
    on = [r for r in read if r["ease"] >= 0.999]
    print(f"      ... where on the lane: {spread([r['across'] for r in on])}; she there {spread([r['her_across'] for r in on])}")
    full = sum(1 for r in rows if r["ease"] >= 0.999)
    part = sum(1 for r in rows if 0 < r["ease"] < 0.999)
    print(f"   on the lane {100 * full / max(1, len(rows)):.0f}% of the seconds, easing {100 * part / max(1, len(rows)):.0f}%, the track "
          f"{100 * (len(rows) - full - part) / max(1, len(rows)):.0f}%; off the track a median {statistics.median([r['off_track'] for r in rows]):.1f} m, "
          f"{max(r['off_track'] for r in rows):.1f} at most (no lane: {statistics.median([r['off_track'] for r in rows0]):.1f}, {max(r['off_track'] for r in rows0):.1f})")
    bands = [0, 0.25, 0.5, 0.75, 0.9, 0.999, 1.01]
    print("   how far onto the lane, share of the seconds: " + ", ".join(
        f"{lo:.2f}-{min(hi, 1):.2f} {100 * sum(1 for r in rows if lo <= r['ease'] < hi) / max(1, len(rows)):.0f}%" for lo, hi in zip(bands, bands[1:])))
    whys = {}
    for r in rows:
        if r["ease"] == 0 and r["why"]:
            k = re.sub(r"-?\d+(\.\d+)?", "N", r["why"])
            whys[k] = whys.get(k, 0) + 1
    print("   the track, and why (seconds): " + "; ".join(f"{k} {n}" for k, n in sorted(whys.items(), key=lambda kv: -kv[1])[:8]))
    events = [r for r in with_lane if "change" in r or "note" in r or "summary" in r]
    takes = sum(1 for r in events if r.get("change", "").startswith("onto"))
    print(f"   taken {takes} times; the log's lines ({len(events)}):")
    for r in events[:40]:
        print(f"      {clock(r['t'])} {r.get('change') or r.get('note') or r.get('summary')}")
    if len(events) > 40:
        print(f"      ... {len(events) - 40} more; {events[-1].get('summary', '')}")
    if a.each:
        print("   each second: she / no lane / the lane, right of the middle; how far onto the lane; why not")
        by0 = {round(r["t"]): r for r in rows0}
        for r in rows:
            r0 = by0.get(round(r["t"]), {})
            print(f"      {clock(r['t'])} {r['along']:7.0f} m  {r.get('her_across', float('nan')):+5.1f} {r0.get('across', float('nan')):+5.1f} "
                  f"{r.get('across', float('nan')):+5.1f}  {r['ease']:.2f}  {r['why'][:90]}")


if __name__ == "__main__":
    sys.exit(main())
