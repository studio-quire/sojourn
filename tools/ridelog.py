"""Rides in Sojourn Access session logs: each time the person sat on something that moved, read out of the log.

  python tools/ridelog.py                        the newest log of the tester named "tester" in local/relay-logs
  python tools/ridelog.py LOG...                 these logs: a path, or part of a name in local/relay-logs (a date: 20270314)
  python tools/ridelog.py --newest 3 --tester tester-friend     a tester's newest three (--tester is the token's name)
  python tools/ridelog.py LOG --ride 2           one ride only
  python tools/ridelog.py LOG --ride 2 --timeline            that ride's lines that matter, in order, trimmed
  python tools/ridelog.py LOG --timeline 12:38-12:42         the same for a time window (HH:MM or HH:MM:SS)
  python tools/ridelog.py LOG --switches all --crossings all every switch met and every crossing, not only the notable

For a session reading a tester's log (docs/access.md > The builders' line): what used to be a dozen greps a ride. A log
is the text the app sends by Help > Send a log, fetched by `relay.py logs`. For each ride it says:

  what and when     the seat, from when to when, how it ended, the regions in order
  driven            the seated keys walk mode sent, commands typed (builds that log them), a command said aloud in nearby
                    chat instead (a line of hers starting with a slash), driving after someone, a recorded route played,
                    the app steering along the road (how far, how near its lane, her paces, each junction, pick and stop)
  crossings         how many; the clean ones as medians and worst (the region's reply, the seat first sent, the thread
                    pool's and our own threads' waits, hard faults); each one that wasn't clean with all its numbers and
                    what the app said of it. Not clean: a script let go of or took keys in the crossing, no reply or a
                    reply over 300 ms and three times the ride's median, the pool waiting 100 ms or more, or the app
                    saying the script started over or let go of the keys. (The view's loading and the collision model
                    wait on threads of their own, which a crossing doesn't: their waits are given, not counted.)
  the vehicle said  its own lines in chat: speeds counted; each stop, flip or lost track with the region, how long after
                    which crossing, the pace before, the log's nearest position, a switch within 20 s, her own key or
                    command just before, what the app said, and when it ran again
  switches          each rail switch met: said how far out and from which region, each W, each throw (how far, across a
                    border or not, how long the stand took, what it became), refusals, and the line taken once past.
                    FLAG marks one where a throw was tried and none happened before she passed, one whose answer came
                    after she'd passed, and one passed on the OTHER line than said. Those she did nothing at are counted
  the PC            the memory lines (the app's committed and in RAM, the PC's free memory at its lowest), the window's
                    thread's holds (tools/windowholds.py groups those by where), keys handled late
  also              warnings, and things the app said or logged that read like trouble and aren't in the lists above

What a log doesn't have is said, not guessed: older builds write fewer of these lines. Times are the log's own (the
tester's clock). A position is the nearest the log wrote within 6 s, so tens of metres out at a train's pace. Other
people's chat and IMs are never printed; her own lines only when they start with a slash.

Written by Claude Opus 5.5.
"""
import argparse
import bisect
import re
import statistics
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "local" / "relay-logs"

STAMP = re.compile(r"^(\d\d):(\d\d):(\d\d) (.*)$")
CUT = re.compile(r"^\.\.\. (\d+) lines left out here to fit \.\.\.$")
LOGGED = re.compile(r"^(trce|dbug|info|warn|fail|crit): ([\w.]+)\[\d+\] (.*)$")
READ = re.compile(r"^read out \((\w+)[^)]*\)(?:, (\w+))?: (.*)$")
OBJECT = re.compile(r"^object (.*?), (nearby|IM)(?: \(emote\))?: (.*)$")
MINE = re.compile(r"^me, (nearby|IM to [^:]*?)(?: \(emote\))?: (.*)$")

# which build's logs first had a line (seen in the testers' logs), for "this log doesn't have it"
FIRST_SEEN = {"crossing timings": "first seen on 0.1.0.1286", "memory lines": "first seen on 0.1.0.1352",
              "seated keys": "first seen on 0.1.0.1352", "typed commands": "from the build after 0.1.0.1383",
              "the track's lines": "first seen on 0.1.0.903"}

PART = r"(.+?) \(local (\d+), (.*?) (gone|-?\d+, -?\d+, -?\d+)\)"
TAIL = r"( \[.*\])?$"
SW = {
    "came": re.compile(rf"^{PART} came into the way ahead, (-?\d+) m along(?: the track)?, (-?\d+) m aside, at (\d+) m/s"),
    "notsaid": re.compile(rf"^{PART} not said: (.*)$"),
    "said": re.compile(rf'^said "(.*)" of {PART}{TAIL}'),
    "asked": re.compile(rf'^asked: "(.*)" of {PART}{TAIL}'),
    "notthrown": re.compile(rf'^not thrown: {PART}, the last one said, just passed; said "(.*)" of {PART}{TAIL}'),
    "changed": re.compile(rf"^{PART} changed by itself: (.*?) to (.*?), its rails (.*?) to (.*?){TAIL}"),
    "throwing": re.compile(rf"^throwing {PART}( to \w+)?(, across the border)?: was (.*?); touching .*?guide rails within 60 m: (\d+){TAIL}"),
}
AFTER = re.compile(r'^after (\d+) ms: (\S+)(?: \("(.*?)"\))?; guide rails (changed|unchanged)')
GUIDES_LATER = re.compile(r"^guide rails (changed|still unchanged) ([\d.]+) s after")
# (from 0.1.0.1410: a stand changed, by itself or thrown, and its rails hadn't followed in the looks after)
RAILS_SAME = re.compile(r"^its rails (not read again.*?|read \d+ times? more, the same) in the (\d+) s after the stand changed")
PASSED = re.compile(r"^passed the (facing|trailing) switch at (-?[\d.]+),(-?[\d.]+) said (\w+), other (\w+): now (.*?) "
                    r"\((-?[\d.]+) m from this line, (-?[\d.]+) from the other\) at (\d+) m/s, at (.*?) (-?[\d.]+),(-?[\d.]+)$")
TRACK = re.compile(r"^track from (.*?) ?(-?[\d.]+), (-?[\d.]+), (-?[\d.]+) heading (\d+) at (\d+) m/s")
NO_TRACK = re.compile(r"^no track: no rail under the seat at (.*?) ?(-?[\d.]+), (-?[\d.]+), (-?[\d.]+) heading")
BRACKET = re.compile(r"\[(?:(facing|trailing) (\w+), other (\w+)|on the track), (-?\d+) m along at the last look")

# what the app answers a W or a throw with when there's no switch line for it in the log
SWITCH_SAID = [
    (re.compile(r"^That switch is across the border, (.*): throw it once you're in its region\.$"), "throw", "refused: across the border, {0}"),
    (re.compile(r"^No switch ahead to throw: the nearest is (.*)\.$"), "throw", "refused: none ahead, the nearest {0}"),
    (re.compile(r"^No switch within (.*) to throw\.$"), "throw", "refused: no switch within {0}"),
    (re.compile(r"^Still throwing the switch"), "throw", "pressed again while a throw waited"),
    (re.compile(r"^Still reading a switch"), "throw", "refused: still reading a switch"),
    (re.compile(r"^The switch isn't here any more"), "throw", "refused: the switch isn't here any more"),
    (re.compile(r"^That switch has no switch stand"), "throw", "refused: no stand to throw it by"),
    (re.compile(r"^Couldn't throw the switch: (.*)$"), "throw", "failed: {0}"),
    (re.compile(r"^The switch is already (.*)\.$"), "noop", "already {0}, nothing thrown"),
    (re.compile(r"^No switch within ([^.]*)\.$"), "none", "W: no switch within {0}"),
]

# a vehicle's own words worth a line each (generic words of train and car scripts; its speeds are only counted)
SPEED_SAID = re.compile(r"^(?:Running|Moving|Speed)\b.*?(\d+(?:\.\d+)?) ?m/s", re.I)
LOST = re.compile(r"derail|lost track|end of the track|no further track|no guide|track guide|off the rails", re.I)
STOPPED = re.compile(r"\bstopp|\bidl|\bflipp|\bcrash|\bcollision|\bstuck\b|\berror\b|\bstall", re.I)

