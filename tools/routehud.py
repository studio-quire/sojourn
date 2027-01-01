"""The route recorder HUD (tools/routehud/: recorder.lsl, pages.lsl) on the local grid, against Sojourn Access's own
recording of the same drive (python tools/routehud.py ...).

  python tools/routehud.py test [drive] [mid]
        Sojourn Access's scripted test (tools/access.py, its login and its helpers) with these steps alone, both by
        default; ACCESS_NO_RENDER=1 unless set (nothing here needs the view). Some 5 minutes with the login.
          drive  the HUD's drive, against the app's own: the tester wears both HUDs, sits in the visitor's kart on
                 Atelier's east strip, and the app's //record and each HUD's Start (its menu, as Access shows it,
                 answered by the agent API) record one drive: east with a turn left and back, a stop of 4 s, on over
                 the border and 22 m into Atelier East, coasting to a stop. Each HUD's Stop and Get route; its pages
                 fetched from the web address it gives. Compared, the HUD's //drive line and the app's: each one's
                 points within 1.5 m of the other's line (at the border too), the speeds before the border (past it the
                 app's own line swings), the length and time, the stops as ,wN, the heights. The test copy's pages:
                 frames right (each page read in the region the last ended in meets it), and together held to the
                 app's line as the HUD's is. Then each HUD's text saved as a notecard and played by //route from a
                 fresh kart: the drive as its step, near the track, to its end; the pages as one drive
                 (DriveTrack.JoinMeeting), driven through where they meet.
          mid    standing up, taking it off, teleporting, each mid-recording: recording waits while she stands, the
                 time stood not a stop on the way; taken off and worn again, the route ends where it got to; a
                 teleport ends it too.
  python tools/routehud.py oar OWNER   the HUDs' OAR alone (local/routehud/routehud.oar), owned by that UUID

The HUDs: each a prim with both scripts, as an OAR owned by the tester, loaded into Atelier beside her by the grid's
console (load oar --merge), taken into her inventory (one at a time: together they'd be one item) and worn by the
agent API, touched by LLAgent requestTouch (SojournHud is there only with the renderer out of sight). Route recorder
is the scripts as they are but for DEBUG (they say what they did: samples, those passed over at a border, memory);
Route recorder test pages has PAGE lowered to 60 characters as well, so a drive of 70 m comes as several pages. Worn
on HUD Center 2 and HUD Bottom, taken off at the end (the next run's sweep clears her inventory).

On OpenSim a script's timer goes no faster than 0.5 s (YEngine's MinTimerInterval; Second Life's, a frame), so the
HUDs sample at 2 Hz here, not 4; and a script's heap is 1 MB, not Second Life's 64 KB, so what memory they report
is a guide only. Written by Claude Opus 5.5.
"""
import contextlib
import math
import os
import re
import sys
import tarfile
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HERE = ROOT / "tools" / "routehud"
OUT = ROOT / "local" / "routehud"
sys.path.insert(0, str(ROOT / "tools"))

MAIN, PAGED = "Route recorder", "Route recorder test pages"
TEST_PAGE = 60    # (the grid drive, some 70 m, comes as three pages: one ending in Atelier, one in Atelier East)
POINTS = {MAIN: "HUD Center 2", PAGED: "HUD Bottom"}
SPOTS = {MAIN: (66.0, 30.0, 26.5), PAGED: (67.5, 30.0, 26.5)}   # (in Atelier, beside where the tester logs in)
# (no commas: ACCESS_STEPS splits on them)
STEPS = {"drive": "the route recorder HUD's drive against the app's own",
         "mid": "the route recorder HUD when she stands up or takes it off or teleports"}
ATELIER = (256000.0, 256000.0)   # Atelier's corner, the grid's metres (its Location, 1000,1000)
DRIVE_WORD = re.compile(r"^(-?\d+(?:\.\d+)?),(-?\d+(?:\.\d+)?),(\d+(?:\.\d+)?)((?:,[a-z]\d*)*)$")   # DriveTrack.PointWord
A = None   # tools/access.py, imported by test() once the environment is set


# ---- the HUDs ---------------------------------------------------------------------------------------------------------

def sub(text, old, new):
    if old not in text:
        raise SystemExit(f"routehud: {old!r} isn't in the script any more; tools/routehud.py's copies need it")
    return text.replace(old, new, 1)


