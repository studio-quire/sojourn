"""The road lines in a Sojourn Access session log (Walk/RoadLog.cs; docs/access-app.md > Walk mode > The road in the log),
read out and drawn over Second Life's map tiles, for working out how a road shows in what the app gets.

  python tools/roadlog.py                     the newest log of the tester named "tester" in local/relay-logs
  python tools/roadlog.py LOG...              these logs: a path, or part of a name in local/relay-logs (a date: 20270314)
  python tools/roadlog.py LOG --out DIR       where the pictures go (local/roadlog/<the log's name>/ by default)
  python tools/roadlog.py LOG --scale 3       pixels a metre (2 by default: a region 512 pixels a side)
  python tools/roadlog.py LOG --no-tiles      no map tiles (no network), as for a local grid's log: its regions' places are
                                              another part of Second Life's map
  python tools/roadlog.py LOG --lines         every road line as well, the cells left out

What it says, for each drive (a "road: on" to its "road: off"): the seat and whether she drove it, its time and the
regions in order, and how many of each line; then for the whole log: each region's overlay (whose cells, by kind) and
whether a neighbour's came; each parcel (whose, name, category, auto-return, flags, the overlay's kind for it, its
cells); the parcels asked of neighbours and whether they answered; the parts logged, by whose and by name (those with
"road" in the name first), and what the seat was on (the part under it each look, by name); and the cross-sections'
middles (what was under the way). Then a picture per few regions (3 by 3 at most, north up, a 256 m region a map tile
each, fetched from map.secondlife.com once and kept in local/roadlog-tiles): parcels the Lindens' filled yellow, hers
green, a group's teal; the overlay's parcel edges in their kind's colour (others' red, for sale orange); the parts as
their outlines seen from above (a name with road in it orange, the Lindens' yellow, the rest grey, the parts under her
thicker); the cross-sections' samples (a part blue, the ground brown, water cyan); the road model's middles traced ahead
green, a green dot where it had her on the road; the seat's path magenta, its start a ring. Paths of the pictures at
the end. The road model's lines (`road: model`, Walk/RoadModel.cs) are summed up too: how often it had her on the road,
off it, or with none near, the widths, how far right of the middle, which signals made road, how long its builds took.

The map tiles are public (the viewers' world map and maps.secondlife.com use them; no login, nothing of ours sent but
the region's place). Names in a sent log are as Send a log left them ("person 3" for anyone's name). Written by Claude
Opus 5.5, 2026-12-13.
"""
import argparse
import base64
import math
import re
import sys
import urllib.request
import zlib
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "local" / "relay-logs"
TILES = ROOT / "local" / "roadlog-tiles"
OUT = ROOT / "local" / "roadlog"

ROAD = re.compile(r"^(\d\d:\d\d:\d\d) .*?\broad: (.*)$")
NUM = r"(-?[\d.]+|NaN)"
AT = re.compile(rf"^at (.+?) {NUM},{NUM},{NUM} heading (\d+), {NUM} m/s; under: (prim (\S+)|ground) {NUM} m below the seat; parcel (\S+) \((.*)\)$")
ACROSS = re.compile(rf"^across (.+?) {NUM},{NUM} heading (\d+) floor {NUM}: (.*)$")
REGION = re.compile(r"^region (.+?) at (\d+),(\d+) \(the grid's regions\), (\d+) m$")
OVERLAY = re.compile(r"^overlay (.+?) \((the region she's in|a neighbour)\)(?:, (\d) of 4 packets)?: (.*?); (\d+) cells with a west or south edge; zlib base32: ([a-z2-7]+)$")
NO_OVERLAY = re.compile(r"^overlay (.+?) \((the region she's in|a neighbour)\): none yet")
PARCEL = re.compile(r'^parcel (.+?) (\d+) "([^"]*)": (.+?), category (\w+), area (\d+) square metres, auto-return ([^,]+), flags 0x([0-9a-f]+), '
                    r"status (\w+)(.*?), overlay ([^;]+)(?:; (\d+) cells, zlib base32: ([a-z2-7]+)|; no cells sent)$")
