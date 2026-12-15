"""The road model (src/Sojourn.Access/Walk/RoadModel.cs) run again offline over a drive from a Sojourn Access session log,
on the scene the log's road lines saw, so a change to the model can be judged against her real roads.

  python tools/roadreplay.py LOG                       every `road: model` line in the log, built again
  python tools/roadreplay.py LOG --from 19:46 --to 19:52   only those between two times
  python tools/roadreplay.py LOG --pictures 8          pictures of 8 builds spread over the drive (0: none; all: every one)
  python tools/roadreplay.py LOG --surfaces            each surface the builds met: its name's say, its cells on road
                                                       land, and what made it road (name, land, texture) or not
  python tools/roadreplay.py LOG --build               build Sojourn Access first (tools/access.py's build;
                                                       SOJOURN_BUILD_ROOT builds and runs from a tree of its own)

LOG is a path, or part of a name in local/relay-logs, as tools/roadlog.py takes. What it does: reads the road lines
(roadlog.Log), writes the scene as JSON (the regions; each part the road log wrote with its box, rotation, names and top
texture; each parcel with its cells, name, whose and flags; the ground; each place a `road: model` line had her), runs
`SojournAccess --road-replay SCENE OUT` (Walk/RoadReplay.cs, the same build as in the session), and prints each place:
the log's reading, then the replay's, so a change shows as the readings it changes. Pictures (local/roadreplay/<log>/):
the replay's labels round her (road orange, not road grey, in the way purple, shut red, water blue, nothing drivable
black), the parts' outlines (road by name thicker), the middle traced ahead (green), her place and heading (white).

The scene is what the log wrote, not the whole world: parts smaller than 2 m, away from the road's level or beyond 25 m
of where she went aren't in it; a mesh is its box, a cylinder a prism, other shapes their boxes, and a part that isn't a
box or a mesh reaching more than 2 m over the floor is left out (its cut isn't logged: the road pieces' curved tops
would stand as walls). The ground: what the log's rays met (cross-sections' ground, the ground under the seat), spread
to 12 m, the drive's middling ground beyond, and under any part never above its top (the rays met the parts they
crossed, and the map tiles show the road and paving over the ground; the session has the real ground). All names are
in. So a replay and the log agree closely near her way and can differ far off it: on her first road the model as it was
then, replayed, agreed with the log on whether she was on the road at every place compared (39), while the widths and
junctions it read differed in places. The pieces' outlines in the pictures show which way a reading should go.
Written by Claude Opus 5.5, 2026-12-14.
"""
import argparse
import base64
import json
import math
import re
import statistics
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import roadlog  # noqa: E402
from buildenv import DOTNET  # noqa: E402

OUT = ROOT / "local" / "roadreplay"
N, CELL = 200, 0.5
TEXTURE = re.compile(r"(top texture [0-9a-f-]+|texture [0-9a-f-]+|no textures? sent)")


def heading_vec(h):
    r = math.radians(h)
    return math.sin(r), math.cos(r)


def ground_samples(log, region):
    """(x, y, z) where the log's rays met the ground in a region."""
    pts = []
    for ac in log.acrosses:
        if ac["region"] != region or len(ac["samples"]) != 25:
            continue
        hx, hy = heading_vec(ac["heading"])
        lx, ly = -hy, hx   # left of the heading
        for i, (kind, _, _, dz) in enumerate(ac["samples"]):
            if kind == "ground" and dz is not None:
                k = 12 - i
                pts.append((ac["x"] + lx * k, ac["y"] + ly * k, ac["floor"] + dz))
    for at in log.ats:
        if at["region"] == region and at["prim"] is None and not math.isnan(at["below"]):
            pts.append((at["x"], at["y"], at["z"] - at["below"]))
    return pts


def inside(poly, x, y):
    n, c = len(poly), False
    for i in range(n):
        (x1, y1), (x2, y2) = poly[i], poly[(i + 1) % n]
        if (y1 > y) != (y2 > y) and x < (x2 - x1) * (y - y1) / (y2 - y1) + x1:
            c = not c
    return c