APP_AT_CROSSING = re.compile(r"script started over|let go of your keys|has your keys again|took the keys afresh", re.I)
APP_AT_STOP = re.compile(r"^Track ends|^Stopped\.|script started over|let go of your keys|^Not moving|^Stuck", re.I)
TROUBLE_SAID = re.compile(r"\b(couldn't|can't|cannot|didn't|failed|refused|not allowed|no longer|timed out|went wrong|try again|"
                          r"no reply|stuck|not moving|blocked|isn't here|not thrown|No command|error|lost)\b", re.I)
TROUBLE_LOGGED = re.compile(r"\b(failed|couldn't|could not|timed out|exception|gave up|after \d+ tries|didn't|refused|lost|not in its group)\b", re.I)


def hms(t):
    t = int(t) % 86400
    return f"{t // 3600:02d}:{t % 3600 // 60:02d}:{t % 60:02d}"


def span(secs):
    secs = int(round(secs))
    return f"{secs} s" if secs < 90 else f"{secs // 60} min {secs % 60} s" if secs < 5400 else f"{secs // 3600} h {secs % 3600 // 60} min"


def num(text):
    return int(text.replace(",", ""))


def med(values):
    return statistics.median(values) if values else None


def spread(values, unit="ms", sign=False):
    """median (least to most), or "none" for no values."""
    if not values:
        return "none"
    f = "{:+.0f}" if sign else "{:.0f}"
    return f"median {f.format(med(values))} {unit} ({f.format(min(values))} to {f.format(max(values))})"


def many(n, word):
    return f"{n} {word}" if n == 1 else f"{n} {word}s"


def cut(text, width):
    text = " ".join(text.split())
    return text if len(text) <= width else text[:width - 1].rstrip() + "…"


class Ev:
    __slots__ = ("t", "n", "kind", "lvl", "cat", "sub", "text")

    def __init__(self, t, n, kind, text, lvl=None, cat=None, sub=None):
        self.t, self.n, self.kind, self.text, self.lvl, self.cat, self.sub = t, n, kind, text, lvl, cat, sub


class Seat:
    def __init__(self, name, ev, said=True):
        self.name, self.t0, self.n0, self.said = name, ev.t, ev.n, said
        self.t1 = self.n1 = None
        self.ended = "the log ends"
        self.prims = None
        self.crossings = []
        self.region0 = None


class Crossing:
    def __init__(self, ev, into, seat, came_from):
        self.t, self.n, self.into, self.seat, self.came_from = ev.t, ev.n, into, seat, came_from
        self.timed = None       # the timings line's numbers
        self.timed_n = None
        self.app = []           # what the app said of it
        self.why = []


class Log:
    """One session log, read once: its events, where she was, her seats, crossings, positions and paces."""

    def __init__(self, path):
        self.path = path
        self.head = {}
        self.events = []
        self.regions = []      # (t, name) each time the region changed
        self.seats = []
        self.crossings = []
        self.on_foot = 0
        self.positions = []    # (t, region, x, y)
        self.paces = []        # (t, m/s)
        self.memory = []       # (t, dict)
        self.holds = []        # (t, seconds, free GB or None, hard faults or None)
        self.late_keys = []    # (t, key, seconds)
        self.stops = []        # (t, seconds, what held it): the whole app standing still
        self.has = Counter()
        self.cut = None        # (t, lines) where the relay's limit left lines out
        self._read()
        self._follow()

    def _read(self):
        lines = self.path.read_text(encoding="utf-8", errors="replace").splitlines()
        body = 0
        note = []
        for i, line in enumerate(lines[:60]):
            if line.startswith("Sojourn Access session log"):
                body = i + 1
                break
            if m := re.match(r"^(From|App|Session|Lines): (.*)$", line):
                self.head[m[1]] = m[2].strip()
            elif line.startswith("Note:"):
                note.append(line[5:].strip())
            elif note and line.strip():
                note.append(line.strip())
        self.head["Note"] = " ".join(x for x in note if x and x != "(none)")
        day, last = 0, None
        for n, line in enumerate(lines[body:], body + 1):
            m = STAMP.match(line)
            if not m:
                # (a log too long for the relay has lines left out, said on a line of its own: a ride open across it
                # ends there, as what's between isn't known)
                if last is not None and (g := CUT.match(line)):
                    self.cut = (day + last, int(g[1]))
                    self.events.append(Ev(day + last, n, "cut", line))
                continue
            clock = int(m[1]) * 3600 + int(m[2]) * 60 + int(m[3])
            if last is not None and clock < last - 43200:
                day += 86400
            last = clock
            t, rest = day + clock, m[4]
            if g := LOGGED.match(rest):
                self.events.append(Ev(t, n, "log", g[3], lvl=g[1], cat=g[2]))
            elif g := READ.match(rest):
                self.events.append(Ev(t, n, "read", g[3], cat=g[1], sub=g[2]))
            elif g := OBJECT.match(rest):
                self.events.append(Ev(t, n, "obj", g[3], cat=g[1], sub=g[2]))
            elif g := MINE.match(rest):
                self.events.append(Ev(t, n, "me", g[2], sub=g[1]))
            else:
                self.events.append(Ev(t, n, "other", ""))

    def region_at(self, t):
        i = bisect.bisect_right(self.regions, t, key=lambda r: r[0]) - 1
        return self.regions[i][1] if i >= 0 else None

    def pace_at(self, t, within=30, before=0):
        """The pace up to `before` seconds before t: the fastest the log had in the 6 s to then (a seat's speed reads 0
        now and then while it runs), else the last one within `within` seconds."""
        i = bisect.bisect_right(self.paces, (t - before, 1e9)) - 1
        if i < 0 or t - self.paces[i][0] > within:
            return None
        j = bisect.bisect_left(self.paces, (t - before - 6, -1.0))
        return max(p for _, p in self.paces[j:i + 1]) if j <= i else self.paces[i][1]

    def position_near(self, t, within=6):
        i = bisect.bisect_left(self.positions, (t,))
        best = None
        for j in (i - 1, i):
            if 0 <= j < len(self.positions) and abs(self.positions[j][0] - t) <= within:
                if best is None or abs(self.positions[j][0] - t) < abs(best[0] - t):
                    best = self.positions[j]
        return best

    def _follow(self):
        seat = None
        open_crossing = None

        def close(ev, why):
            nonlocal seat
            if seat is not None:
                seat.t1, seat.n1, seat.ended = ev.t, ev.n, why
                seat = None

        def sit(name, ev, said=True):
            nonlocal seat
            seat = Seat(name, ev, said)
            seat.region0 = self.region_at(ev.t)
            self.seats.append(seat)

        for ev in self.events:
            x = ev.text
            if ev.kind == "cut":
                close(ev, "the log's lines left out to fit")
                continue
            if ev.kind == "read" and ev.cat == "answer":
                # ("Sitting on X. Region ..." answers where she is: it opens a seat only when the log has none open)
                if m := re.match(r"^Sitting on (.+?)\.( Region .*)?$", x):
                    if seat is None:
                        sit(m[1], ev, said=not m[2])
                    elif seat.name != m[1] and not m[2]:
                        close(ev, f"sat on {m[1]}")
                        sit(m[1], ev)
                elif x == "Standing." and seat:
                    close(ev, "she stood up")
                elif (m := re.match(r"^You're off (.+?)(, while it was moving)?\.$", x)) and seat:
                    close(ev, "off it" + (" while it was moving" if m[2] else "") + " (not by her Stand)")
                elif m := re.match(r"^(\d+(?:\.\d+)?) metres a second\.$", x):
                    self.paces.append((ev.t, float(m[1])))
                continue
            if ev.kind == "obj":
                if seat and ev.cat == seat.name and (m := SPEED_SAID.match(x)):
                    self.paces.append((ev.t, float(m[1])))
                continue
            if ev.kind != "log":
                continue
            if m := re.match(r"^now in (.*)$", x):
                came_from = self.region_at(ev.t)
                name = m[1].strip()
                self.regions.append((ev.t, name))
                open_crossing = None
                if seat:
                    open_crossing = Crossing(ev, name, seat, came_from)
                    seat.crossings.append(open_crossing)
                    self.crossings.append(open_crossing)
                continue
            if m := re.match(r"^crossing into (.*?)(, timed from its CrossedRegion reaching us: |: )(.*)$", x):
                name = m[1]
                if self.regions and not self.regions[-1][1] and ev.t - self.regions[-1][0] < 30:
                    self.regions[-1] = (self.regions[-1][0], name)
                c = open_crossing if open_crossing and open_crossing.into in ("", name) else None
                if c is None and seat:
                    c = next((k for k in reversed(seat.crossings[-3:]) if k.into == name and k.timed is None), None)
                if c is not None:
                    c.into = name
                if m[2].startswith(", timed"):
                    self.has["crossing timings"] += 1
                    if c is not None and c.timed is None:
                        c.timed, c.timed_n = timings(m[3]), ev.n
                    elif c is None:
                        self.on_foot += 1
                continue
            # ("stood up from X: ..." comes only where the seat's animations were stopped; "sitting: stood up from X" every
            # time, a route's own "Standing up to walk" and a teleporter standing her up among them)
            if m := re.match(r"^(?:sitting: )?stood up from (.+?)(?::|$)", x):
                if seat:
                    close(ev, "she stood up")
                continue
            if m := re.match(r"^teleport \((.*?)\): arrived", x):
                if seat:
                    close(ev, f"a teleport ({m[1]})")
                continue
            if m := re.search(r"the (\d+)-prim seat I'm on", x):
                if seat is None:
                    sit("a seat the log doesn't name", ev, said=False)
                seat.prims = int(m[1])
                continue
            if m := re.match(r"^seated key: (\S+) on (.+)$", x):
                self.has["seated keys"] += 1
                if seat is None:
                    sit(m[2], ev, said=False)
                continue
            if x.startswith("typed: "):
                self.has["typed commands"] += 1
                continue
            if x.startswith("switch: "):
                s = x[8:]
                if m := TRACK.match(s):
                    self.has["the track's lines"] += 1
                    self.positions.append((ev.t, m[1] or self.region_at(ev.t) or "?", float(m[2]), float(m[3])))
                    self.paces.append((ev.t, float(m[6])))
                elif m := NO_TRACK.match(s):
                    self.positions.append((ev.t, m[1] or self.region_at(ev.t) or "?", float(m[2]), float(m[3])))
                elif m := PASSED.match(s):
                    self.positions.append((ev.t, m[10], float(m[11]), float(m[12])))
                    self.paces.append((ev.t, float(m[9])))
                continue
            if x.startswith("convoy: "):
                self.has["convoy"] += 1
                # (builds before "app: stood still": the drive's own thread lets go at 0.3 s, 1.5 at most, so one this late was
                # held with the rest)
                if (m := re.match(r"^convoy: no decision for (\d+) ms \(the window's thread held up\)", x)) and int(m[1]) >= 2000:
                    self.stops.append((ev.t, int(m[1]) / 1000, "the drive's own thread was as late; this build doesn't log what held it"))
                if m := re.search(r"\bat (\d+(?:\.\d+)?) m/s.*?, in (.*?) (-?\d+),(-?\d+)", x):
                    self.positions.append((ev.t, m[2], float(m[3]), float(m[4])))
                    self.paces.append((ev.t, float(m[1])))
                continue
            if x.startswith("memory: this app"):
                self.has["memory lines"] += 1
                d = {}
                for key, rx in (("committed", r"this app ([\d.]+) GB committed"), ("ram", r"\), ([\d.]+) GB in RAM"),
                                ("faults", r"([\d,]+) hard faults? \(pages read back from disk\) in the last"),
                                ("free", r"the PC ([\d.]+) GB free of"), ("of", r"GB free of ([\d.]+)"),
                                ("pc_committed", r"([\d.]+) GB committed of [\d.]+"), ("pc_limit", r"GB committed of ([\d.]+)"),
                                ("pc_faults", r"its programs' hard faults ([\d,]+)"),
                                # (from the build after 0.1.0.1400: what of the world the app holds, and the reach asked)
                                ("regions", r"(\d+) regions? with [\d,]+ prims known"), ("prims", r"regions? with ([\d,]+) prims known"),
                                ("reach", r"the region sending what's within (\d+) m")):
                    if g := re.search(rx, x):
                        d[key] = float(g[1].replace(",", ""))
                self.memory.append((ev.t, d))
                continue
            if m := re.match(r"^window: its thread was held ([\d.]+) s", x):
                free = re.search(r"([\d.]+) GB of its [\d.]+ GB memory free", x)
                faults = re.search(r"this app ([\d,]+) hard faults?", x)
                self.holds.append((ev.t, float(m[1]), float(free[1]) if free else None, num(faults[1]) if faults else None))
                continue
            if m := re.match(r"^app: stood still ([\d.]+) s, until [\d:.]+: none of its threads ran; (.*?)(?: \(its processor time|$)", x):
                self.stops.append((ev.t, float(m[1]), m[2]))
                continue
            if m := re.match(r"^window: (\S+) handled ([\d.]+) s after it was pressed", x):
                self.late_keys.append((ev.t, m[1], float(m[2])))
        if self.events:
            last = self.events[-1]
            for s in self.seats:
                if s.t1 is None:
                    s.t1, s.n1 = last.t, last.n
        self.positions.sort()
        self.paces.sort()