def scripts(paged):
    """The recorder's and the pages script's text for a test copy: DEBUG on, and PAGE lowered for the paged one."""
    rec = sub((HERE / "recorder.lsl").read_text(encoding="utf-8"), "integer DEBUG = FALSE;", "integer DEBUG = TRUE;")
    pag = sub((HERE / "pages.lsl").read_text(encoding="utf-8"), "integer DEBUG = FALSE;", "integer DEBUG = TRUE;")
    if paged:
        rec = sub(rec, "integer PAGE = 8000;", f"integer PAGE = {TEST_PAGE};")
    return rec, pag


def build_oar(owner):
    """Both HUDs in one OAR, owned (and made) by owner, fresh ids each time."""
    import audio
    import forest
    OUT.mkdir(parents=True, exist_ok=True)
    path = OUT / "routehud.oar"
    with tarfile.open(path, "w:gz") as tar:
        forest.add(tar, "archive.xml", forest.archive_xml())
        for n, name in enumerate((MAIN, PAGED)):
            pid = str(uuid.uuid4())
            te = forest.te_bytes("89556747-24cb-43ed-920b-47caed15465f", color=(0.95, 0.8, 0.2, 1))
            xml = forest.part(pid, 7101 + n, name, SPOTS[name], (0, 0, 0, 1), (0.05, 0.24, 0.12), te).replace(forest.OWNER, owner)
            items = []
            for script, text in zip(("Route recorder", "Route pages"), scripts(name == PAGED)):
                asset = str(uuid.uuid4())
                items.append(audio.task_item(str(uuid.uuid4()), asset, script, 10, pid, owner))
                forest.add(tar, f"assets/{asset}_script.lsl", text.encode("utf-8"))
            xml = xml.replace("<InventorySerial>0</InventorySerial>", f"<InventorySerial>{len(items)}</InventorySerial>")
            xml = xml.replace("</SceneObjectPart>", "<TaskInventory>" + "".join(items) + "</TaskInventory></SceneObjectPart>")
            forest.add(tar, f"objects/{name.replace(' ', '_')}__{pid}.xml", forest.group([xml]).encode())
    return path


class Hud:
    def __init__(self, name, item, obj):
        self.name, self.item, self.obj = name, item, obj
        self.chan = -1 - int(obj[-7:], 16)   # (recorder.lsl's hear(): its menu's channel, by its key)


def wear(run, names=(MAIN, PAGED)):
    """The HUDs worn: from her inventory where they are (a step before took them), else from their OAR loaded into
    Atelier beside her and taken. {name: Hud}, or None."""
    import grid
    objects = A.api("LLInventory", "getBasicFolderID", ft_name="object")["id"]
    have = A.inv_items(objects)
    if not all(n in have for n in names):
        tester = A.api("LLAgent", "getID")["id"]
        g = A.api("LLAgent", "getPosition")["global"]
        if math.dist(g[:2], (ATELIER[0] + SPOTS[MAIN][0], ATELIER[1] + SPOTS[MAIN][1])) > 30:
            m = A.mark()
            A.say_in_app(f"//tp {A.REGION}/64/36/24")
            A.wait(lambda: next((e for e in A.said_since(m) if re.match(r"(Arrived|Teleported)", e.get("text") or "")), None), 40, 0.3)
            time.sleep(2)
        path = build_oar(tester).resolve()
        said = grid.console(f'change region "{A.REGION}"', wait=4, answers=(f'load oar --merge "{path}"', "change region root"))
        found = {}

        def out():
            for o in A.api("TesselObjects", "nearby", dist=40, query="Route recorder").get("objects") or []:
                if o.get("name") in names:
                    found[o["name"]] = o["id"]
            return len(found) == len(names)

        if not run.check("(the HUDs out in Atelier, from their OAR)", A.wait(out, 30, 0.5), " | ".join(said[-3:])):
            return None
        # (one at a time: taken together they're one item, which can't be worn)
        for oid in found.values():
            A.api("TesselBuild", "take", 30, ids=[oid], folder_id=objects)
        have = A.wait(lambda: (lambda i: i if all(n in i for n in names) else None)(A.inv_items(objects)), 30, 0.5)
        if not run.check("(taken into her inventory)", have, ""):
            return None
    for n in names:
        try:
            A.api("TesselAgent", "attach", 30, item_id=have[n], point=POINTS[n])
        except A.ToolError as e:
            if "already worn" not in str(e):
                raise
    worn = A.wait(lambda: (lambda h: h if all(n in h for n in names) else None)(worn_ids(have)), 30, 0.5)
    if not run.check("(the HUDs worn)", worn, str(A.api("LLAgent", "getAttachedObjectsList").get("result"))):
        return None
    time.sleep(2)   # (their scripts' on_rez)
    return {n: Hud(n, have[n], worn[n]) for n in names}