ASKED = re.compile(r"^parcel asked of (.+?) \((the region she's in|a neighbour)\)(?: at [\d,]+)?: (.*)$")
NAME = r'("[^"]*"|\(no name came\))'
SHAPES = "box|tube|cylinder|torus|prism|ring|half-circle|sphere|sculpt|mesh|other"
PRIM = re.compile(rf"^prim (.+?) (\d+) {NAME} \((a root, \d+ parts?|root (\d+) {NAME}, \d+ parts)\) (.+?): ({SHAPES}) {NUM} x {NUM} x {NUM} "
                  rf"at {NUM},{NUM},{NUM} rot {NUM},{NUM},{NUM},{NUM}, top {NUM} \(floor {NUM}\), (.*)$")

MODEL = re.compile(rf"^model in (.+?) at {NUM},{NUM} heading (\d+), {NUM} m/s: (on the road, {NUM} m (right|left) of its middle, {NUM} m wide|off the road, the nearest {NUM} m to her (left|right)|no road within 10 m)(.*)$")
MODEL_BASIS = re.compile(r"road by name (\d+), by land (\d+), by texture (\d+); ground on road land (\d+) square metres; (\d+) surfaces' names not in yet(?:; her floor [^;]*)?; (\d+) ms, (\d+) triangles")
# (the floor she was on taken as the road where nothing else made one, or not, and why: RoadModel.TrackFloor)
MODEL_FLOOR = re.compile(r"; her floor (a track|not a track): ([^;]*)")
# (a prim's shape as the region sent it: RoadLog.Volume, VolumeParams.FromWire's 18 numbers)
VOLUME = re.compile(r", volume ((?:-?\d+ ){17}-?\d+)")

KIND_COLOURS = {"others'": (230, 40, 40), "for sale": (255, 140, 0), "auction": (150, 60, 255), "hers": (40, 220, 40),
                "her group's": (0, 190, 190), "public": (255, 255, 255)}
KINDS = ["public", "others'", "her group's", "hers", "for sale", "auction"]


def unpack(text):
    return zlib.decompress(base64.b32decode(text.upper() + "=" * (-len(text) % 8)))


def f(x):
    try:
        return float(x)
    except (TypeError, ValueError):
        return float("nan")


def tokens(text):
    """An across line's samples, L12 to R12: each (kind, local id or None, the neighbour's way or "", height over the floor)."""
    out = []
    for word in text.split():
        tok, _, n = word.partition("*")
        for _ in range(int(n) if n else 1):
            if tok == "-":
                out.append(("none", None, "", None))
            elif tok == "w":
                out.append(("water", None, "", None))
            elif tok.startswith("g"):
                out.append(("ground", None, "", int(tok[1:]) / 10))
            else:
                ident, _, dm = tok.partition(":")
                local, _, way = ident.partition("^")
                out.append(("part", int(local), way, int(dm) / 10 if dm else None))
    return out


class Drive:
    def __init__(self, t, seat):
        self.t0, self.t1, self.seat, self.why = t, t, seat, ""
        self.regions = []
        self.counts = Counter()