def timings(text):
    """The numbers of a crossing's timings line, each None where the line doesn't have it."""
    def one(rx):
        m = re.search(rx, text)
        return num(m[1]) if m else None
    d = {"seat": one(r"the seat first sent by the region ([+-]?[\d,]+) ms"),
         "reply": one(r"the region's reply ([+-]?[\d,]+) ms"),
         "no_reply": "no reply from the region" in text,
         "keys": [(what, num(ms)) for what, ms in re.findall(r"(let go of|took) keys ([+-]?[\d,]+) ms", text)],
         "pool": one(r"thread pool's longest wait from a second before to then ([\d,]+) ms"),
         "held_back": "updates held back as unchanged" in text,
         "sets": {}}
    if m := re.search(r"to then [\d,]+ ms \(([^)]*)\)", text):
        d["pool_how"] = m[1]
    for m in re.finditer(r"(?:^|; )(the [^;:]*?) on \d+ threads of its own(?:: at most (\d+) busy and (\d+) waiting(?:, the longest wait ([\d,]+) ms)?| idle)", text):
        d["sets"][m[1]] = (int(m[2] or 0), int(m[3] or 0), num(m[4]) if m[4] else 0)
    if m := re.search(r"this app ([\d,]+) hard faults? \(pages read back from disk\), the PC's programs ([\d,]+), over ([\d.]+) s", text):
        d["faults"], d["pc_faults"], d["over"] = num(m[1]), num(m[2]), float(m[3])
    if m := re.search(r"(\d+) regions connected, (\d+) event queues running", text):
        d["regions"], d["queues"] = int(m[1]), int(m[2])
    return d


def timing_words(d):
    if d is None:
        return "no timings line"
    out = ["no reply from the region within 4 s" if d["no_reply"] else f"the region's reply +{d['reply']} ms" if d["reply"] is not None else "no reply time"]
    if d["keys"]:
        out.append("a script " + ", ".join(f"{what} keys {ms:+d} ms" for what, ms in d["keys"]))
    out.append(f"the seat first sent {d['seat']:+d} ms" if d["seat"] is not None else "the seat not sent by the line's writing")
    if d["pool"] is not None:
        out.append(f"the pool's longest wait {d['pool']} ms" + (f" ({d['pool_how']})" if d.get("pool_how") else ""))
    for name, (busy, waiting, longest) in d["sets"].items():
        out.append(f"{name}: {busy} busy, {waiting} waiting, longest wait {longest} ms")
    if "faults" in d:
        out.append(f"hard faults this app {d['faults']}, the PC's {d['pc_faults']} over {d['over']} s")
    if "regions" in d:
        out.append(f"{d['regions']} regions, {d['queues']} event queues")
    if d["held_back"]:
        out.append("agent updates held back as unchanged")
    return "; ".join(out)


def judge_crossings(log, seat):
    """Marks each of a ride's crossings clean or not, with why."""
    replies = [c.timed["reply"] for c in seat.crossings if c.timed and c.timed["reply"] is not None]
    usual = med(replies) or 0
    said = [e for e in log.events if seat.n0 <= e.n <= seat.n1 and e.kind == "read" and e.cat == "answer" and APP_AT_CROSSING.search(e.text)]
    for i, c in enumerate(seat.crossings):
        until = min(c.t + 20, seat.crossings[i + 1].t) if i + 1 < len(seat.crossings) else c.t + 20
        c.app = [e for e in said if c.t - 1 <= e.t < until]
        c.why = []
        d = c.timed
        if d:
            if d["keys"]:
                c.why.append("a script let go of or took keys")
            if d["no_reply"]:
                c.why.append("no reply")
            elif d["reply"] is not None and d["reply"] > max(300, 3 * usual):
                c.why.append("a slow reply")
            if (d["pool"] or 0) >= 100:
                c.why.append("the pool waited")
        if c.app and not c.why:
            c.why.append("the app's words")