def worn_ids(items):
    """{name: the worn object's id} of what's worn from these inventory items ({name: item})."""
    on = {o.get("item_id"): o.get("id") for o in A.api("LLAgent", "getAttachedObjectsList").get("result", [])}
    return {n: on[i] for n, i in items.items() if i in on}


def take_off(huds):
    for h in (huds or {}).values():
        try:
            A.api("TesselAgent", "detach", 30, item_id=h.item)
        except Exception as e:
            print(f"     (taking {h.name} off: {e})")


def notices():
    return A.api("LLNotifications", "listChannelNotifications", channel="Visible").get("notifications") or []


def from_hud(n, hud, name):
    return n.get("name") == name and (n.get("payload") or {}).get("object_id") == hud.obj


def menu(run, hud, button):
    """The HUD touched and BUTTON chosen on the menu it gives (a notice in Access, answered by the agent API); by its
    menu's channel where no menu came. How: "menu" or "channel"."""
    before = {n["id"] for n in notices()}
    try:
        A.api("LLAgent", "requestTouch", 20, obj_uuid=hud.obj)
    except A.ToolError as e:
        print(f"     NOTE: pressing {hud.name}: {e}")
    got = A.wait(lambda: next((n for n in notices() if n["id"] not in before and from_hud(n, hud, "ScriptDialog")), None), 10, 0.3)
    if got:
        A.api("LLNotifications", "respond", uuid=got["id"], response=button)
        return "menu"
    print(f"     NOTE: no menu from {hud.name} on a touch: {button} said on its channel")
    A.api("LLChatBar", "sendChat", message=button, channel=hud.chan)
    return "channel"


def said(m, words, secs=10):
    """What the app said since m with all these words (a HUD's llOwnerSay among it), or None."""
    return A.wait(lambda: next((e["text"] for e in A.said_since(m) if all(w in (e.get("text") or "") for w in words)), None), secs, 0.2)


def debug_lines(m):
    return [e["text"] for e in A.said_since(m) if "rr debug:" in (e.get("text") or "")]


def fetch(url):
    try:
        with urllib.request.urlopen(url, timeout=15) as r:
            return r.status, r.read().decode("utf-8")
    except urllib.error.HTTPError as e:
        return e.code, ""


def get_route(run, hud, what):
    """Get route on the HUD: its pages' text by the web address it offers, [(page text)], or None."""
    before = {n["id"] for n in notices()}
    m = A.mark()
    how = menu(run, hud, "Get route")
    offer = A.wait(lambda: next((n for n in notices() if n["id"] not in before and from_hud(n, hud, "LoadWebPage")), None), 20, 0.3)
    if not run.check(f"Get route offers the route's page ({what})", offer, " | ".join(e.get("text") or "" for e in A.said_since(m))[-300:]):
        return None
    url = (offer.get("payload") or {}).get("url") or ""
    A.api("LLNotifications", "respond", uuid=offer["id"], response="Cancel")
    base = url.split("?", 1)[0]
    pages = []
    for p in range(1, 60):
        status, text = fetch(f"{base}?p={p}")
        if status != 200:
            break
        pages.append(text)
    told = said(m, ["The route is", "pages"], 2) if len(pages) > 1 else None
    print(f"     ({what}: chosen by its {how}; {url}: {len(pages)} page{'s' if len(pages) != 1 else ''} of "
          f"{', '.join(str(len(t)) for t in pages)} characters{'; ' + told if told else ''})")
    for line in debug_lines(m):
        print(f"     ({what}: {line})")
    run.check(f"its page is there to fetch ({what})", pages and url.endswith("?p=1"), url)
    if len(pages) > 1:
        run.check(f"a route of {len(pages)} pages says so, with each page's address ({what})", told and f"is {len(pages)} pages" in told, told or "")
    return pages


# ---- a //drive line, read -----------------------------------------------------------------------------------------

def track(line, frame):
    """A //drive line's points in the grid's metres: [(x, y, v, wait, z)], z the last ,zN so far (None before one)."""
    pts, z = [], None
    for w in line.split(":", 1)[-1].split():
        m = DRIVE_WORD.match(w)
        if not m:
            continue
        wait = int(w_[1]) if (w_ := re.search(r",w(\d+)", m[4])) else 0
        if z_ := re.search(r",z(\d+)", m[4]):
            z = int(z_[1])
        pts.append((frame[0] + float(m[1]), frame[1] + float(m[2]), float(m[3]), wait, z))
    return pts