class Log:
    def __init__(self, path):
        self.path = path
        self.regions = {}        # name -> (gx, gy, size)
        self.overlays = {}       # name -> (whose, packets, kinds text, bytes)
        self.no_overlay = {}     # name -> whose
        self.parcels = {}        # (region, id) -> dict
        self.asked = []          # (time, region, whose, outcome)
        self.prims = {}          # (region, id) -> dict
        self.ats = []            # dicts
        self.acrosses = []       # dicts
        self.models = []         # dicts: the road model's lines (RoadModel.cs)
        self.drives = []
        self.lines = []
        self.failed = []
        self.read()

    def read(self):
        drive = None
        text = self.path.read_text(encoding="utf-8", errors="replace")
        for raw in text.splitlines():
            m = ROAD.match(raw)
            if not m:
                continue
            t, line = m.groups()
            self.lines.append((t, line))
            kind = line.split(" ", 1)[0].rstrip(":")
            if kind == "on":
                drive = Drive(t, line[3:])
                self.drives.append(drive)
            elif kind == "off" and drive:
                drive.t1, drive.why = t, line[5:]
                drive = None
            if drive:
                drive.t1 = t
                drive.counts[kind] += 1
            if line.startswith(("(a pass failed", "model (a build failed", "(the road model's pass failed")):
                self.failed.append((t, line))
            elif m2 := AT.match(line):
                r, x, y, z, hd, v, under, prim, below, parcel, pk = m2.groups()
                self.ats.append(dict(t=t, region=r, x=f(x), y=f(y), z=f(z), heading=int(hd), speed=f(v), prim=prim,
                                     below=f(below), parcel=parcel, kind=pk))
                if drive and (not drive.regions or drive.regions[-1] != r):
                    drive.regions.append(r)
            elif m2 := MODEL.match(line):
                r, x, y, hd, v, where, off, side, width, by, offside, rest = m2.groups()
                middle = [tuple(map(float, q.split(","))) for q in re.findall(r"-?[\d.]+,-?[\d.]+", rest.split("; middle ", 1)[1].split(" (widths")[0])] if "; middle " in rest else []
                basis = MODEL_BASIS.search(rest)
                self.models.append(dict(t=t, region=r, x=f(x), y=f(y), heading=int(hd), speed=f(v),
                                        on=where.startswith("on"), off=f(off) * (1 if side == "right" else -1) if off else None,
                                        width=f(width) if width else None, off_by=f(by) if by else None, middle=middle,
                                        junction="; junction in" in rest, bend="; bend " in rest,
                                        basis=tuple(int(g) for g in basis.groups()) if basis else None, rest=rest))
            elif m2 := ACROSS.match(line):
                r, x, y, hd, fl, toks = m2.groups()
                self.acrosses.append(dict(t=t, region=r, x=f(x), y=f(y), heading=int(hd), floor=f(fl), samples=tokens(toks)))
            elif m2 := REGION.match(line):
                self.regions[m2.group(1)] = (int(m2.group(2)), int(m2.group(3)), int(m2.group(4)))
            elif m2 := OVERLAY.match(line):
                r, whose, packets, counts, edges, cells = m2.groups()
                try:
                    data = unpack(cells)
                except Exception:
                    data = None
                self.overlays[r] = dict(whose=whose, packets=packets, counts=counts, edges=int(edges), data=data)
            elif m2 := NO_OVERLAY.match(line):
                self.no_overlay[m2.group(1)] = m2.group(2)
            elif m2 := PARCEL.match(line):
                (r, ident, name, whose, cat, area, ret, flags, status, more, okind, ncells, cells) = m2.groups()
                try:
                    data = unpack(cells) if cells else None
                except Exception:
                    data = None
                self.parcels[(r, int(ident))] = dict(region=r, id=int(ident), name=name, whose=whose, category=cat, area=int(area),
                                                     ret=ret, flags=flags, status=status, more=more.strip(", "), kind=okind,
                                                     cells=int(ncells) if ncells else 0, data=data)
            elif m2 := ASKED.match(line):
                self.asked.append((t, m2.group(1), m2.group(2), m2.group(3)))
            elif m2 := PRIM.match(line):
                g = m2.groups()
                r, ident, name, linkset, root, rootname, whose, shape = g[:8]
                sx, sy, sz, px, py, pz, qx, qy, qz, qw, top, floor = map(f, g[8:20])
                rest = g[20]
                why = "under her" if rest.endswith("under her") else "across" if rest.endswith("across") else ""
                vol = VOLUME.search(rest)
                self.prims[(r, int(ident))] = dict(region=r, id=int(ident), name=name.strip('"') if name.startswith('"') else None,
                                                   root=int(root) if root else None, rootname=rootname.strip('"') if rootname and rootname.startswith('"') else None,
                                                   linkset=linkset, whose=whose, shape=shape, scale=(sx, sy, sz), pos=(px, py, pz),
                                                   rot=(qx, qy, qz, qw), top=top, floor=floor, rest=rest, why=why,
                                                   volume=[int(v) for v in vol.group(1).split()] if vol else None)

    def name_of(self, region, local):
        p = self.prims.get((region, local))
        if not p:
            return None
        n = p["name"] or "(no name)"
        if p["rootname"] and p["rootname"] != n:
            n = f"{n} (of {p['rootname']})"
        return n


def neighbour(log, region, way):
    """The region the way ("N", "SE") points to from region, by the grid places the log gave."""
    if not way or region not in log.regions:
        return region
    gx, gy, _ = log.regions[region]
    gx += way.count("E") - way.count("W")
    gy += way.count("N") - way.count("S")
    return next((n for n, (x, y, _) in log.regions.items() if (x, y) == (gx, gy)), None)