def crossings_section(log, seat, every):
    out = []
    cs = seat.crossings
    if not cs:
        return ["  crossings: none"]
    judge_crossings(log, seat)
    timed = [c for c in cs if c.timed]
    bad = [c for c in cs if c.why]
    clean = [c for c in timed if not c.why]
    line = f"  crossings: {len(cs)}, {len(bad)} not clean"
    if not timed:
        line += f" by the app's own words; no timings lines in this log ({FIRST_SEEN['crossing timings']}), so its crossings' numbers aren't known"
    elif len(timed) < len(cs):
        line += f"; {len(cs) - len(timed)} without a timings line"
    out.append(line)
    if clean:
        reply = [c.timed["reply"] for c in clean if c.timed["reply"] is not None]
        seat_sent = [c.timed["seat"] for c in clean if c.timed["seat"] is not None]
        pool = [c.timed["pool"] for c in clean if c.timed["pool"] is not None]
        sets = {}
        for c in clean:
            for name, (_, _, longest) in c.timed["sets"].items():
                sets.setdefault(name, []).append((longest, c.t))
        parts = [f"the region's reply {spread(reply)}",
                 f"the seat first sent {spread(seat_sent, sign=True)}" + (f", not sent by the line's writing at {len(clean) - len(seat_sent)}" if len(seat_sent) < len(clean) else ""),
                 f"the pool's longest wait at most {max(pool)} ms" if pool else "the pool not sampled"]
        for name, waits in sets.items():
            long = [w for w in waits if w[0] >= 250]
            parts.append(f"{name}'s longest wait at most {max(waits)[0]} ms" + (f" (250 ms or more at {len(long)}: " + ", ".join(
                f"{ms} at {hms(t)}" for ms, t in long[:6]) + ")" if long else ""))
        faults = [c.timed["faults"] for c in clean if "faults" in c.timed]
        if faults:
            pc = [c.timed["pc_faults"] for c in clean if "faults" in c.timed]
            parts.append(f"hard faults in a crossing's seconds: this app median {med(faults):.0f} (most {max(faults)}), the PC's median {med(pc):.0f} (most {max(pc)})")
        held = sum(1 for c in clean if c.timed["held_back"])
        if held:
            parts.append(f"agent updates held back as unchanged at {held}")
        out.append(f"    the {len(clean)} clean with timings: " + "; ".join(parts))
    for c in (cs if every else bad):
        mark = "NOT CLEAN" if c.why else "clean"
        out.append(f"    {hms(c.t)} into {c.into or '?'} from {c.came_from or '?'}: {mark}{' (' + ', '.join(c.why) + ')' if c.why else ''}: {timing_words(c.timed)}")
        for e in c.app:
            out.append(f"      the app, {hms(e.t)}: \"{cut(e.text, 170)}\"")
    return out


def driven_section(log, seat, evs):
    out = []
    keys = Counter()
    typed, aloud = [], []
    for e in evs:
        if e.kind == "log":
            if m := re.match(r"^seated key: (\S+) on ", e.text):
                keys[m[1]] += 1
            elif m := re.match(r"^typed: on channel (\S+): (.*)$", e.text):
                typed.append((e.t, f"/{m[1]} {m[2]}"))
            elif m := re.match(r"^typed: (.*)$", e.text):
                typed.append((e.t, m[1]))
        elif e.kind == "me" and e.sub == "nearby" and e.text.startswith("/"):
            aloud.append((e.t, e.text))
    if keys:
        out.append("seated keys (walk mode's): " + ", ".join(f"{k} x{n}" for k, n in keys.most_common()))
    elif log.has["seated keys"]:
        out.append("no seated keys logged in this ride")
    else:
        out.append(f"seated keys aren't in this log ({FIRST_SEEN['seated keys']})")
    if typed:
        counted = Counter(what for _, what in typed)
        out.append("typed: " + ", ".join(f"{what} x{n}" if n > 1 else f"{what} {hms(next(t for t, w in typed if w == what))}" for what, n in counted.most_common(12)))
    elif not log.has["typed commands"]:
        out.append(f"typed commands aren't in this log ({FIRST_SEEN['typed commands']}), so what was sent to a script's channel isn't known")
    if aloud:
        out.append("said aloud in nearby chat, not run or sent to a channel: " + ", ".join(f'"{cut(what, 40)}" {hms(t)}' for t, what in aloud[:8]))

    # driving after someone, a recorded route played, or the app steering along the road
    drive = None
    drives = []
    for e in evs:
        if e.kind != "log" or not e.text.startswith("convoy: "):
            continue
        x = e.text[8:]
        if m := re.match(r"^driving (after .*?|the route.*?)(?:, in .*)?$", x):
            drive = {"what": "driving " + m[1], "t0": e.t, "off": [], "pace": [], "along": [], "ended": None, "t1": None}
            drives.append(drive)
        elif m := re.match(r"^steering along the road from (.*?) -?\d+,-?\d+ heading", x):
            drive = {"what": f"steering along the road from {m[1]}", "t0": e.t, "off": [], "pace": [], "along": [], "ended": None, "t1": None,
                     "road": True, "driven": 0, "hers": [], "junctions": [], "stops": []}
            drives.append(drive)
        elif m := re.match(r"^ended (?:driving|steering) .*?: (.*)$", x):
            if drive:
                drive["ended"], drive["t1"] = m[1], e.t
                if dm := re.search(r", (\d+) m driven$", m[1]):
                    drive["driven"] = int(dm[1])
            drive = None
        elif drive and drive.get("road") and (m := re.match(r"^road: (\d+) m driven, ([\d.]+) m (?:left|right) of the lane.*?\bat ([\d.]+) m/s", x)):
            drive["driven"] = int(m[1])
            drive["off"].append(float(m[2]))
            drive["pace"].append(float(m[3]))
        elif drive and drive.get("road") and (m := re.match(r"^road: her pace (\d+) m/s", x)):
            drive["hers"].append(int(m[1]))
        elif drive and drive.get("road") and (m := re.match(r"^road: junction \d+ m ahead .*?: (.*)$", x)):
            drive["junctions"].append(f"{hms(e.t)} {m[1]}")
        elif drive and drive.get("road") and (m := re.match(r"^road: ((?:Left|Right): .*|at the junction .*|out of the junction.*|stopped.*|something in the road .*"
                                                            r"|.* slowing to stop there|the road's end reached.*|.* off the road for .*)$", x)):
            drive["stops"].append(f"{hms(e.t)} {m[1]}")
        elif drive and (m := re.match(r"^route: (\d+) m along of (\d+), ([\d.]+) m off it.*?\bat ([\d.]+) m/s", x)):
            drive["along"].append((int(m[1]), int(m[2]), e.t))
            drive["off"].append(float(m[3]))
            drive["pace"].append(float(m[4]))
            # (along the road's lane, from 0.1.0.1935: Walk/WalkMode.RouteLane.cs; her place across the road by the model)
            lane = "on" if ", on the road's lane," in x else "easing" if " of the way onto the road's lane" in x else "track" if re.search(r", the track\b", x) else None
            if lane:
                drive.setdefault("lane", []).append(lane)
            if a2 := re.search(r"; on the road, ([\d.]+) m (right|left) of its middle, ([\d.]+) m wide", x):
                drive.setdefault("across", []).append(float(a2[1]) * (1 if a2[2] == "right" else -1))
        elif drive and (m := re.match(r"^route: (onto the road's lane .*|back on the track .*|on the road's lane for .*"
                                      r"|(?:under|over) the pace for .*|going down on .*)$", x)):
            drive.setdefault("stops", []).append(f"{hms(e.t)} {m[1]}")
        elif drive and (m := re.match(r"^([\d.]+) m from .*?\bat ([\d.]+) m/s", x)):
            drive["off"].append(float(m[1]))
            drive["pace"].append(float(m[2]))
    for d in drives:
        line = f"{hms(d['t0'])} to {hms(d['t1']) if d['t1'] else 'its end'}: {cut(d['what'], 90)}"
        if d.get("road"):
            off = sorted(d["off"])
            line += f"; {d['driven']} m driven"
            if off:
                line += (f"; off the lane a median {med(off):.1f} m, nine in ten within {off[max(0, int(len(off) * 0.9) - 1)]:.1f}, {off[-1]:.1f} at most; "
                         f"up to {max(d['pace']):.0f} m/s")
            if d["hers"]:
                line += f"; her pace set {', '.join(str(p) for p in d['hers'][:12])} m/s"
        elif d["along"]:
            off = sorted(d["off"])
            line += (f"; {d['along'][0][0]} to {d['along'][-1][0]} m along of {d['along'][0][1]}; off the track a median {med(off):.1f} m, "
                     f"nine in ten within {off[int(len(off) * 0.9) - 1]:.1f}, {off[-1]:.1f} at most; up to {max(d['pace']):.0f} m/s")
            furthest = max(a[0] for a in d["along"])
            reached = next(a[2] for a in d["along"] if a[0] == furthest)
            if d["along"][-1][2] - reached > 20:
                line += f"; no further along after {hms(reached)}"
            if d.get("lane"):
                ln = d["lane"]
                line += (f"; on the road's lane at {100 * ln.count('on') // len(ln)}% of its looks, easing {100 * ln.count('easing') // len(ln)}%, "
                         f"the track {100 * ln.count('track') // len(ln)}%")
            if len(d.get("across", [])) >= 5:
                ac = sorted(d["across"])
                line += (f"; across the road by the model (right of its middle) {ac[len(ac) // 10]:+.1f} / {med(ac):+.1f} / "
                         f"{ac[len(ac) * 9 // 10]:+.1f} m, tenth / middle / ninetieth")
        elif d["off"]:
            line += f"; the gap to them a median {med(d['off']):.1f} m, {max(d['off']):.1f} at most; up to {max(d['pace']):.0f} m/s"
        if d["ended"]:
            line += f"; ended: \"{cut(d['ended'], 80)}\""
        out.append(line)
        for j in d.get("junctions", [])[:8]:
            out.append(f"  junction {cut(j, 150)}")
        for x in d.get("stops", [])[:12]:
            out.append(f"  {cut(x, 150)}")
    air = sum(1 for e in evs if e.kind == "log" and e.text.startswith("air: the seat"))
    if air:
        out.append(f"in the air {many(air, 'time')} (the seat higher over the floor than usual)")
    for e in evs:
        if e.kind == "read" and e.cat == "answer" and re.match(r"^(Recording a route|Saved .* in Routes|Playing .*: \d+ steps|Recording the ride|Resuming )", e.text):
            out.append(f"{hms(e.t)} the app: \"{cut(e.text, 100)}\"")
    return ["  driven: " + out[0]] + ["          " + x for x in out[1:]]