def drive_lines(text):
    return [l.strip() for l in text.splitlines() if l.strip().startswith("//drive ")]


def pages_track(pages, corner):
    """The pages' points in the grid's metres, each page read in the region the one before ended in (the first in the
    route's start region), as DriveTrack.JoinMeeting reads them; and where each page met the next: [(gap metres, frame)]."""
    pts, meets, frame = [], [], corner
    for i, text in enumerate(pages):
        lines = drive_lines(text)
        if len(lines) != 1:
            return None, [(float("inf"), frame)]
        p = track(lines[0], frame)
        if pts:
            meets.append((math.dist(pts[-1][:2], p[0][:2]), frame))
            p = p[1:]
        pts += p
        last = p[-1] if p else pts[-1]
        frame = (frame[0] + math.floor((last[0] - frame[0]) / 256) * 256, frame[1] + math.floor((last[1] - frame[1]) / 256) * 256)
    return pts, meets


def length(pts):
    return sum(math.dist(a[:2], b[:2]) for a, b in zip(pts, pts[1:]))


def secs(pts):
    return sum(math.dist(a[:2], b[:2]) / max(0.5, (a[2] + b[2]) / 2) + b[3] for a, b in zip(pts, pts[1:]))


def nearest(p, pts):
    """Where on the line through pts p is nearest: (distance, speed there, height there)."""
    best = (float("inf"), 0.0, None)
    for a, b in zip(pts, pts[1:]):
        dx, dy = b[0] - a[0], b[1] - a[1]
        l2 = dx * dx + dy * dy
        t = 0 if l2 < 1e-9 else max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / l2))
        d = math.hypot(p[0] - a[0] - dx * t, p[1] - a[1] - dy * t)
        if d < best[0]:
            best = (d, a[2] + (b[2] - a[2]) * t, a[4] if t < 0.5 else b[4])
    return best


def pct(xs, q):
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(len(xs) * q))] if xs else 0.0


