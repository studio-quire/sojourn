"""The road model (src/Sojourn.Access/Walk/RoadModel.cs) run again offline over a drive from a Sojourn Access session log,
on the scene the log's road lines saw, so a change to the model can be judged against her real roads.

  python tools/roadreplay.py LOG                       every `road: model` line in the log, built again
  python tools/roadreplay.py LOG --from 19:46 --to 19:52   only those between two times
  python tools/roadreplay.py LOG --pictures 8          pictures of 8 builds spread over the drive (0: none; all: every one)
  python tools/roadreplay.py LOG --surfaces            each surface the builds met: its name's say, its cells on road
                                                       land, and what made it road (name, land, texture) or not
  python tools/roadreplay.py LOG --build               build Sojourn Access first (tools/access.py's build;
                                                       SOJOURN_BUILD_ROOT builds and runs from a tree of its own)
  python tools/roadreplay.py LOG --rays                each of the log's cross-sections against the same rays cast in
                                                       the scene (always: how many of them agree, in a line)
  python tools/roadreplay.py LOG --shapes FILE         volumes guessed for parts a log from before one day gave none
                                                       (a JSON list; local/roadreplay/sanctuary-oasis-shapes.json is the
                                                       sky track's tubes and hollow boxes, fitted to her cross-sections)

LOG is a path, or part of a name in local/relay-logs, as tools/roadlog.py takes. What it does: reads the road lines
(roadlog.Log), writes the scene as JSON (the regions; each part the road log wrote with its box, rotation, names and top
texture; each parcel with its cells, name, whose and flags; the ground; each place a `road: model` line had her), runs
`SojournAccess --road-replay SCENE OUT` (Walk/RoadReplay.cs, the same build as in the session), and prints each place:
the log's reading, then the replay's, so a change shows as the readings it changes. Pictures (local/roadreplay/<log>/):
the replay's labels round her (road orange, not road grey, in the way purple, shut red, water blue, nothing drivable
black), the parts' outlines (road by name thicker), the middle traced ahead (green), her place and heading (white).

The scene is what the log wrote, not the whole world: parts smaller than 2 m, away from the road's level or beyond 25 m
of where she went aren't in it. A prim whose volume the log gave (`, volume ...`, from one day; or guessed, --shapes)
is built as the collision model builds it, hollows, cuts and tubes included; else a mesh is its box, a cylinder a prism,
other shapes their boxes, and a part that isn't a box or a mesh reaching more than 2 m over the floor is left out (its
cut unknown: the road pieces' curved tops would stand as walls). Prims are taken whole where their sphere meets the
build's box, as the session's are. The ground: what the log's rays met (cross-sections' ground, the ground under the
seat), spread to 12 m, the drive's middling ground beyond, and under any part never above its top (the rays met the
parts they crossed, and the map tiles show the road and paving over the ground; the session has the real ground); in a
region where no ray met the ground (the sky), 20 m, far under the floor as the real ground is. Where the model line had
her, the seat is put over the surface nearest the nearest `at` line's floor (the part it had under her first), as far
over it as there. All names are in. So a replay and the log agree closely near her way and can differ far off it: on her
first road the model as it was then, replayed, agreed with the log on whether she was on the road at every place
compared (39), while the widths and junctions it read differed in places. The cross-sections cast again say how near
the scene is to what her rays met (97% of rays on her first road; 48% over her log of 12-14, whose sky track is tubes,
hollowed boxes and meshes; 95-98% on that track's spiral with its tubes and boxes guessed). The pieces' outlines in the
pictures show which way a reading should go.
Written by Claude Opus 5.5; built shapes, the cross-sections cast again and the seat on her floor.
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
    the ground is, and in the session ground within 15 cm over a part takes the cell (RoadModel's Merge). At 20 m (the
    usual water height) where no ray met the ground in the region (the sky)."""
    import array
    pts = ground_samples(log, region)
    # (no ray met the ground in the region: a drive in the sky, where the floors' middle says nothing of the ground; taken
    # at the usual water height, far under the floor as the session's is, so the build looks as far down as it does there)
    g = [default if pts else 20.0] * (256 * 256)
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


def guessed(shapes, p):
    """A volume guessed for a part the log gave none (--shapes: older logs, before RoadLog wrote them): the first entry
    whose region matches and whose ids hold it, or whose shape and scale (each within 0.1 m) are its."""
    for e in shapes or ():
        if e.get("region") not in (None, p["region"]):
            continue
        if "ids" in e and p["id"] not in e["ids"]:
            continue
        if "shape" in e and e["shape"] != p["shape"]:
            continue
        if "scale" in e and any(abs(a - b) > 0.1 for a, b in zip(e["scale"], p["scale"])):
            continue
        return e["volume"]
    return None


