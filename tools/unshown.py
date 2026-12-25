"""The renderer between shown frames, with the validation layers on: tracking lost while a place loads and the headset
off and on (in Meta's XR Simulator), and what a place left behind gives back (on the desktop). Written by Claude Opus 5.6, 2026-12-24.

  python tools/unshown.py off [--dll DIR]      the local grid as Media Pilot (base local/media/unshown): a page and a
                                               video playing on faces, no tracking for ten seconds from the arrival, then
                                               the headset off for a minute and on again
  python tools/unshown.py places [--dll DIR]   the performance grid's scene "places" (tools/teleports.py says how it's put
                                               up): the forest, 200 s in empty sky (shapes go two minutes after they were last seen), and back; the geometry on the card
                                               at each, from the governor's line

"Off" here is the runtime asking for no picture while its session goes on (Xr/VrScript.Motion.cs); a real headset may
also end the session, which this doesn't show. Shots go to the base dir's shots, for looking at.
"""
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import client as C  # noqa: E402
import media_fixtures as mf  # noqa: E402
from teleports import api  # noqa: E402

PORT = 9736
ANSI = re.compile(r"\x1b\[[0-9;]*m")
fails = 0


def check(ok, what, detail=""):
    global fails
    fails += not ok
    print(f"{'ok  ' if ok else 'FAIL'} {what}{f': {detail}' if detail != '' else ''}", flush=True)
    return ok


def environment(base, motion):
    env = {"SOJOURN_VR_SCRIPT": "motion", "SOJOURN_MOTION": motion, "SOJOURN_FRAME_LOG": str(base / "frames.csv"),
           "SOJOURN_VOICE_OUT_FILE": str(base.parent / "unshown-heard.wav"), "SOJOURN_STATE_FILE": ""}
    if C.XR_LAYERS.exists():
        env["XR_API_LAYER_PATH"] = str(C.XR_LAYERS)
    if C.VK_LAYER.exists():
        env["VK_ADD_LAYER_PATH"] = str(C.VK_LAYER)
    return env


def console(base):
    return ANSI.sub("", (base / "console.txt").read_text(encoding="utf-8", errors="replace"))


def wait_for(base, text, secs, proc):
    end = time.time() + secs
    while time.time() < end and proc.poll() is None:
        if text in console(base):
            return True
        time.sleep(0.5)
    return False


def judge(base, proc):
    """The parts every run shares: still up, nothing thrown, nothing the validation layers object to."""
    check(proc.poll() is None, "the client is still up", proc.poll())
    lines = console(base).splitlines()
    bad = [l for l in lines if re.search(r"Unhandled exception|DeviceLost|device lost|GPU was lost|Exception:|\bfail:", l)]
    check(not bad, "nothing thrown", "; ".join(bad[:4])[:600])
    # (the layers' warnings are counted, their errors fail: "[vk ...]" and the OpenXR layer's own lines)
    vk = [l for l in lines if "[vk" in l or "VUID" in l]
    errors = [l for l in vk if re.search(r"\[vk Error|\|VUID", l) and "Core Validation Layer is initialized" not in l]
    check(not errors, "no validation errors", f"{len(vk)} messages; " + " | ".join(errors[:3])[:900])


def end(proc):
    proc.terminate()
    try:
        proc.wait(20)
    except subprocess.TimeoutExpired:
        proc.kill()


class Load:
    """How busy the PC is, a look a second: all of it, and the client's part (this client runs below normal priority, so
    a full PC stalls it, which isn't the client's doing)."""
    def __init__(self, pid):
        import psutil
        import threading
        self.looks, self._on, self._p, self._ps = [], True, psutil.Process(pid), psutil
        threading.Thread(target=self._run, daemon=True).start()

    def _run(self):
        n = self._ps.cpu_count()
        self._p.cpu_percent()
        while self._on:
            whole = self._ps.cpu_percent(1)
            try:
                self.looks.append((time.time(), whole, self._p.cpu_percent() / n))
            except self._ps.Error:
                return

    def said(self, since):
        got = [l for l in self.looks if l[0] >= since]
        if not got:
            return "?"
        return (f"the PC {sum(l[1] for l in got) / len(got):.0f}% busy (at most {max(l[1] for l in got):.0f}), "
                f"{sum(l[2] for l in got) / len(got):.0f}% of it this client's")


def frame_gaps(base):
    """[(seconds since start, seconds since the frame before)] for each drawn frame."""
    out, last = [], None
    for l in (base / "frames.csv").read_text().splitlines():
        try:
            t = float(l.split(",")[0])
        except ValueError:
            continue
        if last is not None:
            out.append((t, t - last))
        last = t
    return out