def compare(run, a_name, a, b_name, b, corner, what):
    """Two recordings of one drive, a and b (track()'s points): how far each's points are from the other's line, the
    speeds where they are, the length and time, the stops, the heights, and the stretch over the border."""
    ab = [nearest(p, b) for p in a]
    ba = [nearest(p, a) for p in b]
    offs = [d for d, *_ in ab] + [d for d, *_ in ba]
    border = corner[0] + 256
    # (not within 3 m of a stop or an end, in either: each is where the vehicle came to stand, within 1.5 m, and a metre
    # along there is some m/s of slowing or setting off; the stops' and the time's checks have those stretches)
    still = [p for p in a + b if p[3] or p[2] == 0]
    moving = [(p, n) for p, n in zip(a, ab) if p[3] == 0 and p[2] > 0.5 and all(math.dist(p[:2], q[:2]) > 3 for q in still)]
    dv = [abs(p[2] - n[1]) for p, n in moving]
    before = [abs(p[2] - n[1]) for p, n in moving if p[0] < border - 5]
    after = [abs(p[2] - n[1]) for p, n in moving if p[0] >= border - 5]
    near_border = [d for p, (d, *_) in zip(a, ab) if abs(p[0] - border) < 15] + [d for p, (d, *_) in zip(b, ba) if abs(p[0] - border) < 15]
    la, lb, ta, tb = length(a), length(b), secs(a), secs(b)
    stops_a = [(p[0], p[1], p[3]) for p in a if p[3]]
    stops_b = [(p[0], p[1], p[3]) for p in b if p[3]]
    dz = [abs(p[4] - n[2]) for p, n in zip(a, ab) if p[4] is not None and n[2] is not None]
    print(f"     ({what}: {a_name} {len(a)} points, {la:.1f} m, {ta:.1f} s, stops {[(round(x - corner[0], 1), round(y - corner[1], 1), w) for x, y, w in stops_a]}; "
          f"{b_name} {len(b)} points, {lb:.1f} m, {tb:.1f} s, stops {[(round(x - corner[0], 1), round(y - corner[1], 1), w) for x, y, w in stops_b]})")
    print(f"     ({what}: points off the other's line at most {max(offs, default=0):.2f} m, nine in ten within {pct(offs, 0.9):.2f}; "
          f"at the border at most {max(near_border, default=0):.2f} m ({len(near_border)} points); speeds apart by {pct(dv, 0.5):.2f} m/s "
          f"at the middle, {pct(dv, 0.9):.2f} at nine in ten, {max(dv, default=0):.2f} at most (before the border {max(before, default=0):.2f}, "
          f"past it {max(after, default=0):.2f}); heights apart at most {max(dz, default=0)} m)")
    run.check(f"{what}: each one's points within 1.5 m of the other's line", offs and max(offs) <= 1.5, f"at most {max(offs, default=0):.2f} m")
    run.check(f"{what}: both run over the border, alike there", any(p[0] > border for p in a) and any(p[0] > border for p in b) and near_border
              and max(near_border) <= 1.5, f"{len(near_border)} points within 15 m of it, at most {max(near_border, default=0):.2f} m off")
    # (past the border only printed: there the app's own line swings by 3 m/s and more a few metres apart, and has the same
    # place twice at two speeds, as the viewer's news of the seat comes unevenly after a crossing: 8.5 then 12.8 m/s at one
    # place on a 10 m/s kart, 2026-12-31, where the HUD's said 10.2; before it, every point was within 0.9 m/s of the HUD's
    # line. The pace over the whole, past the border too, is the time's check below)
    run.check(f"{what}: speeds alike before the border (1.5 m/s apart at nine in ten of {a_name} points on the move there, 3 m from a stop)",
              before and pct(before, 0.9) <= 1.5, f"{pct(before, 0.9):.2f} m/s at {len(before)} points; over the whole, {pct(dv, 0.5):.2f} at the middle")
    run.check(f"{what}: as long (within 5 m) and as long a time (within 4 s)", abs(la - lb) <= 5 and abs(ta - tb) <= 4,
              f"{la:.1f} and {lb:.1f} m, {ta:.1f} and {tb:.1f} s")
    # (a stop as one or two: the app's kept the kart's stop as 2 s and then 7 s 1.5 m on, where it slid, and the HUD's as
    # 8 s, 2026-12-31: played, either waits there as long)
    ga, gb = stops_at(stops_a), stops_at(stops_b)
    paired = len(ga) == len(gb) and all(math.dist(s[:2], t[:2]) <= 3 and abs(s[2] - t[2]) <= 2 for s, t in zip(ga, gb))
    run.check(f"{what}: the same stops on the way (,wN within 3 m of each other as one: within 3 m and 2 s)", paired, f"{ga} and {gb}")
    run.check(f"{what}: the same heights (,zN: within a metre where each is)", dz and max(dz) <= 1, f"at most {max(dz, default=0)} m apart")


def stops_at(stops):
    """Stops (x, y, wait) within 3 m of the one before as one: the first's place, the waits added."""
    out = []
    for x, y, w in stops:
        if out and math.dist(out[-1][:2], (x, y)) <= 3:
            out[-1] = (out[-1][0], out[-1][1], out[-1][2] + w)
        else:
            out.append((x, y, w))
    return [(round(x, 1), round(y, 1), w) for x, y, w in out]


@contextlib.contextmanager
def seated_first():
    """access.py's replay_drive with its fresh kart sat on first: a HUD's route has no //sit (he records it seated on
    his vehicle, and she plays it seated on hers)."""
    fresh = A.fresh_kart
    A.fresh_kart = lambda run, y, gz, what: fresh(run, y, gz, what) and A.sit_kart(run)
    try:
        yield
    finally:
        A.fresh_kart = fresh


def card(name, text):
    notes = A.api("LLInventory", "getBasicFolderID", ft_name="notecard")["id"]
    return A.api("TesselInventory", "createNotecard", name=name, text=text, folder_id=notes).get("item_id")


# ---- the drive ----------------------------------------------------------------------------------------------------

