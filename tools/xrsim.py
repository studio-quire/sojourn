"""Meta's XR Simulator (local/xrsim, docs/vr.md > Testing without a headset), for the tools that run a client against it.

  import xrsim; env["XR_RUNTIME_JSON"] = xrsim.runtime()     and start the client with that env
  python tools/xrsim.py close                                 its programs, if no client is using it

The simulator's runtime starts programs of its own beside the client (its window, servers for the rooms it draws) which
stay when the client ends. On 2026-12-21 one of them, synth_env_server, had grown to 32 GB of committed memory and the
whole PC was paging. So runtime() also starts a watch (`xrsim.py watch`), a process apart from the run, which waits until
no client uses the simulator and then ends those programs: however the run ended, and never under another run's client.
"""
import os
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOCAL = Path(os.environ["SOJOURN_LOCAL"]) if os.environ.get("SOJOURN_LOCAL") else ROOT / "local"   # (a worktree has none)
SIM = LOCAL / "xrsim"
LOCK = LOCAL / "xrsim-watch.lock"
FIRST_SECS = 600   # how long a run may take from asking for the simulator to its client being there (a build, a grid's start)
GONE_SECS = 10     # how long with no client before its programs go: one run's next client often comes within seconds
DETACHED = 0x08000000 | 0x00000200 | 0x01000000 | 0x00004000   # no window, new group, out of the job, below normal


def runtime():
    """The manifest for XR_RUNTIME_JSON, with the watch started."""
    manifests = sorted(SIM.glob("*/meta_openxr_simulator.json"))
    if not manifests:
        sys.exit(f"no Meta XR Simulator under {SIM} (docs/vr.md says how to unpack one)")
    args = dict(stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=ROOT,
                env={k: v for k, v in os.environ.items() if k != "XR_RUNTIME_JSON"})
    try:
        subprocess.Popen([sys.executable, str(Path(__file__).resolve()), "watch"], creationflags=DETACHED, **args)
    except PermissionError:   # (a job that lets nothing out of it)
        subprocess.Popen([sys.executable, str(Path(__file__).resolve()), "watch"], creationflags=DETACHED & ~0x01000000, **args)
    return str(manifests[-1])


def programs():
    """The simulator's own programs running: everything started from local/xrsim."""
    import psutil
    found, home = [], str(SIM.resolve()).lower() + os.sep
    for p in psutil.process_iter(["exe"]):
        if (p.info["exe"] or "").lower().startswith(home):
            found.append(p)
    return found


def clients():
    """The programs using the simulator: started with XR_RUNTIME_JSON in local/xrsim, and none of its own (which are
    started by a client and have its environment)."""
    import psutil
    found, home = [], str(SIM.resolve()).lower() + os.sep
    for p in psutil.process_iter(["exe", "name"]):
        if not (p.info["name"] or "").lower().startswith(("dotnet", "sojourn")) or (p.info["exe"] or "").lower().startswith(home):
            continue
        try:
            manifest = p.environ().get("XR_RUNTIME_JSON", "")
        except (psutil.Error, OSError):   # (ended meanwhile, or another user's)
            continue
        if manifest and str(Path(manifest).resolve()).lower().startswith(home):
            found.append(p)
    return found


def close():
    """Ends the simulator's programs; how many."""
    import psutil
    n = 0
    for p in programs():
        try:
            p.kill()
            n += 1
        except psutil.Error:
            pass
    return n


def watch():
    import msvcrt
    LOCK.parent.mkdir(exist_ok=True)
    f = open(LOCK, "a+b")
    f.seek(0)
    # each run's own watch waits here behind the one before it, which may be about to close as this run starts
    while True:
        try:
            msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
            break
        except OSError:
            time.sleep(2)
    end = time.time() + FIRST_SECS
    while time.time() < end and not clients():
        time.sleep(2)
    last = time.time()
    while True:
        if clients():
            last = time.time()
        elif time.time() - last >= GONE_SECS:
            break
        time.sleep(2)
    close()
    return 0


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else ""
    if cmd == "watch":
        sys.exit(watch())
    if cmd != "close":
        sys.exit(__doc__)
    using = clients()
    print(f"in use by {', '.join(str(p.pid) for p in using)}: left alone" if using else f"{close()} of the simulator's programs ended")