def switch_events(log, seat, evs):
    """A ride's switch lines as events, grouped into encounters (one switch met once)."""
    encounters, loose = [], []
    current = {}          # switch key -> its open encounter
    last_throw = last_change = None
    recent = None         # the encounter last touched

    def add(key, name, region, pos, ev, kind, **more):
        nonlocal recent
        b = BRACKET.search(more.pop("tail", "") or "")
        junction = (b[1], b[2], b[3]) if b and b[1] else None
        along = int(b[4]) if b else more.pop("along", None)
        more.pop("along", None)
        enc = current.get(key)
        # met again: after it was passed, after a while, from the other side, or further off than it was (she turned back)
        if enc and (enc["passed"] or ev.t - enc["events"][-1]["t"] > 75 or (junction and enc["kind"] and junction[0] != enc["kind"])
                    or (along is not None and enc["along"] is not None and along > enc["along"] + 30)):
            enc = None
        if enc is None:
            enc = {"key": key, "name": name, "region": region, "pos": pos, "events": [], "passed": None, "kind": None, "junction": None, "flags": [], "along": None}
            current[key] = enc
            encounters.append(enc)
        if junction:
            enc["kind"], enc["junction"] = junction[0], junction
        if along is not None:
            enc["along"] = along
        here = log.region_at(ev.t)
        item = dict(t=ev.t, n=ev.n, type=kind, along=along, here=here, across=bool(here and region and region != "?" and here != region), **more)
        if item["across"]:
            item["crossed"] = next((c.t - ev.t for c in seat.crossings if c.t >= ev.t and c.into == region), None)
        enc["events"].append(item)
        recent = enc
        return item

    for e in evs:
        if e.kind == "log" and e.text.startswith("switch: "):
            s = e.text[8:]
            if m := SW["came"].match(s):
                add((m[2], m[3]), m[1], m[3], m[4], e, "came", along=int(m[5]), pace=int(m[7]))
            elif m := SW["notsaid"].match(s):
                add((m[2], m[3]), m[1], m[3], m[4], e, "notsaid", words=m[5])
            elif m := SW["said"].match(s):
                add((m[3], m[4]), m[2], m[4], m[5], e, "said", words=m[1], tail=m[6])
            elif m := SW["asked"].match(s):
                add((m[3], m[4]), m[2], m[4], m[5], e, "asked", words=m[1], tail=m[6])
            elif m := SW["notthrown"].match(s):
                if (enc := current.get((m[2], m[3]))) and not (enc["passed"] and e.t - enc["passed"]["t"] > 15):
                    enc["events"].append(dict(t=e.t, n=e.n, type="throw", along=None, here=log.region_at(e.t), across=False,
                                              words="not thrown: just past it, the press said the next switch instead"))
                add((m[7], m[8]), m[6], m[8], m[9], e, "said", words=m[5], tail=m[10], after_press=True)
            elif m := SW["changed"].match(s):
                last_change = add((m[2], m[3]), m[1], m[3], m[4], e, "changed", was=m[5], now=m[6], rails=f"{m[7]} to {m[8]}", tail=m[9])
            elif (m := RAILS_SAME.match(s)) and last_change and e.t - last_change["t"] < 30:
                last_change["same"] = f"{m[1]} in the {m[2]} s after"
            elif m := SW["throwing"].match(s):
                last_change = last_throw = add((m[2], m[3]), m[1], m[3], m[4], e, "thrown", to=(m[5] or "").replace(" to ", ""), logged_across=bool(m[6]),
                                 was=m[7], tail=m[9], ms=None, became=None, guides=None)
            elif (m := AFTER.match(s)) and last_throw:
                last_throw.update(ms=int(m[1]), became=m[2], guides=m[4])
            elif (m := GUIDES_LATER.match(s)) and last_throw:
                last_throw["guides"] = f"{m[1]} {m[2]} s after"
            elif m := PASSED.match(s):
                want = (m[1], m[4], m[5])
                point = (float(m[2]), float(m[3]))
                best = None
                for enc in encounters:
                    if enc["passed"] or enc["junction"] != want or e.t - enc["events"][-1]["t"] > 300:
                        continue
                    far = 999.0
                    if enc["pos"] != "gone":
                        x, y = (float(v) for v in enc["pos"].split(", ")[:2])
                        shifts = (0,) if enc["region"] == m[10] else (-256, 0, 256)
                        far = min(((x + dx - point[0]) ** 2 + (y + dy - point[1]) ** 2) ** 0.5 for dx in shifts for dy in shifts)
                    if best is None or (far, -enc["events"][-1]["t"]) < best[0]:
                        best = ((far, -enc["events"][-1]["t"]), enc)
                item = dict(t=e.t, n=e.n, kind=m[1], said=m[4], now=m[6], own=float(m[7]), other=float(m[8]), pace=int(m[9]), at=f"{m[10]} {m[11]},{m[12]}")
                if best:
                    best[1]["passed"] = item
                else:
                    loose.append((e.t, f"passed a {m[1]} switch at {m[2]},{m[3]} no encounter here matches: now {m[6]}"))
        elif e.kind == "read" and e.cat == "answer":
            for rx, what, words in SWITCH_SAID:
                if m := rx.match(e.text):
                    text = words.format(*m.groups())
                    near = recent if recent and e.t - recent["events"][-1]["t"] <= 30 and not (recent["passed"] and e.t - recent["passed"]["t"] > 15) else None
                    if near and what != "none":
                        near["events"].append(dict(t=e.t, n=e.n, type="throw" if what == "throw" else "noop", along=None, here=log.region_at(e.t),
                                                   across=False, words=text, stated=re.search(r"(\d+) metres ahead", e.text)))
                    else:
                        loose.append((e.t, text))
                    break
    for enc in encounters:
        enc["events"].sort(key=lambda i: (i["t"], i["n"]))
        tried = [i for i in enc["events"] if i["type"] in ("throw", "thrown")]
        done = [i for i in tried if i["type"] == "thrown" and i["became"] not in (None, "unknown", i["was"])]
        if tried and not done:
            late = enc["passed"] and all(i["t"] >= enc["passed"]["t"] for i in tried)
            enc["flags"].append("a throw was tried only once she'd passed it, and nothing was thrown" if late
                                else "a throw was tried and none happened" + (" before she passed" if enc["passed"] else ""))
        if enc["passed"]:
            # (the line said is the one from before a throw: after hers, the other line is the one she asked for)
            if "OTHER" in enc["passed"]["now"]:
                if done:
                    enc["passed"]["now"] += ", after her throw"
                else:
                    enc["flags"].append("passed on the OTHER line than said")
            enc["events"].append(dict(enc["passed"], type="passed", along=None, across=False))
            enc["events"].sort(key=lambda i: (i["t"], i["n"]))
            for i in done:
                if i["t"] + (i["ms"] or 0) / 1000 > enc["passed"]["t"] + 1:
                    enc["flags"].append("the throw's answer came after she'd passed")
    return encounters, loose