def drive(run, corner):
    """Seated in the kart, walk mode: Up held east, a turn left and back right 6 m on, let go 14 m on and Space, standing
    4 s; Up again over the border and 22 m into Atelier East (flat to about 40 m in), let go, coasting to a stop. The
    seat's place once still (the grid's metres), or None."""
    gpos = lambda: A.api("SojournWalk", "status")["global"]   # (LLAgent's place goes by the region left, a while after a crossing)
    border = corner[0] + 256
    A.key("f3")
    A.wait_focus(lambda d: d["id"] == "walkPad", 5)
    x0 = gpos()[0]
    A.u("keydown focus | 38")
    try:
        if A.wait(lambda: gpos()[0] > x0 + 6 or None, 6, 0.05):
            A.u("keydown focus | 37")
            time.sleep(0.4)
            A.u("keyup focus | 37")
            time.sleep(0.4)
            A.u("keydown focus | 39")
            time.sleep(0.4)
            A.u("keyup focus | 39")
        on = A.wait(lambda: gpos()[0] > x0 + 14 or None, 8, 0.05)
    finally:
        A.u("keyup focus | 38")
    A.key("space")
    stood = A.kart_still(10)
    time.sleep(4)
    A.u("keydown focus | 38")
    try:
        crossed = A.wait(lambda: gpos()[0] > border + 22 or None, 20, 0.05)
    finally:
        A.u("keyup focus | 38")
    end = A.kart_still(15)
    if not end:
        A.key("space")
        end = A.kart_still(10)
    A.key("esc")
    A.wait_focus(lambda d: d["id"] == "chatInput", 5)
    at = end or gpos()
    ok = run.check("(the kart driven east with a turn, stopped 4 s, on over the border into Atelier East and come to a stop)",
                   on and stood and crossed and end, f"on {bool(on)}, stood {bool(stood)}, crossed {bool(crossed)}; at "
                   f"{at[0] - corner[0]:.0f},{at[1] - corner[1]:.0f} in Atelier's metres, still: {bool(end)}")
    return end if ok else None