def scene(log, t0, t1, shapes=None):
    # the objects a cross-section's ray met (by root): their tops stood over the ground
    met = set()
    for ac in log.acrosses:
        for kind, local, way, _ in ac["samples"]:
            if kind == "part" and not way:
                p = log.prims.get((ac["region"], local))
                met.add((ac["region"], p["root"] if p and p["root"] else local))
    prims = []
    for (r, i), p in log.prims.items():
        # (a region whose own line the log didn't write, past the road lines' cap, can't be placed)
        if r not in log.regions:
            continue
        tex = TEXTURE.search(p["rest"])
        root = log.prims.get((r, p["root"])) if p["root"] else None
        phantom = ", phantom" in p["rest"] or "physics none" in p["rest"]
        volume = p.get("volume") or guessed(shapes, p)
        # (a cut shape's box can stand far over what it is: the road pieces' curved tops reach 4.6 m over the road; with its
        # volume logged, or guessed, the replay builds the shape itself)
        tall = p["shape"] not in ("box", "mesh") and p["top"] - p["floor"] > 2 and not volume
        prims.append(dict(region=r, id=i, root=p["root"], name=p["name"], rootname=p["rootname"] if p["root"] else p["name"],
                          shape=p["shape"], scale=list(p["scale"]), pos=list(p["pos"]), rot=list(p["rot"]), top=p["top"],
                          texture=tex.group(1) if tex else None, solid=not phantom and not tall,
                          met=(r, p["root"] or i) in met, rootpos=list(root["pos"][:2]) if root else None,
                          volume=volume, hull="physics convex hull" in p["rest"], guessed=bool(volume and not p.get("volume"))))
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
        at = min(near, key=lambda a: abs(secs(a["t"]) - secs(m["t"]))) if near else None
        z = at["z"] if at else default + 2.4
        # (the nearest `at` line is a second or so off, 10 m along a ramp at her pace: what was under her seat there and how
        # far under, for the replay to find her floor where the model line had her: Walk/RoadReplay.cs)
        # (a neighbour's part, "4171^N", isn't one of her region's: no hint, the floor nearest the line's is taken)
        under = int(at["prim"]) if at and at["prim"] and "^" not in at["prim"] else None
        below = at["below"] if at and not math.isnan(at["below"]) else None
        poses.append(dict(t=m["t"], region=m["region"], x=m["x"], y=m["y"], z=z, heading=m["heading"], speed=m["speed"], under=under, below=below))
    # the log's cross-sections, cast again in the scene (how far it agrees with what her rays met)
    acrosses = [dict(t=ac["t"], region=ac["region"], x=ac["x"], y=ac["y"], heading=ac["heading"], floor=ac["floor"])
                for ac in log.acrosses if t0 <= ac["t"] <= t1 and ac["region"] in log.regions and len(ac["samples"]) == 25]
    return dict(regions=regions, prims=prims, parcels=parcels, poses=poses, acrosses=acrosses), models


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
    floor = roadlog.MODEL_FLOOR.search(rest)
    if floor:
        bits.append(f"her floor {floor.group(1)} ({floor.group(2)})")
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
    ap.add_argument("--shapes", help="a JSON list of volumes guessed for parts an older log gave none: each {region, ids or "
                                     "shape and scale, volume: the 18 numbers RoadLog.Volume writes}")
    ap.add_argument("--rays", action="store_true", help="each of the log's cross-sections against the same rays cast in the scene")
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
    shapes = json.loads(Path(a.shapes).read_text(encoding="utf-8")) if a.shapes else None
    scn, models = scene(log, t0, t1, shapes)
    if not scn["poses"]:
        sys.exit("no road model lines in that time")
    (out_dir / "scene.json").write_text(json.dumps(scn))
    result = out_dir / "replay.jsonl"
    p = subprocess.run([str(DOTNET), str(access.APP_DLL), "--road-replay", str(out_dir / "scene.json"), str(result)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    if p.returncode:
        sys.exit(f"the replay failed ({p.returncode}): {p.stderr[-2000:]}{p.stdout[-2000:]}")
    every = [json.loads(line) for line in result.read_text(encoding="utf-8").splitlines() if line.strip()]
    outs = [o for o in every if "across" not in o]
    built = sum(1 for p in scn["prims"] if p["volume"] and p["solid"])
    print(f"== {paths[0].name}: {len(outs)} builds, {len(scn['prims'])} parts ({built} built from their volumes"
          f"{', some guessed' if any(p['guessed'] for p in scn['prims']) else ''}), {len(scn['parcels'])} parcels")
    rays_report(log, scn, [o for o in every if "across" in o], a.rays)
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


def rays_report(log, scn, cast, each):
    """The log's cross-sections against the same rays cast in the scene: a ray agrees when both met the same part within
    0.25 m, or neither met a part (the ground, water and nothing alike: the scene's ground comes from these rays)."""
    if not cast:
        return
    agree = total = off = 0
    lines = []
    for ac, o in zip(scn["acrosses"], cast):
        logged = next((x for x in log.acrosses if x["t"] == ac["t"] and abs(x["x"] - ac["x"]) < 0.05 and abs(x["y"] - ac["y"]) < 0.05), None)
        if not logged:
            continue
        marks = []
        for (kind, local, way, dz), got in zip(logged["samples"], o["rays"]):
            if got == "-":
                ok = kind != "part"
            else:
                gid, gdz = got.split(":")
                ok = kind == "part" and not way and local == int(gid) and dz is not None and abs(dz - int(gdz) / 10) <= 0.25
            agree += ok
            total += 1
            marks.append("." if ok else "x")
        off += "x" in marks
        if each or "x" in marks:
            lines.append(f"   {ac['t']} {ac['region']} {ac['x']:.1f},{ac['y']:.1f} heading {ac['heading']}: {''.join(marks)}")
            if each:
                lines.append(f"      log:   {' '.join(k[0] if k[0] != 'part' else f'{k[1]}:{round(k[3] * 10) if k[3] is not None else chr(63)}' for k in logged['samples'])}")
                lines.append(f"      scene: {' '.join(o['rays'])}")
    print(f"the log's cross-sections cast again in the scene: {agree} of {total} rays agree ({agree / max(1, total):.0%}); "
          f"{off} of {len(cast)} cross-sections with a ray that doesn't")
    if each:
        print("\n".join(lines))


def log_line(log, m):
    for t, line in log.lines:
        if t == m["t"] and line.startswith("model in ") and f" at {m['x']:.1f},{m['y']:.1f} " in line:
            return short(line)
    return "(not found)"


if __name__ == "__main__":
    sys.exit(main())
