"""The road model (src/Sojourn.Access/Walk/RoadModel.cs) read offline from thousands of places on the scripted test's road
(tools/access.py's `road_pieces`, `road_land_rects`), against what that road is: no grid, no app window, under a minute.

  python tools/roadsweep.py                 4000 places; exit code 1 if more than --most of them are misread
  python tools/roadsweep.py -n 20000 -v     more places; each misread one listed
  python tools/roadsweep.py --build         build Sojourn Access first (SOJOURN_BUILD_ROOT: a tree of its own)

Why: the model traces the road in 2 m steps from the car, so what it makes of a bend or a junction can hang on where in
those 2 m she is. A driven step meets a handful of places, different ones each run, and a misreading at 1 place in 25
looks like a flaky test: the T, 6 m after a bend, was read 5 m off with its ways "bearing left and sharp right" at 4% of
places, one of the causes of the road steps failing in most runs. Here it's a number.

The places are random but the same each run (--seed): along the road from its west end to 3 m into the short stretch
before the T, 1 m left to 3 m right of its middle, half of them turned up to 15 degrees from the road's way, at 6 m/s.
Right is: the T's middle within 3 m of where it is, its ways left and right; and from the first stretch, a bend right.
Then a quarter as many on the T's east arm, driving toward its end: right is every middle traced within 1 m of the arm's.
At 58% of places the last one or two went into the arm's corner, up to 3 m aside.
Claude Opus 5.6.
"""
import argparse
import array
import base64
import json
import math
import random
import re
import subprocess
import sys
import tempfile
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import access  # noqa: E402
from buildenv import DOTNET  # noqa: E402

EAST, WEST = access.COURSE_REGION, access.REGION
JUNCTION = re.compile(r"; junction in \d+ m at ([\d.-]+),([\d.-]+): ([^;]+)")