def hud_drive(run):
    """The HUD's drive against the app's own (the module's docstring: test, drive)."""
    huds = wear(run)
    if not huds:
        return
    names, made = [], []
    try:
        at = A.border_kart(run, visitor_x=110, row=-3, kart=A.DRIVE_KART)
        if not at:
            return
        y = at[0]
        p0 = A.api("LLAgent", "getPosition")
        corner = (p0["global"][0] - p0["region"][0], p0["global"][1] - p0["region"][1])
        gz = A.api("TesselAgent", "ground", points=[[222, y]])["heights"][0] or 22.0

        m = A.mark()
        A.say_in_app("//record")
        if not run.expect("(the app recording, seated in the kart)", ["Recording a route"], m, 5):
            return
        for h in huds.values():
            m = A.mark()
            how = menu(run, h, "Start")
            run.check(f"touched, {h.name} gives its menu, as Access shows one", how == "menu", how)
            run.check(f"Start: {h.name} says it's recording", said(m, ["Recording a drive from here"]), "")
        end = drive(run, corner)
        if not end:
            return
        for h in huds.values():
            m = A.mark()
            menu(run, h, "Stop")
            got = said(m, ["Recorded", "Get route"])
            run.check(f"Stop: {h.name} says what it recorded", got, got or "")
            for line in debug_lines(m):
                print(f"     ({h.name}: {line})")
        m = A.mark()
        A.say_in_app("//stand")
        run.expect("(standing)", ["Standing"], m, 5)
        time.sleep(2)
        name = f"Drive {uuid.uuid4().hex[:6]}"
        m = A.mark()
        A.say_in_app(f"//record save {name}")
        if not run.expect("(the app's recording saved)", [f"Saved {name}"], m, 20):
            return
        names.append(name)
        app_lines = drive_lines(A.route_card(name))
        if not run.check("(the app's notecard has one //drive line)", len(app_lines) == 1, str(len(app_lines))):
            return
        app = track(app_lines[0], corner)

        main = get_route(run, huds[MAIN], MAIN)
        paged = get_route(run, huds[PAGED], PAGED)
        if not main:
            return
        lines = [l.strip() for l in main[0].splitlines() if l.strip()]
        print(f"     (the app's: {app_lines[0][:600]})")
        print(f"     (the HUD's: {' | '.join(l[:600] for l in lines)})")
        run.check("the HUD's page: the route's start, then one //drive line, as the app writes them",
                  len(main) == 1 and len(lines) == 2 and re.match(rf"Starts in {A.REGION}, at \d+, \d+, \d+\.$", lines[0]) and lines[1].startswith("//drive "),
                  " | ".join(l[:80] for l in lines))
        hud = track(lines[-1], corner)
        compare(run, "the app's", app, "the HUD's", hud, corner, "the HUD's line and the app's")
        words = lambda l: l.split(":", 1)[0]
        print(f"     (their words: {words(app_lines[0])!r} and {words(lines[-1])!r})")

        if paged:
            ok = len(paged) > 1 and drive_lines(paged[0]) and paged[0].startswith("Starts in ") and all(
                len([l for l in t.splitlines() if l.strip()]) == 1 and t.startswith("//drive ") for t in paged[1:])
            run.check(f"the test copy's route came as several pages, each a //drive line (page 1 with the start)", ok,
                      " || ".join(t.strip()[:100] for t in paged))
            pts, meets = pages_track(paged, corner)
            frames = sorted({f for _, f in meets})
            print(f"     (its pages meet {len(meets)} times, apart by at most {max((g for g, _ in meets), default=0):.2f} m, read in "
                  f"{', '.join(f'{(f[0] - corner[0]) // 256:.0f},{(f[1] - corner[1]) // 256:.0f}' for f in frames)} (regions from Atelier))")
            run.check("each page read in the region the one before ended in begins where it ended", pts and meets and max(g for g, _ in meets) <= 0.2,
                      str([round(g, 2) for g, _ in meets]))
            run.check("... a page of them read in Atelier East's frame, past the border", any(f[0] == corner[0] + 256 for _, f in meets),
                      str(frames))
            if pts:
                compare(run, "the app's", app, "its pages'", pts, corner, "the test copy's pages together and the app's line")

        # played: the HUD's text as a notecard, from a fresh kart
        hud_name = f"HUD route {uuid.uuid4().hex[:6]}"
        made.append(hud_name)
        if run.check("(the HUD's page saved as a notecard)", card(hud_name, main[0]), hud_name):
            A.clear_kart(A.DRIVE_KART)   # (the recording's, in Atelier East: the visitor's derez doesn't reach it there)
            with seated_first():
                A.replay_drive(run, hud_name, hud, end, y, gz, "the HUD's route")
        if paged and len(paged) > 1:
            pages_name = f"HUD pages {uuid.uuid4().hex[:6]}"
            made.append(pages_name)
            if run.check("(the test copy's pages pasted into one notecard)", card(pages_name, "".join(paged)), pages_name):
                A.clear_kart(A.DRIVE_KART)   # (the last replay's, where this one ends: driven into, it stuck 4 m short)
                log0 = A.latest_app_log()
                drives0, ends0 = log0.count("convoy: driving the route"), log0.count("route: the drive's end reached")
                m = A.mark()
                with seated_first():
                    A.replay_drive(run, pages_name, pts, end, y, gz, "the test copy's pages")
                log = A.latest_app_log()
                drives, ends = log.count("convoy: driving the route") - drives0, log.count("route: the drive's end reached") - ends0
                playing = next((e["text"] for e in A.said_since(m) if (e.get("text") or "").startswith(f"Playing {pages_name}")), "")
                run.check(f"its {len(paged)} pages played as one drive, driven through where they meet", drives == 1 and ends == 1,
                          f"{drives} drives begun, {ends} ends reached; {playing}")
    finally:
        A.back_to_chat()
        A.say_in_app("//record discard")
        A.say_in_app("//stand")
        time.sleep(1.5)
        take_off(huds)
        A.clear_kart(A.DRIVE_KART)
        for n in names:
            A.delete_by_search(run, n)


# ---- mid-recording ------------------------------------------------------------------------------------------------

def nudge():
    """Up held 1.5 s in walk mode and the kart left to coast to a stop; the time it came still."""
    A.key("f3")
    A.wait_focus(lambda d: d["id"] == "walkPad", 5)
    A.u("keydown focus | 38")
    time.sleep(1.5)
    A.u("keyup focus | 38")
    still = A.kart_still(15)
    A.key("esc")
    A.wait_focus(lambda d: d["id"] == "chatInput", 5)
    return time.time() if still else None