def is_road(name):
    return bool(name) and re.search(r"road|street|route|highway|hwy|asphalt|pavement|causeway", name, re.I) is not None


# ---- the text ----------------------------------------------------------------------------------------------------------

def report(log, a):
    out = [f"== {log.path.name}: {len(log.lines)} road lines, {sum(len(l) for _, l in log.lines)} characters"]
    if not log.lines:
        out.append("   no road lines (a build before road logging, or no drive off rails)")
        return out
    for i, d in enumerate(log.drives, 1):
        counts = ", ".join(f"{k} {n}" for k, n in d.counts.most_common())
        out.append(f"DRIVE {i}: {d.seat}, {d.t0} to {d.t1}{', ' + d.why if d.why else ''}")
        out.append(f"   regions: {' > '.join(d.regions) or '(no at lines)'}; lines: {counts}")
    for t, line in log.failed:
        out.append(f"   FAILED {t} {line}")

    out.append("overlays:")
    for r in sorted(set(log.overlays) | set(log.no_overlay)):
        o = log.overlays.get(r)
        if o:
            out.append(f"   {r} ({o['whose']}{', ' + o['packets'] + ' of 4 packets' if o['packets'] else ''}): {o['counts']}; {o['edges']} edge cells")
        else:
            out.append(f"   {r} ({log.no_overlay[r]}): none came in 20 s")
    out.append("parcels (whose, name, category, auto-return, overlay kind, cells, area):")
    for (r, _), p in sorted(log.parcels.items(), key=lambda kv: (kv[1]["whose"] != "the Lindens'", kv[0])):
        width = strip_width(p["data"]) if p["data"] else None
        out.append(f"   {r} {p['id']}: {p['whose']}, \"{p['name']}\", {p['category']}, auto-return {p['ret']}, overlay {p['kind']}, {p['cells']} cells"
                   f"{f' (about {width} cells across)' if width else ''}, {p['area']} m2, status {p['status']}{', ' + p['more'] if p['more'] else ''}")
    if log.asked:
        out.append("parcels asked of the regions around:")
        for t, r, whose, outcome in log.asked:
            out.append(f"   {t} {r} ({whose}): {outcome}")

    out.append(f"parts at the road's level: {len(log.prims)}, by whose: "
               + ", ".join(f"{w} {n}" for w, n in Counter(p["whose"] for p in log.prims.values()).most_common()))
    names = Counter((p["name"] or "(no name)") for p in log.prims.values())
    roads = [(n, c) for n, c in names.most_common() if is_road(n)]
    if roads:
        out.append("   named as road: " + "; ".join(f"{n} x{c}" for n, c in roads[:25]))
    out.append("   the commonest names: " + "; ".join(f"{n} x{c}" for n, c in names.most_common(20)))
    under = Counter()
    for at in log.ats:
        if at["prim"]:
            local, _, way = at["prim"].partition("^")
            r = neighbour(log, at["region"], way)
            under[(log.name_of(r, int(local)) or f"part {local} (no line)", log.prims.get((r, int(local)), {}).get("whose", "?"))] += 1
        else:
            under[("the ground", "")] += 1
    out.append("   under the seat (each 'at'): " + "; ".join(f"{n}{' (' + w + ')' if w else ''} x{c}" for (n, w), c in under.most_common(12)))
    mid = Counter()
    widths = []
    for ac in log.acrosses:
        s = ac["samples"]
        if len(s) != 25:
            continue
        kind, local, way, _ = s[12]
        if kind == "part":
            r = neighbour(log, ac["region"], way)
            mid[log.name_of(r, local) or f"part {local}"] += 1
            # how far the same part reaches either side of the middle
            left = next((k for k in range(12, -1, -1) if s[k][1] != local), -1)
            right = next((k for k in range(12, 25) if s[k][1] != local), 25)
            widths.append(right - left - 1)
        else:
            mid[kind] += 1
    if mid:
        out.append("   under the middle of each cross-section: " + "; ".join(f"{n} x{c}" for n, c in mid.most_common(10)))
    if widths:
        widths.sort()
        out.append(f"   the middle's part across the way, metres (1 m rays): median {widths[len(widths) // 2]}, from {widths[0]} to {widths[-1]}")
    if log.models:
        ms = log.models
        on = sum(m["on"] for m in ms)
        off = [m for m in ms if not m["on"] and m["off_by"] is not None]
        widths = sorted(m["width"] for m in ms if m["width"])
        out.append(f"the road model: {len(ms)} lines; on the road {on}, off it {len(off)} (the road a median "
                   f"{sorted(m['off_by'] for m in off)[len(off) // 2] if off else '-'} m off), no road within 10 m {len(ms) - on - len(off)}")
        if widths:
            out.append(f"   width where she was: median {widths[len(widths) // 2]} m, from {widths[0]} to {widths[-1]}; "
                       "how far right of the middle: " + ", ".join(f"{m['off']:+.1f}" for m in ms if m["on"])[:300])
        bases = [m["basis"] for m in ms if m["basis"]]
        if bases:
            out.append("   road by name, land, texture (the most in any one model): "
                       f"{max(b[0] for b in bases)}, {max(b[1] for b in bases)}, {max(b[2] for b in bases)}; ground on road land up to "
                       f"{max(b[3] for b in bases)} square metres; builds {sorted(b[5] for b in bases)[len(bases) // 2]} ms median, "
                       f"{max(b[5] for b in bases)} at most, over up to {max(b[6] for b in bases)} triangles")
        out.append(f"   junctions in {sum(m['junction'] for m in ms)} lines, bends in {sum(m['bend'] for m in ms)}")
    if a.lines:
        out.append("lines:")
        for t, line in log.lines:
            out.append(f"   {t} {re.sub(r'base32: [a-z2-7]+', 'base32: ...', line)}")
    return out