def scene():
    ground = {WEST: 19.5, EAST: 21.0}   # (Atelier's is lower, under the pieces' decks)
    regions = [dict(name=r, gx=1000 + (r == EAST), gy=1000, size=256,
                    ground=base64.b64encode(array.array("f", [ground[r]] * 65536).tobytes()).decode()) for r in (WEST, EAST)]
    prims = []
    for i, (region, name, x, y, z, sx, sy, sz, rot, texture) in enumerate(access.road_pieces(), 1):
        half = math.radians(rot) / 2
        prims.append(dict(region=region, id=i, root=None, name=name, rootname=name, shape="box", scale=[sx, sy, sz], pos=[x, y, z],
                          rot=[0, 0, math.sin(half), math.cos(half)], texture=texture and f"top texture {texture}", solid=True))

    def cells(w, s, e, n):
        return [cy * 64 + cx for cy in range(s // 4, n // 4) for cx in range(w // 4, e // 4)]
    parcels = [dict(region=r, id=1, name="Your Parcel", whose="another's", flags=0, cells=cells(0, 0, 256, 256)) for r in (WEST, EAST)]
    parcels += [dict(region=EAST, id=k, name=access.ROAD_LAND_NAME, whose="another's", flags=0, cells=cells(*map(int, rect)))
                for k, rect in enumerate(access.road_land_rects(), 2)]
    parcels.append(dict(region=EAST, id=99, name="Your Parcel", whose="another's", flags=0x200, cells=cells(*access.ROAD_BANNED), shut=True))
    return dict(regions=regions, prims=prims, parcels=parcels, acrosses=[])


def places(n, seed):
    """(the pose for the replay, whether it's on the first stretch with the bend still well ahead)"""
    rnd = random.Random(seed)
    line = access.ROAD_MIDDLE
    lengths = [math.dist(a, b) for a, b in zip(line, line[1:])]
    for i in range(n):
        s = first = rnd.uniform(4, sum(lengths[:2]) + 3)
        right, turned = rnd.uniform(-1, 3), rnd.choice([0, rnd.uniform(-15, 15)])
        for (a, b), length in zip(zip(line, line[1:]), lengths):
            if s <= length:
                break
            s -= length
        ux, uy = (b[0] - a[0]) / length, (b[1] - a[1]) / length
        x, y = a[0] + ux * s + uy * right, a[1] + uy * s - ux * right
        west = x < 0
        yield (dict(t=str(i), region=WEST if west else EAST, x=x + 256 * west, y=y, z=access.ROAD_TOP + 1.0,
                    heading=(90 - math.degrees(math.atan2(uy, ux)) + turned) % 360, speed=6.0), first < lengths[0] - 12)


def arm_places(n, seed):
    rnd = random.Random(seed)
    for i in range(n):
        yield dict(t=f"arm {i}", region=EAST, x=rnd.uniform(25, 41), y=rnd.uniform(37, 41), z=access.ROAD_TOP + 1.0,
                   heading=90 + rnd.uniform(-15, 35), speed=6.0)


def main():
    ap = argparse.ArgumentParser(description="The road model read from many places on the test road, offline.")
    ap.add_argument("-n", type=int, default=4000)
    ap.add_argument("--seed", type=int, default=5)
    ap.add_argument("--most", type=float, default=0.005, help="the share of places misread it may have")
    ap.add_argument("--build", action="store_true")
    ap.add_argument("-v", action="store_true", help="each misread place")
    a = ap.parse_args()
    if a.build and access.build():
        sys.exit("the build failed")
    scn, at, arm = scene(), list(places(a.n, a.seed)), list(arm_places(a.n // 4, a.seed))
    scn["poses"] = [p for p, _ in at] + arm
    with tempfile.TemporaryDirectory() as tmp:
        src, out = Path(tmp) / "scene.json", Path(tmp) / "out.jsonl"
        src.write_text(json.dumps(scn))
        p = subprocess.run([str(DOTNET), str(access.APP_DLL), "--road-replay", str(src), str(out)], capture_output=True, text=True)
        if p.returncode:
            sys.exit(f"the replay failed ({p.returncode}): {p.stderr[-2000:]}")
        outs = [json.loads(l) for l in out.read_text(encoding="utf-8").splitlines()]
    lines = [o.get("line", "") for o in outs]
    read, wrong = Counter(), 0
    for (pose, first), line in zip(at, lines):
        j = JUNCTION.search(line)
        said = "no junction"
        if j:
            off = math.dist((float(j[1]) - 256 * (pose["region"] == WEST), float(j[2])), access.ROAD_J)
            said = " and ".join(sorted(re.sub(r" \d+ m wide.*", "", w) for w in j[3].split(", ") if "wide" in w)) + (", over 3 m off" if off > 3 else "")
        if first and "bend right" not in line:
            said += "; no bend right"
        read[said] += 1
        if said != "left and right":
            wrong += 1
            if a.v:
                print(f"{pose['region']} {pose['x']:.2f},{pose['y']:.2f} heading {pose['heading']:.0f}: {said}")
    for said, k in read.most_common():
        print(f"{k:6} {k / a.n:6.1%}  {said}")
    print(f"{wrong} of {a.n} misread ({wrong / a.n:.2%}; {a.most:.1%} allowed)")
    aside = 0
    for pose, o in zip(arm, outs[a.n:]):
        worst = max((abs(p[1] - access.ROAD_CROSS[1][1]) for p in o.get("middle") or []), default=99)
        if worst > 1:
            aside += 1
            if a.v:
                print(f"{pose['region']} {pose['x']:.2f},{pose['y']:.2f} heading {pose['heading']:.0f}: a middle {worst:.1f} m aside")
    print(f"toward the arm's end: {aside} of {len(arm)} with a middle over 1 m aside ({aside / len(arm):.1%}; 1% allowed)")
    return int(wrong > a.n * a.most or aside > len(arm) * 0.01)


if __name__ == "__main__":
    sys.exit(main())