def switches_section(log, seat, evs, every):
    encounters, loose = switch_events(log, seat, evs)
    if not encounters and not loose:
        any_lines = any(e.kind == "log" and e.text.startswith("switch: ") for e in evs)
        return ["  switches: none met" + ("" if any_lines else " (no switch lines in this ride)")]
    def notable(enc):
        return enc["flags"] or any(i["type"] in ("asked", "throw", "thrown", "noop", "notsaid") or i.get("after_press")
                                   or (i["type"] == "changed" and i["was"] != i["now"]) for i in enc["events"])
    told = [enc for enc in encounters if any(i["type"] in ("said", "asked", "changed", "thrown", "throw") for i in enc["events"])]
    shown = [enc for enc in told if every or notable(enc)]
    quiet = [enc for enc in told if enc not in shown]
    flagged = [enc for enc in told if enc["flags"]]
    out = [f"  switches: {len(told)} met and said, {len(shown)} shown below" + (f", {len(flagged)} FLAGGED" if flagged else "")
           + (f"; {len(encounters) - len(told)} more came into the way and weren't said" if len(encounters) > len(told) else "")]
    if quiet:
        went = Counter((enc["passed"]["now"] if enc["passed"] else "no passed line (no lines seen parting or joining, or not passed)") for enc in quiet)
        out.append(f"    {len(quiet)} said and nothing pressed: " + ", ".join(f"{n} {what}" for what, n in went.most_common()))
    for enc in shown:
        x, y = (enc["pos"].split(", ") + ["?"])[:2] if enc["pos"] != "gone" else ("?", "?")
        out.append(f"    {enc['name']} at {enc['region'] or '(region not named)'} {x},{y} (local {enc['key'][0]}){', ' + enc['kind'] if enc['kind'] else ''}"
                   + "".join(f"  FLAG: {f}" for f in enc["flags"]))
        told_at = None      # (time, metres along) of the last line that placed it
        for i in enc["events"]:
            where = f" at {i['along']} m" if i["along"] is not None else ""
            border = ""
            if i["across"]:
                later = i.get("crossed")
                border = f", from {i['here']} across the border" + (f" ({later} s before crossing in)" if later is not None and later <= 60 else "")
            kind = i["type"]
            if kind == "passed":
                line = f"passed: {i['now']} ({i['own']} m from this line, {i['other']} from the other) at {i['pace']} m/s, at {i['at']}"
            elif kind == "came":
                line = f"came into the way{where}{border}, at {i['pace']} m/s"
            elif kind == "said":
                line = f"said{where}{border}{' (after a throw pressed just past another)' if i.get('after_press') else ''}: \"{cut(i['words'], 150)}\""
            elif kind == "asked":
                line = f"W{where}{border}: \"{cut(i['words'].split(' Main line:')[0], 150)}\""
            elif kind == "notsaid":
                line = f"not said: {i['words']}"
            elif kind == "changed":
                line = f"changed by itself{where}: {i['was']} to {i['now']}, its rails {i['rails']}"
                if i.get("same"):
                    line += f"; RAILS {i['same']}"
            elif kind == "thrown":
                became = "no answer line" if i["ms"] is None else f"{i['became']} after {i['ms']} ms" + ("" if i["became"] != i["was"] else " (no change)")
                line = (f"THROW{' to ' + i['to'] if i['to'] else ''}{where}{border or (', across the border' if i['logged_across'] else '')}: was {i['was']}, "
                        f"{became}{'; guide rails ' + i['guides'] if i['guides'] else ''}{'; RAILS ' + i['same'] if i.get('same') else ''}")
            else:
                line = ("THROW " if kind == "throw" else "") + i["words"]
                stated = i.get("stated")
                pace = log.pace_at(i["t"])
                if stated and told_at and pace is not None:
                    by_then = told_at[1] - pace * (i["t"] - told_at[0])
                    if abs(by_then - int(stated[1])) > 25:
                        line += (f" (about another switch: this one, {told_at[1]} m off {i['t'] - told_at[0]} s before at {pace:.0f} m/s, was by then about "
                                 f"{abs(by_then):.0f} m {'behind' if by_then < 0 else 'ahead'})")
            if i["along"] is not None and kind in ("came", "said", "asked", "changed", "thrown"):
                told_at = (i["t"], i["along"])
            out.append(f"      {hms(i['t'])} {line}")
        if not enc["passed"]:
            out.append("      no passed line")
    if loose:
        counted = Counter(what for _, what in loose)
        out.append("    with no switch near in the log: " + "; ".join(f"{what} x{n} ({', '.join(hms(t) for t, w in loose if w == what)[:60]})" for what, n in counted.items()))
    return out