def strip_width(bits, per=64):
    """A parcel's typical width in cells: its cell count over the length of its longest run of rows or columns."""
    cells = [(i % per, i // per) for i in range(min(per * per, len(bits) * 8)) if bits[i >> 3] >> (i & 7) & 1]
    if not cells:
        return None
    xs = {x for x, _ in cells}
    ys = {y for _, y in cells}
    return round(len(cells) / max(len(xs), len(ys)), 1)


# ---- the pictures ------------------------------------------------------------------------------------------------------

def tile(gx, gy, fetch):
    TILES.mkdir(parents=True, exist_ok=True)
    path = TILES / f"map-1-{gx}-{gy}.jpg"
    if not path.exists() and fetch:
        try:
            req = urllib.request.Request(f"https://map.secondlife.com/map-1-{gx}-{gy}-objects.jpg", headers={"User-Agent": "map tile viewer"})
            with urllib.request.urlopen(req, timeout=20) as r:
                path.write_bytes(r.read())
        except Exception as x:
            print(f"   (no map tile for {gx},{gy}: {x})")
            return None
    return path if path.exists() else None


def footprint(p):
    """A part's outline seen from above: the convex hull of its box's corners, turned by its rotation."""
    sx, sy, sz = p["scale"]
    qx, qy, qz, qw = p["rot"]

    def turn(v):
        # q v q* for a unit quaternion
        x, y, z = v
        tx, ty, tz = 2 * (qy * z - qz * y), 2 * (qz * x - qx * z), 2 * (qx * y - qy * x)
        return (x + qw * tx + (qy * tz - qz * ty), y + qw * ty + (qz * tx - qx * tz), z + qw * tz + (qx * ty - qy * tx))

    pts = []
    for cx in (-sx / 2, sx / 2):
        for cy in (-sy / 2, sy / 2):
            for cz in (-sz / 2, sz / 2):
                x, y, _ = turn((cx, cy, cz))
                pts.append((p["pos"][0] + x, p["pos"][1] + y))
    return hull(pts)


def hull(pts):
    pts = sorted(set(pts))
    if len(pts) <= 2:
        return pts

    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])

    lower, upper = [], []
    for p in pts:
        while len(lower) >= 2 and cross(lower[-2], lower[-1], p) <= 0:
            lower.pop()
        lower.append(p)
    for p in reversed(pts):
        while len(upper) >= 2 and cross(upper[-2], upper[-1], p) <= 0:
            upper.pop()
        upper.append(p)
    return lower[:-1] + upper[:-1]