def hud_mid(run):
    """Mid-recording: standing up and sitting again, taking it off, teleporting (the module's docstring: test, mid)."""
    huds = wear(run, (MAIN,))
    if not huds:
        return
    h = huds[MAIN]
    try:
        at = A.border_kart(run, visitor_x=110, row=-3, kart=A.DRIVE_KART)
        if not at:
            return
        y = at[0]
        p0 = A.api("LLAgent", "getPosition")
        corner = (p0["global"][0] - p0["region"][0], p0["global"][1] - p0["region"][1])
        gz = A.api("TesselAgent", "ground", points=[[222, y]])["heights"][0] or 22.0

        # standing up and sitting again: recording waits, the time stood left out of the stop there
        m = A.mark()
        menu(run, h, "Start")
        said(m, ["Recording a drive from here"])
        still = nudge()
        time.sleep(1)
        m = A.mark()
        A.say_in_app("//stand")
        stood_at = time.time()
        run.check("stood up mid-recording: after a moment, the HUD says it waits till you sit again",
                  said(m, ["recording waits till you sit again"], 8), " | ".join(e.get("text") or "" for e in A.said_since(m))[-300:])
        time.sleep(6)
        m = A.mark()
        sat = A.sit_kart(run) and time.time()
        run.check("sat again: it says it's recording again", said(m, ["Recording again"], 8), " | ".join(e.get("text") or "" for e in A.said_since(m))[-300:])
        time.sleep(1)
        went = time.time()
        nudge()
        m = A.mark()
        menu(run, h, "Stop")
        run.check("(stopped)", said(m, ["Recorded"]), "")
        for line in debug_lines(m):
            print(f"     ({line})")
        pages = get_route(run, h, "stood up and sat again")
        line = drive_lines(pages[0])[0] if pages and drive_lines(pages[0]) else ""
        pts = track(line, corner)
        waits = [p[3] for p in pts if p[3]]
        stopped = (went - still) if still and sat else 0
        stood = (sat - stood_at) if sat else 0
        print(f"     (its line: {line[:300]}; the kart stood {stopped:.0f} s, she {stood:.0f} s of it standing)")
        # (its wait: the kart still before she stood and after she sat, some 8 s; with the time stood, 10 s more)
        run.check("one drive, and its stop there leaves out the time stood", len(pts) >= 3 and len(waits) == 1
                  and 2 <= waits[0] <= stopped - stood + 8, f"waits {waits}")

        # taken off and worn again
        if not A.fresh_kart(run, y, gz, "for taking it off") or not A.sit_kart(run):
            return
        m = A.mark()
        menu(run, h, "Start")
        said(m, ["Recording a drive from here"])
        nudge()
        A.api("TesselAgent", "detach", 30, item_id=h.item)
        time.sleep(3)
        m = A.mark()
        A.api("TesselAgent", "attach", 30, item_id=h.item, point=POINTS[MAIN])
        got = said(m, ["Recording stopped when you took me off", "Recorded"], 20)
        run.check("taken off mid-recording and worn again: the route ends where it got to, said", got, got or " | ".join(
            e.get("text") or "" for e in A.said_since(m))[-300:])
        worn = A.wait(lambda: worn_ids({MAIN: h.item}).get(MAIN), 20, 0.5)
        if worn:
            h = huds[MAIN] = Hud(MAIN, h.item, worn)
            pages = get_route(run, h, "taken off")
            run.check("... and its route is there", pages and len(track(drive_lines(pages[0])[0], corner)) >= 2 if pages and drive_lines(pages[0]) else False, "")

        # teleported
        m = A.mark()
        menu(run, h, "Start")
        said(m, ["Recording a drive from here"])
        nudge()
        m = A.mark()
        A.say_in_app(f"//tp {A.REGION}/200/{y - 20}/{gz + 2:.0f}")
        got = said(m, ["You teleported, so the route ends where you left", "Recorded"], 40)
        run.check("teleported mid-recording: the route ends where she left, said", got, got or " | ".join(
            e.get("text") or "" for e in A.said_since(m))[-300:])
        pages = get_route(run, h, "teleported")
        run.check("... and its route is there", pages and drive_lines(pages[0]), "")
    finally:
        A.back_to_chat()
        A.say_in_app("//stand")
        time.sleep(1.5)
        take_off(huds)
        A.clear_kart(A.DRIVE_KART)


# ---- the command line ---------------------------------------------------------------------------------------------

def test(which):
    global A
    os.environ.setdefault("ACCESS_NO_RENDER", "1")
    which = which or list(STEPS)
    os.environ["ACCESS_STEPS"] = ",".join(f"={STEPS[w]}" for w in which)
    import access
    A = access
    steps = {"drive": hud_drive, "mid": hud_mid}
    A.step_list = lambda run, nonce, tester_id, procs: [(STEPS[w], (lambda f=steps[w]: f(run))) for w in which]
    return A.test()


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "test"
    if cmd == "test" and all(w in STEPS for w in sys.argv[2:]):
        sys.exit(test(sys.argv[2:]))
    if cmd == "oar" and len(sys.argv) == 3:
        print(build_oar(sys.argv[2]))
        sys.exit(0)
    sys.exit(__doc__)