def ground_grid(log, region, prims, default):
    """The region's ground at each metre: the rays' ground spread to 12 m (the nearer weighs more), else the default;
    under a part never above its top, less 5 cm. Where the log's rays crossed a part they met it, not the ground, and
    the map tiles show the road and the paving beside it over the ground; but the log can't say how far under a part
    the ground is, and in the session ground within 15 cm over a part takes the cell (RoadModel's Merge)."""
    import array
    pts = ground_samples(log, region)
    g = [default] * (256 * 256)
    buckets = {}
    for x, y, z in pts:
        buckets.setdefault((int(x) // 12, int(y) // 12), []).append((x, y, z))
    for iy in range(256):
        for ix in range(256):
            cx, cy = ix + 0.5, iy + 0.5
            num = den = 0.0
            for bx in range(int(cx) // 12 - 1, int(cx) // 12 + 2):
                for by in range(int(cy) // 12 - 1, int(cy) // 12 + 2):
                    for x, y, z in buckets.get((bx, by), ()):
                        d2 = (x - cx) ** 2 + (y - cy) ** 2
                        if d2 < 144:
                            w = 1 / (d2 + 0.25)
                            num += w * z
                            den += w
            if den:
                g[iy * 256 + ix] = num / den
    for p in prims:
        if p["region"] != region or not p["solid"]:
            continue
        poly = roadlog.footprint(p)
        if len(poly) < 3:
            continue
        xs, ys = [q[0] for q in poly], [q[1] for q in poly]
        for iy in range(max(0, int(min(ys))), min(256, int(max(ys)) + 1)):
            for ix in range(max(0, int(min(xs))), min(256, int(max(xs)) + 1)):
                if inside(poly, ix + 0.5, iy + 0.5):
                    k = iy * 256 + ix
                    g[k] = min(g[k], p["top"] - 0.05)
    return base64.b64encode(array.array("f", g).tobytes()).decode()


def scene(log, t0, t1):
    # the objects a cross-section's ray met (by root): their tops stood over the ground
    met = set()
    for ac in log.acrosses:
        for kind, local, way, _ in ac["samples"]:
            if kind == "part" and not way:
                p = log.prims.get((ac["region"], local))
                met.add((ac["region"], p["root"] if p and p["root"] else local))
    prims = []
    for (r, i), p in log.prims.items():
        tex = TEXTURE.search(p["rest"])
        root = log.prims.get((r, p["root"])) if p["root"] else None
        phantom = ", phantom" in p["rest"] or "physics none" in p["rest"]
        # (a cut shape's box can stand far over what it is: the road pieces' curved tops reach 4.6 m over the road)
        tall = p["shape"] not in ("box", "mesh") and p["top"] - p["floor"] > 2
        prims.append(dict(region=r, id=i, root=p["root"], name=p["name"], rootname=p["rootname"] if p["root"] else p["name"],
                          shape=p["shape"], scale=list(p["scale"]), pos=list(p["pos"]), rot=list(p["rot"]), top=p["top"],
                          texture=tex.group(1) if tex else None, solid=not phantom and not tall,
                          met=(r, p["root"] or i) in met, rootpos=list(root["pos"][:2]) if root else None))
    models = [m for m in log.models if t0 <= m["t"] <= t1 and m["region"] in log.regions]
    regions_used = {m["region"] for m in models} | {p["region"] for p in prims} | {r for r, _ in log.parcels}
    # (the drive's own floors: another drive's in the same log can be on a mountain)
    floors = [a["z"] - a["below"] for a in log.ats if t0 <= a["t"] <= t1 and not math.isnan(a["below"])] + \
             [ac["floor"] for ac in log.acrosses if t0 <= ac["t"] <= t1]
    default = statistics.median(floors) if floors else 20.0
    regions = []
    for r in sorted(regions_used):
        if r not in log.regions:
            continue
        gx, gy, size = log.regions[r]
        rs = [p for p in prims if p["region"] == r]
        local = [a["z"] - a["below"] for a in log.ats if a["region"] == r and t0 <= a["t"] <= t1 and not math.isnan(a["below"])]
        regions.append(dict(name=r, gx=gx, gy=gy, size=size, ground=ground_grid(log, r, [dict(p, **{"pos": tuple(p["pos"]), "scale": tuple(p["scale"]), "rot": tuple(p["rot"])}) for p in rs],
                                                                            statistics.median(local) if local else default)))
    parcels = []
    for (r, i), p in log.parcels.items():
        if not p["data"] or r not in log.regions:
            continue
        bits = p["data"]
        cells = [k for k in range(min(64 * 64, len(bits) * 8)) if bits[k >> 3] >> (k & 7) & 1]
        parcels.append(dict(region=r, id=i, name=p["name"], whose=p["whose"], flags=int(p["flags"], 16), cells=cells,
                            shut="may not enter" in p["more"]))
    poses = []
    for m in models:
        near = [a for a in log.ats if a["region"] == m["region"]]
        z = min(near, key=lambda a: abs(secs(a["t"]) - secs(m["t"])))["z"] if near else default + 2.4
        poses.append(dict(t=m["t"], region=m["region"], x=m["x"], y=m["y"], z=z, heading=m["heading"], speed=m["speed"]))
    return dict(regions=regions, prims=prims, parcels=parcels, poses=poses), models


def secs(t):
    h, m, s = map(int, t.split(":"))
    return h * 3600 + m * 60 + s


def short(line):
    """A model line's gist: on or off, where, how wide, the junctions and bends, how far known."""
    m = roadlog.MODEL.match(line if line.startswith("model ") else "model " + line)
    if not m:
        return line[:160]
    rest = m.groups()[-1]
    where = m.group(6)
    where = re.sub(r"on the road, ([\d.]+) m (right|left) of its middle, ([\d.]+) m wide.*", r"on, \1 m \2 of middle, \3 m wide", where)
    where = re.sub(r"off the road, the nearest ([\d.]+) m to her (left|right)", r"off, road \1 m \2", where)
    bits = [where]
    widths = re.search(r"\(widths ([\d.]+-[\d.]+)\)", rest)
    if widths:
        bits.append(f"widths {widths.group(1)}")
    for j in re.findall(r"; (junction in \d+ m)[^;]*?: ([^;]+)", rest):
        bits.append(f"{j[0]}: {j[1]}")
    for b in re.findall(r"; (bend (?:left|right) \d+ degrees in \d+ m)", rest):
        bits.append(b)
    for o in re.findall(r"; (an open area in \d+ m)", rest):
        bits.append(o)
    known = re.search(r"; known (\d+) m, then ([^;]+)", rest)
    if known:
        bits.append(f"known {known.group(1)} m, then {known.group(2)}")
    basis = re.search(r"road by name (\d+), by land (\d+), by texture (\d+); ground on road land (\d+)", rest)
    if basis:
        bits.append("name/land/texture/ground " + "/".join(basis.groups()))
    return "; ".join(bits)


LABEL_COLOURS = {0: (0, 0, 0), 1: (240, 140, 30), 2: (110, 110, 110), 3: (200, 30, 30), 4: (170, 60, 200), 5: (40, 90, 220)}


def picture(path, out, scn, log, pose):
    from PIL import Image, ImageDraw
    S = 4
    labels = base64.b64decode(out["labels"])
    ox, oy = out["origin"]
    img = Image.new("RGB", (N * S, N * S))
    px = img.load()
    for j in range(N):
        for i in range(N):
            c = LABEL_COLOURS.get(labels[j * N + i], (255, 0, 255))
            for dy in range(S):
                for dx in range(S):
                    px[i * S + dx, (N - 1 - j) * S + dy] = c
    d = ImageDraw.Draw(img, "RGBA")

    def to_px(x, y):
        return ((x - ox) / CELL * S, (N - (y - oy) / CELL) * S)

    offs = {r["name"]: ((r["gx"] - log.regions[pose["region"]][0]) * 256, (r["gy"] - log.regions[pose["region"]][1]) * 256) for r in scn["regions"]}
    for p in scn["prims"]:
        if p["region"] not in offs or not p["solid"]:
            continue
        o = offs[p["region"]]
        poly = [to_px(x + o[0], y + o[1]) for x, y in roadlog.footprint(dict(p, scale=tuple(p["scale"]), rot=tuple(p["rot"]), pos=tuple(p["pos"])))]
        if len(poly) >= 3:
            road = roadlog.is_road(p["rootname"] or p["name"] or "")
            d.polygon(poly, outline=(255, 230, 120, 255) if road else (255, 255, 255, 90), width=2 if road else 1)
    m = roadlog.MODEL.match("model " + out["line"])
    if m:
        rest = m.groups()[-1]
        if "; middle " in rest:
            mids = [tuple(map(float, q.split(","))) for q in re.findall(r"-?[\d.]+,-?[\d.]+", rest.split("; middle ", 1)[1].split(" (widths")[0])]
            if len(mids) >= 2:
                d.line([to_px(*q) for q in mids], fill=(60, 255, 90, 255), width=2)
            for q in mids:
                a = to_px(*q)
                d.ellipse([a[0] - 2, a[1] - 2, a[0] + 2, a[1] + 2], fill=(60, 255, 90, 255))
    c = to_px(pose["x"], pose["y"])
    hx, hy = heading_vec(pose["heading"])
    d.ellipse([c[0] - 5, c[1] - 5, c[0] + 5, c[1] + 5], outline=(255, 255, 255, 255), width=2)
    d.line([c, (c[0] + hx * 24, c[1] - hy * 24)], fill=(255, 255, 255, 255), width=2)
    d.text((4, 4), f"{pose['t']} replay: {short(out['line'])[:110]}", fill=(255, 255, 255, 255))
    img.save(path)


def main():
    ap = argparse.ArgumentParser(description="The road model run again over a drive from a log.")
    ap.add_argument("log", help="a path, or part of a name in local/relay-logs")
    ap.add_argument("--from", dest="t0", default="00:00:00")
    ap.add_argument("--to", dest="t1", default="23:59:59")
    ap.add_argument("--pictures", default="6", help="how many builds to draw (0, a number, or all)")
    ap.add_argument("--build", action="store_true", help="build Sojourn Access first")
    ap.add_argument("--surfaces", action="store_true", help="each surface the builds met: what it is, what made it road or not")
    ap.add_argument("--out", help="where the scene, the replay's lines and the pictures go")
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    t0, t1 = (t if t.count(":") == 2 else t + ":00" for t in (a.t0, a.t1))
    paths = roadlog.find(argparse.Namespace(logs=[a.log]))
    log = roadlog.Log(paths[0])
    if a.build:
        import access
        if access.build():
            sys.exit("the build failed")
    import access
    out_dir = Path(a.out) if a.out else OUT / paths[0].stem
    out_dir.mkdir(parents=True, exist_ok=True)
    scn, models = scene(log, t0, t1)
    if not scn["poses"]:
        sys.exit("no road model lines in that time")
    (out_dir / "scene.json").write_text(json.dumps(scn))
    result = out_dir / "replay.jsonl"
    p = subprocess.run([str(DOTNET), str(access.APP_DLL), "--road-replay", str(out_dir / "scene.json"), str(result)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    if p.returncode:
        sys.exit(f"the replay failed ({p.returncode}): {p.stderr[-2000:]}{p.stdout[-2000:]}")
    outs = [json.loads(line) for line in result.read_text(encoding="utf-8").splitlines() if line.strip()]
    print(f"== {paths[0].name}: {len(outs)} builds, {len(scn['prims'])} parts, {len(scn['parcels'])} parcels")
    for m, o in zip(models, outs):
        print(f"{m['t']} at {m['x']:.1f},{m['y']:.1f} heading {m['heading']}, {m['speed']:.1f} m/s")
        print(f"   log:    {log_line(log, m)}")
        print(f"   replay: {short(o['line']) if 'line' in o else '(no model: no floor under the car)'}")
    if a.surfaces:
        seen = {}
        for o in outs:
            for sf in o.get("surfaces", []):
                k = (sf["region"], sf["id"])
                e = seen.setdefault(k, dict(cells=0, land=0, road=set(), says=sf["says"]))
                if sf["cells"] > e["cells"]:
                    e["cells"], e["land"] = sf["cells"], sf["land"]
                e["road"].add(sf["basis"] if sf["road"] else "-")
        print("surfaces (the most cells any build gave it; on road land; road by what, or - not):")
        for (r, i), e in sorted(seen.items(), key=lambda kv: -kv[1]["cells"]):
            p = log.prims.get((r, i), {})
            name = p.get("name") or "(no name)"
            if p.get("rootname") and p.get("root"):
                name += f" <{p['rootname']}>"
            tex = (TEXTURE.search(p.get("rest", "")) or [None])[0] if p else None
            print(f"   {r} {i} {name[:34]:34} {(tex or '')[-36:-28]:8} cells {e['cells']:5} land {e['land']:5} says {str(e['says']):5} road {','.join(sorted(e['road']))}")
    want = len(outs) if a.pictures == "all" else int(a.pictures)
    if want:
        pics = []
        picks = [round(i * (len(outs) - 1) / max(1, want - 1)) for i in range(want)] if want < len(outs) else range(len(outs))
        for k in sorted(set(picks)):
            if "labels" not in outs[k]:
                continue
            path = out_dir / f"replay-{outs[k]['t'].replace(':', '')}.png"
            picture(path, outs[k], scn, log, scn["poses"][k])
            pics.append(str(path))
        print("pictures:\n   " + "\n   ".join(pics))


def log_line(log, m):
    for t, line in log.lines:
        if t == m["t"] and line.startswith("model in ") and f" at {m['x']:.1f},{m['y']:.1f} " in line:
            return short(line)
    return "(not found)"


if __name__ == "__main__":
    sys.exit(main())