def chunks(log):
    """The regions to draw, in groups of at most 3 by 3 along the way the drives went (then any left)."""
    order = []
    for at in log.ats:
        if at["region"] not in order:
            order.append(at["region"])
    for r in [p["region"] for p in log.parcels.values()] + [p["region"] for p in log.prims.values()]:
        if r not in order:
            order.append(r)
    order = [r for r in order if r in log.regions]
    groups, cur = [], []
    for r in order:
        trial = cur + [r]
        xs = [log.regions[x][0] for x in trial]
        ys = [log.regions[x][1] for x in trial]
        if cur and (max(xs) - min(xs) > 2 or max(ys) - min(ys) > 2):
            groups.append(cur)
            cur = [r]
        else:
            cur = trial
    if cur:
        groups.append(cur)
    return groups


def draw(log, group, path, scale, fetch):
    from PIL import Image, ImageDraw
    xs = [log.regions[r][0] for r in group]
    ys = [log.regions[r][1] for r in group]
    x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    S = 256
    W, H = (x1 - x0 + 1) * S, (y1 - y0 + 1) * S
    base = Image.new("RGB", (W, H), (20, 32, 60))
    names = {log.regions[r][:2]: r for r in log.regions}
    for gx in range(x0, x1 + 1):
        for gy in range(y0, y1 + 1):
            t = tile(gx, gy, fetch) if (gx, gy) in names else None
            if t:
                try:
                    base.paste(Image.open(t).convert("RGB").resize((S, S)), ((gx - x0) * S, (y1 - gy) * S))
                except Exception:
                    pass
    img = base.resize((W * scale, H * scale), Image.NEAREST).convert("RGBA")
    over = Image.new("RGBA", img.size, (0, 0, 0, 0))
    d = ImageDraw.Draw(over)

    def px(region, x, y):
        gx, gy, _ = log.regions[region]
        return (((gx - x0) * S + x) * scale, ((y1 - gy) * S + (S - y)) * scale)

    in_view = {r for r in log.regions if x0 <= log.regions[r][0] <= x1 and y0 <= log.regions[r][1] <= y1}
    # parcels by whose
    fills = {"the Lindens'": (255, 220, 0, 90), "hers": (40, 220, 40, 70), "a group's": (0, 190, 190, 60)}
    for p in log.parcels.values():
        if p["region"] not in in_view or not p["data"]:
            continue
        colour = fills.get(p["whose"])
        bits = p["data"]
        per = 64
        cells = [i for i in range(min(per * per, len(bits) * 8)) if bits[i >> 3] >> (i & 7) & 1]
        if colour:
            for i in cells:
                cx, cy = i % per * 4, i // per * 4
                a0, a1 = px(p["region"], cx, cy + 4), px(p["region"], cx + 4, cy)
                d.rectangle([a0, (a1[0] - 1, a1[1] - 1)], fill=colour)
        if cells and (colour or p["name"]):
            mx = sum(i % per for i in cells) / len(cells) * 4 + 2
            my = sum(i // per for i in cells) / len(cells) * 4 + 2
            d.text(px(p["region"], mx, my), p["name"][:28] or p["whose"], fill=(255, 255, 255, 255))
    # the overlay's parcel edges
    for r, o in log.overlays.items():
        if r not in in_view or not o["data"]:
            continue
        data = o["data"]
        per = int(math.isqrt(len(data)))
        for i, b in enumerate(data):
            cx, cy = i % per * 4, i // per * 4
            colour = KIND_COLOURS.get(KINDS[b & 7] if (b & 7) < len(KINDS) else "", (200, 200, 200)) + (200,)
            if b & 0x40:
                d.line([px(r, cx, cy), px(r, cx, cy + 4)], fill=colour, width=1)
            if b & 0x80:
                d.line([px(r, cx, cy), px(r, cx + 4, cy)], fill=colour, width=1)
    # the parts
    for p in log.prims.values():
        if p["region"] not in in_view:
            continue
        name = p["name"] or p["rootname"] or ""
        colour = (255, 140, 0, 255) if is_road(name) or is_road(p["rootname"]) else (255, 220, 0, 255) if p["whose"] == "the Lindens'" else (170, 170, 170, 200)
        poly = [px(p["region"], x, y) for x, y in footprint(p)]
        if len(poly) >= 3:
            d.polygon(poly, outline=colour, width=3 if p["why"] == "under her" else 1)
    # the cross-sections
    for ac in log.acrosses:
        if ac["region"] not in in_view or len(ac["samples"]) != 25:
            continue
        h = math.radians(ac["heading"])
        lx, ly = -math.cos(h), math.sin(h)   # left of a compass heading (0 north, clockwise)
        for i, (kind, _, _, _) in enumerate(ac["samples"]):
            k = 12 - i
            x, y = ac["x"] + lx * k, ac["y"] + ly * k
            c = {"part": (60, 120, 255, 255), "ground": (150, 90, 40, 255), "water": (0, 230, 230, 255)}.get(kind)
            if c:
                q = px(ac["region"], x, y)
                d.ellipse([q[0] - 2, q[1] - 2, q[0] + 2, q[1] + 2], fill=c)
    # the road model's middles ahead (green), its place for her where it had her on the road (a green dot)
    for m in log.models:
        if m["region"] not in in_view:
            continue
        pts = [px(m["region"], x, y) for x, y in m["middle"]]
        if len(pts) >= 2:
            d.line(pts, fill=(40, 230, 90, 200), width=1)
        if m["on"]:
            q = px(m["region"], m["x"], m["y"])
            d.ellipse([q[0] - 2, q[1] - 2, q[0] + 2, q[1] + 2], fill=(40, 230, 90, 255))
    # the seat's path
    prev = None
    for at in log.ats:
        if at["region"] not in in_view:
            prev = None
            continue
        q = px(at["region"], at["x"], at["y"])
        if prev is None:
            d.ellipse([q[0] - 6, q[1] - 6, q[0] + 6, q[1] + 6], outline=(255, 0, 255, 255), width=2)
        elif abs(prev[0] - q[0]) + abs(prev[1] - q[1]) < 120 * scale:
            d.line([prev, q], fill=(255, 0, 255, 255), width=2)
        prev = q
    for r in in_view:
        gx, gy, _ = log.regions[r]
        a0 = px(r, 0, S)
        d.rectangle([a0, (a0[0] + S * scale - 1, a0[1] + S * scale - 1)], outline=(255, 255, 0, 160))
        d.text((a0[0] + 4, a0[1] + 4), f"{r} ({gx},{gy})", fill=(255, 255, 0, 255))
    Image.alpha_composite(img, over).convert("RGB").save(path)


def find(args):
    paths = []
    for arg in args.logs:
        p = Path(arg)
        if p.is_file():
            paths.append(p)
            continue
        got = sorted(LOGS.glob(f"*{arg}*.txt"))
        if not got:
            sys.exit(f"no log named like {arg} in {LOGS}")
        paths += got
    if not paths:
        mine = sorted((g for g in LOGS.glob("*.txt") if re.match(r"^tester-\d{8}T", g.name)), key=lambda g: g.name[7:])
        if not mine:
            sys.exit(f"no logs of tester in {LOGS} (python tools/relay.py logs fetches them)")
        paths = mine[-1:]
    return paths


def main():
    ap = argparse.ArgumentParser(description="The road lines in Sojourn Access session logs, drawn over the map.")
    ap.add_argument("logs", nargs="*", help="paths, or parts of names in local/relay-logs")
    ap.add_argument("--out", help="where the pictures go (local/roadlog/<log name>/)")
    ap.add_argument("--scale", type=int, default=2, help="pixels a metre")
    ap.add_argument("--no-tiles", action="store_true", help="no map tiles")
    ap.add_argument("--lines", action="store_true", help="every road line too")
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    for path in find(a):
        log = Log(path)
        print("\n".join(report(log, a)))
        if not log.lines:
            continue
        out = Path(a.out) if a.out else OUT / path.stem
        out.mkdir(parents=True, exist_ok=True)
        pictures = []
        for i, group in enumerate(chunks(log), 1):
            p = out / f"road-{i:02d}.png"
            draw(log, group, p, a.scale, not a.no_tiles)
            pictures.append(f"{p} ({', '.join(group)})")
        missing = sorted({at["region"] for at in log.ats} - set(log.regions))
        if missing:
            print(f"   (no place on the grid logged for {', '.join(missing)}: not drawn)")
        print("pictures:\n   " + "\n   ".join(pictures) if pictures else "pictures: none (no region with its place)")


if __name__ == "__main__":
    sys.exit(main())
