"""When the evening's Sojourn Access dev session should start (docs/dev-session.md): from when testers were active on the
builders' line over the last weeks, written to local/dev-session.json, which Scry reads each day.

  python tools/dev_time.py          compute, say why, and write it
  python tools/dev_time.py --dry    compute and say, writing nothing

The user's ask (2026-12-04): 8 pm Eastern, give or take an hour or two by when testers seem online. Activity is each
tester message and each log sent (not our own check tokens). For each day, the first of it from 17:00 local on is
when testers arrived for the evening; the session starts half an hour before the middle of those arrivals, so it's
up before most of them write. Kept between 18:00 and 22:00; 20:00 with fewer than four evenings to go by.
"""
import json
import statistics
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import relay  # noqa: E402

OUT = relay.LOCAL / "dev-session.json"
DAYS = 21
EVENING_FROM = 17 * 60
LEAD = 30
EARLIEST, LATEST, DEFAULT = 18 * 60, 22 * 60, 20 * 60
NOT_TESTERS = {"anonymous", "access-check", "costlab", relay.CHECK_TOKEN}


def activity(secret, since_ms):
    s, body, _ = relay.admin_call("GET", f"/relay/admin/messages?after={since_ms}", secret, timeout=30)
    if s != 200 or not isinstance(body, dict):
        raise SystemExit(f"the relay answered {s}: {body}")
    times = [m["at"] for m in body.get("messages", []) if m.get("from") == "tester"]
    times += [l["at"] for l in relay.logs_list(secret) if l["at"] >= since_ms and l["token"] not in NOT_TESTERS]
    return times


def arrivals(times_ms):
    """Minutes after midnight of each day's first activity from EVENING_FROM on, by local day."""
    first = {}
    for at in times_ms:
        t = time.localtime(at / 1000)
        m = t.tm_hour * 60 + t.tm_min
        if m >= EVENING_FROM:
            day = (t.tm_year, t.tm_yday)
            first[day] = min(first.get(day, m), m)
    return sorted(first.values())


def pick(arr):
    if len(arr) < 4:
        return DEFAULT, f"{len(arr)} evenings with testers in the last {DAYS} days, too few to go by: 20:00"
    mid = statistics.median(arr)
    at = int(min(LATEST, max(EARLIEST, round((mid - LEAD) / 15) * 15)))
    return at, (f"testers arrived for the evening on {len(arr)} of the last {DAYS} days, the middle of those at "
                f"{hm(mid)} (earliest {hm(arr[0])}, latest {hm(arr[-1])}); half an hour before, to the quarter, "
                f"kept within {hm(EARLIEST)}-{hm(LATEST)}: {hm(at)}")


def hm(m):
    m = int(m)
    return f"{m // 60:02d}:{m % 60:02d}"


def main():
    dry = "--dry" in sys.argv[1:]
    arr = arrivals(activity(relay.admin_secret(), int((time.time() - DAYS * 86400) * 1000)))
    at, why = pick(arr)
    print(why)
    if dry:
        return
    doc = {"at": hm(at), "why": why, "computed": time.strftime("%Y-%m-%dT%H:%M:%S%z")}
    tmp = OUT.with_suffix(".tmp")
    tmp.write_text(json.dumps(doc, indent=1), encoding="utf-8")
    tmp.replace(OUT)
    print(f"written to {OUT.relative_to(relay.ROOT)}")


if __name__ == "__main__":
    main()