def vehicle_section(log, seat, evs, encounters):
    said = [e for e in evs if e.kind == "obj" and e.cat == seat.name]
    if not said:
        return [f"  the vehicle said: nothing in chat under its name ({seat.name})"]
    speeds = [float(m[1]) for e in said if (m := SPEED_SAID.match(e.text))]
    notable = [e for e in said if not SPEED_SAID.match(e.text) and (LOST.search(e.text) or STOPPED.search(e.text))]
    rest = Counter(re.sub(r"\d+", "N", cut(e.text, 60)) for e in said if e not in notable and not SPEED_SAID.match(e.text))
    head = []
    if speeds:
        head.append(f"its speed {many(len(speeds), 'time')} ({', '.join(f'{s:g}' for s in sorted(set(speeds)))} m/s)")
    groups = []
    for e in notable:
        g = groups[-1] if groups else None
        ran_since = g and any(SPEED_SAID.match(o.text) for o in said if g["t1"] < o.t < e.t)
        if g and e.t - g["t1"] <= 30 and not ran_since and log.region_at(e.t) == g["region"]:
            g["t1"] = e.t
            g["evs"].append(e)
        else:
            groups.append({"t0": e.t, "t1": e.t, "evs": [e], "region": log.region_at(e.t)})
    lost = [g for g in groups if any(LOST.search(e.text) for e in g["evs"])]
    head.append(f"stops, flips and the like: {len(groups)}, {len(lost)} with the track lost or ended")
    if rest:
        head.append("also " + ", ".join(f'"{what}"' + (f" x{n}" if n > 1 else "") for what, n in rest.most_common(6)))
    out = ["  the vehicle said: " + "; ".join(head)]
    switch_times = [(i["t"], i["type"], enc) for enc in encounters for i in enc["events"] if i["type"] != "came"]
    inputs = [(e.t, re.sub(r"^(seated key|typed): ", "", e.text).split(" on ")[0]) for e in evs if e.kind == "log" and re.match(r"^(seated key|typed): ", e.text)]
    inputs += [(e.t, f'"{cut(e.text, 30)}" said aloud') for e in evs if e.kind == "me" and e.sub == "nearby" and e.text.startswith("/")]
    near_border = 0
    for g in groups:
        words = Counter(cut(e.text, 62) for e in g["evs"])
        line = f"    {hms(g['t0'])}" + (f" to {hms(g['t1'])}" if g["t1"] > g["t0"] else "") + f" {g['region'] or '?'}: "
        line += " + ".join(f'"{w}"' + (f" x{n}" if n > 1 else "") for w, n in words.items())
        notes = []
        if g["t0"] - seat.t0 <= 3:
            notes.append("as she sat down")
        before = [c for c in seat.crossings if c.t <= g["t0"]]
        after = [c for c in seat.crossings if c.t > g["t1"]]
        if before:
            c = before[-1]
            notes.append(f"{g['t0'] - c.t} s after crossing into {c.into or '?'}" + (" (NOT CLEAN)" if c.why else ""))
            if g["t0"] - c.t <= 10 and g in lost:
                near_border += 1
        else:
            notes.append("before any crossing")
        if after and after[0].t - g["t1"] <= 15:
            notes.append(f"{after[0].t - g['t1']} s before the crossing into {after[0].into or '?'}")
        pace = log.pace_at(g["t0"], within=40, before=1)
        if pace is not None:
            notes.append(f"at {pace:g} m/s before")
        if p := log.position_near(g["t0"]):
            edge = min(p[2], 256 - p[2], p[3], 256 - p[3])
            notes.append(f"the log's position {abs(p[0] - g['t0'])} s {'before' if p[0] <= g['t0'] else 'after'}: {p[1]} {p[2]:.0f},{p[3]:.0f}, {edge:.0f} m from the region's edge")
        if any(e.kind == "log" and e.text.startswith("switch: no track") and abs(e.t - g["t0"]) <= 10 for e in evs):
            notes.append("the app found no rail under the seat")
        near = [(abs(t - g["t0"]), t, what, enc) for t, what, enc in switch_times if g["t0"] - 20 <= t <= g["t1"] + 5]
        if near:
            _, t, what, enc = min(near, key=lambda k: k[0])
            x, y = (enc["pos"].split(", ") + ["?"])[:2] if enc["pos"] != "gone" else ("?", "?")
            what = {"asked": "W", "notsaid": "not said", "changed": "changed by itself", "throw": "a throw refused", "noop": "a throw not needed"}.get(what, what)
            notes.append(f"switch at {enc['region'] or '(region not named)'} {x},{y} {what} {abs(t - g['t0'])} s {'before' if t <= g['t0'] else 'after'}")
        mine = [what for t, what in inputs if g["t0"] - 6 <= t <= g["t0"]]
        if mine:
            notes.append("her " + ", ".join(dict.fromkeys(mine)) + " just before")
        app = [e for e in evs if e.kind == "read" and e.cat == "answer" and g["t0"] - 2 <= e.t <= g["t1"] + 6 and APP_AT_STOP.search(e.text)]
        if app:
            notes.append("the app: " + " / ".join(dict.fromkeys(f'"{cut(e.text, 70)}"' for e in app)))
        again = next((o for o in said if o.t > g["t1"] and SPEED_SAID.match(o.text)), None)
        notes.append(f"running again {again.t - g['t1']} s on" if again else "not running again in the log")
        out.append(line + "; " + "; ".join(notes))
    if lost:
        out[0] += f"; {near_border} of the {len(lost)} within 10 s after a crossing"
    return out


def pc_section(log, t0, t1):
    out = []
    mem = [(t, d) for t, d in log.memory if t0 - 60 <= t <= t1 + 60]
    if mem:
        def rng(key, unit=" GB"):
            values = [d[key] for _, d in mem if key in d]
            return f"{min(values):g} to {max(values):g}{unit}" if values else "not in the line"
        low = min(((d["free"], t) for t, d in mem if "free" in d), default=None)
        faults = [d["faults"] for _, d in mem if "faults" in d]
        line = f"memory, {len(mem)} lines: the app {rng('committed')} committed, {rng('ram')} in RAM"
        if low:
            total = next((d["of"] for _, d in mem if "of" in d), None)
            line += f"; the PC's free memory {rng('free')}{f' of {total:g}' if total else ''}, lowest at {hms(low[1])}"
        if faults:
            line += f"; the app's hard faults a minute a median {med(faults):.0f}, {max(faults):.0f} at most"
        if any("prims" in d for _, d in mem):
            line += f"; {rng('prims', ' prims')} of {rng('regions', ' regions')} known, the region asked for what's within {rng('reach', ' m')}"
        out.append(line)
    else:
        out.append("no memory lines" + ("" if log.has["memory lines"] else f" in this log ({FIRST_SEEN['memory lines']})"))
    holds = [h for h in log.holds if t0 <= h[0] <= t1]
    if holds:
        big = sorted(holds, key=lambda h: -h[1])[:5]
        out.append(f"the window's thread held {many(len(holds), 'time')}, {sum(h[1] for h in holds):.1f} s in all: "
                   + ", ".join(f"{h[1]:g} s at {hms(h[0])}" + (f" ({h[2]:g} GB free, {h[3]} hard faults)" if h[2] is not None and h[3] is not None else "") for h in big)
                   + (" (the longest five)" if len(holds) > 5 else ""))
    else:
        out.append("no window holds")
    for t, secs, why in [s for s in log.stops if t0 <= s[0] <= t1]:
        out.append(f"the whole app stood still {secs:g} s, logged at {hms(t)}: {why}")
    late = [k for k in log.late_keys if t0 <= k[0] <= t1]
    if late:
        out.append("keys handled late: " + ", ".join(f"{k[1]} {k[2]:g} s at {hms(k[0])}" for k in late[:6]))
    return ["  the PC: " + out[0]] + ["          " + x for x in out[1:]]


def also_section(evs, used):
    """What reads like trouble and isn't in the other sections: counted, each kind once."""
    seen = {}
    for e in evs:
        if e.n in used:
            continue
        if e.kind == "log":
            if e.lvl in ("warn", "fail", "crit"):
                what = f"{e.lvl}, {e.cat}: {e.text}"
            elif e.cat != "render" and not e.text.startswith(("switch: ", "convoy: ", "crossing into", "memory: ", "window: ", "app: stood still", "voice", "webrtc")) \
                    and TROUBLE_LOGGED.search(e.text):
                what = f"{e.cat}: {e.text}"
            else:
                continue
        elif e.kind == "read" and e.cat == "answer" and TROUBLE_SAID.search(e.text) and not any(rx.match(e.text) for rx, _, _ in SWITCH_SAID) \
                and not APP_AT_CROSSING.search(e.text):
            what = f'said: "{e.text}"'
        else:
            continue
        key = re.sub(r"-?\d+(\.\d+)?", "N", what)[:90]
        if key in seen:
            seen[key][0] += 1
        else:
            seen[key] = [1, e.t, what]
    if not seen:
        return ["  also: nothing else that reads like trouble"]
    out = ["  also, in the ride's time:"]
    for n, t, what in sorted(seen.values(), key=lambda v: v[1])[:14]:
        out.append(f"    {hms(t)}{f' x{n}' if n > 1 else ''} {cut(what, 190)}")
    if len(seen) > 14:
        out.append(f"    and {len(seen) - 14} more kinds (--timeline shows them)")
    return out


def moved(log, seat, evs):
    return bool(seat.crossings) or any(
        (e.kind == "log" and e.text.startswith(("switch: track from", "convoy: ", "seated key: ")))
        or (e.kind == "obj" and e.cat == seat.name and SPEED_SAID.match(e.text))
        or (e.kind == "read" and e.cat == "answer" and re.match(r"^\d+(\.\d+)? metres a second\.$", e.text) and not e.text.startswith("0 ")) for e in evs)


def ride_text(log, seat, number, a):
    evs = [e for e in log.events if seat.n0 <= e.n <= seat.n1]
    regions = [seat.region0 or "?"] + [c.into or "?" for c in seat.crossings]
    out = [f"RIDE {number}: {seat.name}{f' ({seat.prims} prims)' if seat.prims else ''}, {hms(seat.t0)} to {hms(seat.t1)} ({span(seat.t1 - seat.t0)}), "
           f"ended: {seat.ended}" + ("" if seat.said else "; no \"Sitting on\" in the log, taken from its first seated line")]
    chain = " > ".join(regions)
    out.append(f"  where: {many(len(dict.fromkeys(regions)), 'region')}" + (f", back in {regions[-1]}" if len(regions) > 2 and regions[-1] in regions[:-1] else "") + f": {chain}")
    out += driven_section(log, seat, evs)
    out += crossings_section(log, seat, a.crossings == "all")
    encounters, _ = switch_events(log, seat, evs)
    out += vehicle_section(log, seat, evs, encounters)
    out += switches_section(log, seat, evs, a.switches == "all")
    out += pc_section(log, seat.t0, seat.t1)
    used = {e.n for c in seat.crossings for e in c.app}
    out += also_section(evs, used)
    return out