def off(dll):
    import grid
    if not grid.ready():
        sys.exit("the local grid isn't up (python tools/grid.py start)")
    if mf.fixtures():
        sys.exit("the media fixtures didn't load")
    srv = mf.start_server()
    base = mf.MEDIA / "unshown"
    os.environ["SOJOURN_CLIENT_DLL"] = str(dll)
    mf.API_PORT = PORT
    motion = ("face 90; untracked 10; mark tracked; wait 3; shot tracked; wait 37; shot before; mark off; off 60; mark on; wait 1; shot on1; "
              "wait 4; shot on5; wait 25; shot on30; mark done; wait 60")
    proc = mf.start_client(base, PORT, vr=True, minutes=6, env_extra=environment(base, motion), args_extra=("--validate",))
    try:
        if not check(mf.logged_in(PORT, 150), "logged in"):
            return
        items = {}
        for _ in range(20):
            try:
                items = {m.get("name"): m for m in mf.api("list")["media"]}
                if "Media TV" in items:
                    break
            except Exception:
                pass
            time.sleep(1)
        for name in ("Media TV", "Media Board"):
            try:
                mf.api("play", media=items[name]["key"])
            except Exception as e:
                check(False, f"{name} plays", e)
        load = Load(proc.pid)
        check(wait_for(base, "mark  tracked", 60, proc), "ten seconds without tracking while the place loads, gone through")
        playing = {m.get("name"): m.get("state") for m in mf.api("list")["media"]}
        print("     media:", playing)
        t = time.time()
        check(wait_for(base, "mark  off", 90, proc), "forty seconds of the place", load.said(t))
        t = time.time()
        check(wait_for(base, "mark  on", 180, proc), "a minute with the headset off, gone through", load.said(t))
        t = time.time()
        check(wait_for(base, "mark  done", 60, proc), "and on again for half a minute", f"{time.time() - t:.0f} s; {load.said(t)}")
        print("     media:", {m.get("name"): m.get("state") for m in mf.api("list")["media"]})
        time.sleep(1)
        judge(base, proc)
        gaps = frame_gaps(base)
        long = sorted((g for g in gaps if g[1] > 0.25), key=lambda g: g[0])
        print("     gaps over a quarter second between drawn frames (at, long):", [(round(a, 1), round(b, 2)) for a, b in long])
    finally:
        end(proc)
        srv.shutdown()


def geometry(base):
    """The governor's last word on the card's memory: the whole line's vram part."""
    lines = [l for l in console(base).splitlines() if "governor:" in l and "vram" in l]
    return re.search(r"geometry .*?\)", lines[-1]).group(0) if lines else "?"


def places(dll):
    import shutil
    base = ROOT / "local" / "perf" / "unshown"
    shutil.rmtree(base, ignore_errors=True)
    base.mkdir(parents=True)
    env = {**os.environ, **environment(base, "wait 600"), "SOJOURN_GEOMETRY_ARENAS": "0.03"}   # (9 MB each)
    args = [str(C.DOTNET), str(dll), "--window", "1280x720", "--shadow-cap", "1536", "--validate", "--grid", "http://127.0.0.1:9740",
            "--first", "Sojourn", "--last", "Perf", "--password", "sojourn-local", "--base-dir", str(base), "--bridge-port", str(PORT),
            "--no-assistant", "--no-voice", "--no-media", "--start", "uri:Atelier&200&200&30", "--minutes", "8", "--shot-every", "30"]
    proc = subprocess.Popen(args, cwd=ROOT, env=env, stdin=subprocess.DEVNULL, stdout=open(base / "console.txt", "w", encoding="utf-8"),
                            stderr=subprocess.STDOUT, creationflags=0x00004000)
    try:
        if not check(mf.logged_in(PORT, 150), "logged in"):
            return
        time.sleep(45)
        print("     the forest:", geometry(base))
        for region, stay in (("Atelier North", 200), ("Atelier", 60)):   # (the first high over the ground, where nothing is)
            r = api("LLAgent", "requestTeleport", PORT, regionname=region, x=200 if region == "Atelier" else 128,
                    y=200 if region == "Atelier" else 128, z=40 if region == "Atelier" else 3000, skip_confirmation=True, timeout=30)
            check(not r.get("error"), f"to {region}", r.get("error") or "")
            for _ in range(int(stay / 20)):
                time.sleep(20)
                print(f"     {region}:", geometry(base), flush=True)
        judge(base, proc)
    finally:
        end(proc)


if __name__ == "__main__":
    what = sys.argv[1] if len(sys.argv) > 1 else ""
    dll = Path(sys.argv[sys.argv.index("--dll") + 1]) / "SojournVR.dll" if "--dll" in sys.argv else C.DLL
    if what not in ("off", "places"):
        sys.exit(__doc__)
    {"off": off, "places": places}[what](dll)
    print("all as they should be" if not fails else f"{fails} failed")
    sys.exit(1 if fails else 0)