TIMELINE_SKIP = re.compile(r"^switch: (found |rails near |track from |lines (part|join) |now (part|join) |.* now \"|.*: part of |.*: a switch of its own)"
                           r"|^convoy: (route: |[\d.]+ m from |road: \d+ m driven)|^crossing into .*: on its circuit|^own avatar in |^voice|^webrtc|^audio: sounds of objects"
                           r"|^allocations |^collision: |^physics shapes|^inventory|^notice (not )?said again|^assistant: |^favorites |^person op ")


def timeline(log, t0, t1, seat_names, width):
    out = []
    last_quoted = None
    for e in log.events:
        if not t0 <= e.t <= t1:
            continue
        if e.kind == "log":
            x = e.text
            if e.lvl == "info" and (e.cat in ("render", "stats", "collision") or TIMELINE_SKIP.match(x)):
                continue
            if m := re.match(r"^crossing into (.*?), timed from its CrossedRegion reaching us: (.*)$", x):
                x = f"crossing into {m[1]}: {timing_words(timings(m[2]))}"
            elif x.startswith("memory: this app"):
                g = re.search(r"this app ([\d.]+) GB committed.*?the PC ([\d.]+) GB free", x)
                x = f"memory: the app {g[1]} GB committed, the PC {g[2]} GB free" if g else x
            elif m := re.match(r'^switch: (said|asked:) "(.*)" of (.+?) \(local \d+, (.*?)\)( \[.*\])?$', x):
                last_quoted = m[2]
                x = f"switch: {'W' if m[1] == 'asked:' else 'said'} of {m[3]} ({m[4]}){m[5] or ''}: \"{m[2]}\""
            out.append(f"{hms(e.t)} {'' if e.lvl == 'info' else e.lvl + ' '}{cut(x, width)}")
        elif e.kind == "read" and e.cat == "answer":
            if e.text == last_quoted or re.match(r"^Now in [^.]*\.$", e.text):
                continue
            out.append(f"{hms(e.t)} said: {cut(e.text, width)}")
        elif e.kind == "obj" and e.cat in seat_names:
            out.append(f"{hms(e.t)} {e.cat}: {cut(e.text, width)}")
        elif e.kind == "me" and e.sub == "nearby" and e.text.startswith("/"):
            out.append(f"{hms(e.t)} she said aloud: {cut(e.text, 60)}")
    return out


def clock(text, day_of):
    parts = [int(p) for p in text.split(":")]
    return day_of + parts[0] * 3600 + parts[1] * 60 + (parts[2] if len(parts) > 2 else 0)


def report(path, a):
    log = Log(path)
    out = []
    h = log.head
    if not log.events:
        return [f"== {path.name}: no timed lines"]
    first, last = log.events[0].t, log.events[-1].t
    out.append(f"== {path.stem}: {h.get('App', 'app not named')}, {h.get('Session', '')[:10]} {hms(first)} to {hms(last)} ({span(last - first)}), lines: {h.get('Lines', '?')}")
    if h.get("Note"):
        out.append(f"   her note: {cut(h['Note'], 300)}")
    if log.cut:
        after = next((e.t for e in log.events if e.kind != "cut" and e.t > log.cut[0]), None)
        out.append(f"   CUT to fit the relay: {log.cut[1]} lines left out after {hms(log.cut[0])}" + (f", the log going on at {hms(after)}" if after else ""))
    rides, still = [], []
    for s in log.seats:
        evs = [e for e in log.events if s.n0 <= e.n <= s.n1]
        (rides if moved(log, s, evs) else still).append(s)
    names = {s.name for s in rides}
    if a.timeline is not None and (a.ride or a.timeline):
        if a.timeline:
            lo, _, hi = a.timeline.partition("-")
            t0, t1 = clock(lo, first - first % 86400), clock(hi or lo, first - first % 86400) + (0 if hi.count(":") == 2 else 59)
        elif 1 <= a.ride <= len(rides):
            t0, t1 = rides[a.ride - 1].t0 - 30, rides[a.ride - 1].t1 + 10
        else:
            return out + [f"   no ride {a.ride}: {len(rides)} in this log"]
        return out + [f"   lines that matter, {hms(t0)} to {hms(t1)} (chat and IMs left out):"] + timeline(log, t0, t1, names, a.width)
    regions = list(dict.fromkeys(r for _, r in log.regions if r))
    line = f"   {many(len(rides), 'ride')}; {many(len(log.crossings), 'seated crossing')}" + (f", {log.on_foot} timed off a seat" if log.on_foot else "") + f"; {many(len(regions), 'region')} in all"
    if log.memory:
        free = [d["free"] for _, d in log.memory if "free" in d]
        committed = [d["committed"] for _, d in log.memory if "committed" in d]
        if free and committed:
            line += f"; over the session the app {min(committed):g} to {max(committed):g} GB committed, the PC's free memory {min(free):g} at its lowest"
    if log.holds:
        line += f"; the window's thread held {many(len(log.holds), 'time')}, {max(x[1] for x in log.holds):g} s the longest"
    out.append(line)
    timed = [c for c in log.crossings if c.timed]
    if timed and sum(1 for s in rides if s.crossings) > 1:
        for s in rides:
            judge_crossings(log, s)
        reply = [c.timed["reply"] for c in timed if c.timed["reply"] is not None]
        sent = [c.timed["seat"] for c in timed if c.timed["seat"] is not None]
        pool = [c.timed["pool"] for c in timed if c.timed["pool"] is not None]
        out.append(f"   all {len(timed)} timed crossings: {sum(1 for c in log.crossings if c.why)} not clean; the region's reply {spread(reply)}; the seat first sent "
                   f"{spread(sent, sign=True)}, not sent by the line's writing at {len(timed) - len(sent)}; the pool's longest wait at most {max(pool) if pool else '?'} ms")
    missing = [f"{what} ({since})" for what, since in FIRST_SEEN.items() if not log.has[what] and (rides or what == "memory lines")]
    if missing:
        out.append("   not in this log: " + "; ".join(missing))
    if still:
        out.append("   seats nothing in the log says moved: " + ", ".join(f"{s.name} {hms(s.t0)} to {hms(s.t1)}" for s in still[:8]))
    for i, s in enumerate(rides, 1):
        if a.ride and i != a.ride:
            continue
        out.append("")
        out += ride_text(log, s, i, a)
    if a.ride and not 1 <= a.ride <= len(rides):
        out.append(f"   no ride {a.ride}: {len(rides)} in this log")
    return out


def find(args):
    paths = []
    for arg in args.logs:
        p = Path(arg)
        if p.is_file():
            paths.append(p)
            continue
        got = sorted(LOGS.glob(f"*{arg}*.txt"))
        if args.tester:
            got = [g for g in got if re.match(rf"^{re.escape(args.tester)}-\d{{8}}T", g.name)]
        if not got:
            sys.exit(f"no log named like {arg} in {LOGS}")
        paths += got
    if not paths:
        name = args.tester or "tester"
        mine = sorted((g for g in LOGS.glob("*.txt") if re.match(rf"^{re.escape(name)}-\d{{8}}T", g.name)), key=lambda g: g.name[len(name) + 1:])
        if not mine:
            sys.exit(f"no logs of {name} in {LOGS} (python tools/relay.py logs fetches them)")
        paths = mine[-(args.newest or 1):]
    return paths


def main():
    ap = argparse.ArgumentParser(description="Rides in Sojourn Access session logs.")
    ap.add_argument("logs", nargs="*", help="paths, or parts of names in local/relay-logs")
    ap.add_argument("--tester", help="the tester's token name, for the newest log or to narrow a name (tester)")
    ap.add_argument("--newest", type=int, help="with no log named: this many of the tester's newest")
    ap.add_argument("--ride", type=int, help="only this ride of the log (1 is the first)")
    ap.add_argument("--timeline", nargs="?", const="", metavar="FROM-TO", help="the lines that matter in order: a ride's (with --ride), or a time window")
    ap.add_argument("--switches", choices=["notable", "all"], default="notable")
    ap.add_argument("--crossings", choices=["notable", "all"], default="notable")
    ap.add_argument("--width", type=int, default=210, help="how long a timeline line may be")
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    for i, path in enumerate(find(a)):
        if i:
            print()
        print("\n".join(report(path, a)))


if __name__ == "__main__":
    sys.exit(main())
