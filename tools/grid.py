"""Sojourn's local OpenSim grid (local/grid, standalone; region Atelier on :9700, neighbours 9701-9703).

  python tools/grid.py start|stop|status       status of a grid that's down says how it ended (local/grid/ends.log,
                                               written by the keeper a start runs it under: keep(), below)
  python tools/grid.py console "show users"
  python tools/grid.py console-password        a new random password for the REST console (grid stopped)
  python tools/grid.py account First Last [password]
  python tools/grid.py copy                    this grid copied to SOJOURN_GRID=NAME-2 and its own ports (9760 up, or
                                               `copy NAME PORT`), for a second scripted run beside one on this grid
                                               (docs/access-testing.md > Two runs at once); up or down, as it stands
  python tools/grid.py scene light|dense       swap the region database (restarts the grid)
  python tools/grid.py voice up|down|status    the local voice server (legion-voice-mixer in Docker Desktop) and
                                               OpenSim's WebRTC voice config pointing at it (docs/voice.md)
  python tools/grid.py voice parcels estate|parcel|off    voice on the four regions' parcels: the estate channel
                                               (and neighbours), each parcel its own channel, or none (restarts)

The grid is a copy of Multitude's phase 2 render grid (its Atelier scene), moved to Sojourn's ports. OpenSim runs on
the .NET 8 runtime in %LOCALAPPDATA%\\Microsoft\\dotnet.
"""
import os
import re
import subprocess
import sys
import time
import urllib.parse
import urllib.request
import uuid
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
# SOJOURN_LOCAL=dir: the main tree's local/ (grid, test tools, secrets) for a run from a git worktree, which has none
LOCAL = Path(os.environ["SOJOURN_LOCAL"]) if os.environ.get("SOJOURN_LOCAL") else ROOT / "local"
# SOJOURN_GRID=perf-grid works on another copy (local/perf-grid, a heavy test scene on :9740-9743), so a performance
# session can swap scenes and restart without disturbing whoever uses the usual one
GRID = LOCAL / os.environ.get("SOJOURN_GRID", "grid")
BIN = GRID / "bin"


def _ini(key, default):
    try:
        for line in (BIN / "OpenSim.ini").read_text(errors="replace").splitlines():
            if line.strip().startswith(key):
                return line.split("=", 1)[1].strip().strip('"')
    except (OSError, IndexError):
        pass
    return default


def _port():
    try:
        return int(_ini("http_listener_port", "9700"))
    except ValueError:
        return 9700


URL = f"http://127.0.0.1:{_port()}"
# The REST console answers on every interface (OpenSim can't bind it to one), and the house network carries an RV
# park's guests, so its password is a random one kept only in the grid's own OpenSim.ini, never in the repo
# (2026-11-13). A grid copied fresh from Multitude still has its "localdev" until set_console_password().
# Since 2026-11-20 the house network can't reach the grid at all: two Windows Firewall rules the user added block
# dotnet.exe (both installs) inbound on the Public profile, which the house network is; this PC and Tailscale still can.
CONSOLE_USER, CONSOLE_PASS = _ini("ConsoleUser", "admin"), _ini("ConsolePass", "localdev")
DOTNET = Path(os.environ["LOCALAPPDATA"]) / "Microsoft" / "dotnet" / "dotnet.exe"
DETACHED = 0x08000000 | 0x00000200 | 0x01000000   # no window, new process group, breakaway from job
BELOW_NORMAL = 0x00004000
if os.environ.get("STUDIO_FIRST"):   # (run by the studio's tools/first.py: ahead of a full processor)
    BELOW_NORMAL = 0x20


def detached(args, **kw):
    try:
        return subprocess.Popen(args, stdin=subprocess.DEVNULL, creationflags=DETACHED | BELOW_NORMAL, **kw)
    except PermissionError:   # a job that lets nothing out of it, as a scheduled task's
        return subprocess.Popen(args, stdin=subprocess.DEVNULL, creationflags=DETACHED & ~0x01000000 | BELOW_NORMAL, **kw)


def post(path, **form):
    data = urllib.parse.urlencode(form).encode()
    with urllib.request.urlopen(urllib.request.Request(URL + path, data=data), timeout=30) as r:
        return r.read().decode("utf-8", errors="replace")


def set_console_password(bin_=None):
    """A new random console password in this grid's OpenSim.ini (the grid must be stopped: OpenSim reads it at start)."""
    import secrets
    ini = (bin_ or BIN) / "OpenSim.ini"
    raw = ini.read_bytes()
    new, n = re.subn(rb'(?m)^(\s*ConsolePass\s*=\s*)"?[^"\r\n]*"?', lambda m: m[1] + b'"' + secrets.token_urlsafe(24).encode() + b'"', raw, count=1)
    if not n:
        return "no ConsolePass line in " + str(ini)
    ini.write_bytes(new)
    return "console password set"


def ready():
    try:
        sid = ET.fromstring(post("/StartSession/", USER=CONSOLE_USER, PASS=CONSOLE_PASS)).findtext("SessionID")
        post("/CloseSession/", ID=sid)
        return True
    except (OSError, ET.ParseError):   # not listening yet, or up but its console not yet
        return False


def console(command, wait=None, answers=()):
    """A command typed at the grid's console, then each of answers; every line it printed, the echoes and prompts among
    them. Each is done when the console asks for input again (its prompt, or a question, which the next answer is
    for), looked for after a tenth of a second and then at longer intervals: most are done within milliseconds.
    wait=SECONDS sleeps that long after each and reads once instead, for a command whose output comes after its
    prompt, or that never prompts again (quit)."""
    sid = ET.fromstring(post("/StartSession/", USER=CONSOLE_USER, PASS=CONSOLE_PASS)).findtext("SessionID")
    try:
        try:
            post(f"/ReadResponses/{sid}/", ID=sid)   # (what the console said before us)
        except TimeoutError:   # (held and never answered, as below: there was nothing)
            pass
        lines = []
        for c in (command, *answers):
            post("/SessionCommand/", ID=sid, COMMAND=c)
            if wait is not None:
                time.sleep(wait)
                # (a read the grid held and never answered, as below, asked again: most likely what stopped a test
                # step's clear_course 30 s in with "timed out", 2026-11-22)
                for tries in range(3):
                    try:
                        lines += [(l.text or "") for l in ET.fromstring(post(f"/ReadResponses/{sid}/", ID=sid)).iter("Line")]
                        break
                    except TimeoutError:
                        if tries == 2:
                            raise
                continue
            # Never read at once: the grid holds a read that arrives before the output until there is some, and now and
            # then this OpenSim never answers one it held (9 of 1,500 with the processor busy, each a 30 s timeout here;
            # 2026-11-09). After the nap a quick command's output is all there and the read comes straight back (none
            # of 1,000 stalled, every one done in its first read).
            # A command slower than the naps does get a read held, so one that times out is asked again; and no prompt
            # after two minutes is an error, not an answer: a caller reading "no such line" out of half the output
            # would take a logged-in account for a free one.
            nap, end = 0.1, time.time() + 120
            while True:
                if time.time() >= end:
                    raise TimeoutError(f"the grid's console didn't ask for input again within 120 s of {c!r} "
                                       "(wait=SECONDS for a command that doesn't)")
                time.sleep(nap)
                try:
                    got = list(ET.fromstring(post(f"/ReadResponses/{sid}/", ID=sid)).iter("Line"))
                except TimeoutError:
                    continue
                lines += [(l.text or "") for l in got]
                if any(l.get("Prompt") == "true" for l in got):
                    break
                nap = min(nap * 2, 1.0)
        return lines
    finally:
        post("/CloseSession/", ID=sid)


def start(timeout=180):
    if ready():
        return True
    # under a keeper of its own (keep(), below), which stays to write down how the grid ended
    detached([sys.executable, str(Path(__file__).resolve()), "keep"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    end = time.time() + timeout
    while time.time() < end:
        if ready():
            if why := warm():
                print(f"the grid is up, but its warm-up login went wrong: {why}", file=sys.stderr)
            return True
        time.sleep(2)
    return False


# --- how the grid ended -------------------------------------------------------------------------------------------
# The grid's process went away under a full Access run (2026-11-09, an hour in) with nothing to say why: OpenSim.log
# and console.log just stop, and Windows had no record. That silence doesn't tell a kill from a crash. Whatever Claude
# Code starts inherits its error mode (SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX), under which Windows Error
# Reporting records nothing for a crashed process: no Application event, no dump. And .NET itself only writes to stderr
# for what it sees (an unhandled exception, a stack overflow, FailFast, an access violation under a managed thread).
# Tried on .NET 8 as the grid is started: a crash on a native library's own thread, a native abort(), heap corruption
# and a native exit() all ended the process with nothing on stderr and nothing in the event log. So the grid now runs
# without SEM_NOGPFAULTERRORBOX (a crash gets its Application event 1000, with the module and offset, and a dump
# where Windows keeps them), under a keeper that waits for it and writes its exit code to ends.log: a crash, a kill
# and a shutdown each have their own. (Claude Fable 5.2, 2026-11-10.)

SEM_FAILCRITICALERRORS = 1
ENDS = GRID / "ends.log"
EXIT_CODES = {
    0: "its own shutdown (the console's quit)",
    1: "ended from outside, most likely: taskkill /F, Python's kill() and Java's destroyForcibly() end a process with 1 "
       "(a native library's exit(1) would look the same)",
    0xFFFFFFFF: "ended from outside: .NET's Process.Kill and PowerShell's Stop-Process end a process with -1",
    0xC0000005: "an access violation inside it",
    0xC0000409: "a fast fail inside it (a native library's abort(), a crash on a native library's own thread, a "
                "stack buffer overrun; two copies of native SQLite in one process end this way)",
    0xC0000374: "heap corruption inside it (a native library's)",
    0xC00000FD: "a stack overflow inside it",
    0xE0434352: "an unhandled .NET exception (console.log has it)",
    0x80131623: ".NET's FailFast (console.log has it)",
    0x40010004: "ended by Windows at sign-out or shutdown",
    0xC000013A: "Ctrl+C, or its console closed",
}


def _note_end(text):
    with open(ENDS, "a", encoding="utf-8") as f:
        f.write(time.strftime("%Y-%m-%d %H:%M:%S ") + text + "\n")


def _powershell(command, timeout=60):
    try:
        r = subprocess.run(["powershell", "-NoProfile", "-Command", command], capture_output=True, timeout=timeout,
                           creationflags=0x08000000)
        return r.stdout.decode("utf-8", errors="replace")
    except (OSError, subprocess.TimeoutExpired):
        return ""


def keep():
    """Starts the grid and waits for it to end (`grid.py keep`, which start() runs detached; nobody else needs to).
    ends.log gets a line when it starts and one when it ends, with how long it was up, its exit code and what that
    code means. For anything but a shutdown of its own it also keeps, in local/grid/ends/: every process running at
    that moment with its parent, start time and command line (whoever ended it from outside is often still there, or
    its parent is), and Windows' dump of the crash where there is one, with the Application event's module and offset
    in the line. A grid gone with no line after its "started" means this keeper was ended too: something outside
    took both."""
    import ctypes
    began = time.time()
    # the grid inherits this process's error mode: still no dialog for a critical error (a drive not ready, a bad
    # image), but without SEM_NOGPFAULTERRORBOX, which is what keeps Windows from recording a crash
    ctypes.windll.kernel32.SetErrorMode(SEM_FAILCRITICALERRORS)
    with open(GRID / "console.log", "a") as log:
        p = detached([str(DOTNET), "OpenSim.dll", "-console=rest"], cwd=BIN, stdout=log, stderr=log)
    (GRID / "grid.pid").write_text(str(p.pid))
    _note_end(f"started, pid {p.pid} (its keeper {os.getpid()})")
    code = p.wait() & 0xFFFFFFFF
    stamp = time.strftime("%Y-%m-%d-%H%M%S")
    up = int(time.time() - began)
    crash = code >= 0x80000000
    what = EXIT_CODES.get(code) or ("a crash inside it" if crash else "an exit code OpenSim or a library chose")
    # (gone at: when the process was gone. A crash happened some seconds sooner, while Windows wrote it up; the
    # Application event has that moment)
    line = (f"ended, pid {p.pid}, gone at {time.strftime('%H:%M:%S')}, up {up // 3600} h {up % 3600 // 60} min {up % 60} s: "
            f"exit code 0x{code:X}, {what}")
    if code == 0:
        _note_end(line)
        return
    kept = GRID / "ends"
    kept.mkdir(exist_ok=True)
    running = _powershell("Get-CimInstance Win32_Process | Sort-Object CreationDate | ForEach-Object { '{0:HH:mm:ss} {1} "
                          "(parent {2}) {3}: {4}' -f $_.CreationDate, $_.ProcessId, $_.ParentProcessId, $_.Name, $_.CommandLine }")
    if running:
        (kept / f"{stamp}-running.txt").write_text("\n".join(l[:500] for l in running.splitlines()), encoding="utf-8")
        line += f"; what was running then: ends/{stamp}-running.txt"
    if crash:
        # (Windows writes the dump before the process is gone; a few seconds' grace for the copy to be whole)
        dump = Path(os.environ["LOCALAPPDATA"]) / "CrashDumps" / f"dotnet.exe.{p.pid}.dmp"
        end = time.time() + 10
        while time.time() < end and not dump.exists():
            time.sleep(1)
        if dump.exists():
            import shutil
            time.sleep(2)
            try:
                shutil.copyfile(dump, kept / f"{stamp}-dotnet.{p.pid}.dmp")
                line += f"; Windows' dump: ends/{stamp}-dotnet.{p.pid}.dmp (the faulting thread's stack: cdbX64 -z FILE -c \".ecxr; k; q\")"
            except OSError as e:
                line += f"; Windows' dump at {dump} (not copied: {e})"
        else:
            line += "; no dump from Windows (it keeps one where the registry has Windows Error Reporting's LocalDumps key)"
        event = _powershell("Get-WinEvent -FilterHashtable @{LogName='Application';Id=1000;StartTime=(Get-Date).AddMinutes(-3)} "
                            "-ErrorAction SilentlyContinue | ForEach-Object { $_.Message -replace '\\s+', ' ' }")
        for m in event.splitlines():
            pid = re.search(r"Faulting process id: (0x[0-9a-fA-F]+)", m)
            if pid and int(pid[1], 16) == p.pid:
                where = re.search(r"Faulting module name: ([^,]+).*?Fault offset: (0x[0-9a-fA-F]+)", m)
                line += f"; Windows' Application log (event 1000): in {where[1]} at {where[2]}" if where else f"; Windows: {m[:300]}"
                break
        else:
            line += "; nothing in Windows' Application log for it"
    _note_end(line)


def how_ended(wait=20):
    """What ends.log says of a grid found down, as a sentence for a tool to print: its last end, or, where the last
    line is a start, that the keeper went too (waiting up to wait seconds for a keeper still writing it down)."""
    def last():
        try:
            lines = ENDS.read_text(encoding="utf-8").splitlines()
        except OSError:
            return None
        return lines[-1] if lines else None

    line = last()
    if line is None:
        return "nothing in ends.log (a grid started before 2026-11-10 had no keeper)"
    end = time.time() + wait
    while keeper := re.search(r" started, pid (\d+) \(its keeper (\d+)\)", line):
        r = subprocess.run(["tasklist", "/FI", f"PID eq {keeper[2]}", "/NH", "/FO", "CSV"], capture_output=True, text=True,
                           creationflags=0x08000000)
        if f'"{keeper[2]}"' not in r.stdout:
            return f"ends.log has its start and no end ({line}): its keeper went with it, so something outside ended both"
        if time.time() >= end:
            return (f"ends.log has its start and no end yet ({line}), and its keeper is still there: the grid's "
                    f"process {keeper[1]} hasn't ended (not answering?), or the keeper is still writing it down")
        time.sleep(1)
        line = last()
    return "ends.log: " + line


def login(first, last, pw="sojourn-local", start="last", timeout=30):
    """The login a viewer makes (login_to_simulator) with no viewer behind it: the grid's answer, 'login' in it 'true'
    when the account was let in. Nothing connects to the region, so the avatar never appears there, but the grid has
    the account as online (its presence, GridUser's Online, a circuit the region waits on) until logout(answer)."""
    import hashlib
    import xmlrpc.client
    ask = {"first": first, "last": last, "passwd": "$1$" + hashlib.md5(pw.encode()).hexdigest(), "start": start,
           "channel": "grid.py", "version": "1.0", "platform": "Win", "mac": "0" * 32, "id0": "0" * 32,
           "agree_to_tos": "true", "read_critical": "true", "options": []}
    req = urllib.request.Request(URL + "/", data=xmlrpc.client.dumps((ask,), "login_to_simulator").encode(),
                                 headers={"Content-Type": "text/xml"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return xmlrpc.client.loads(r.read())[0][0]


def logout(answer, timeout=20):
    """Logs a login() out as a viewer would; None, or what went unanswered. The grid only logs out an avatar that
    arrived (its presence and GridUser's Online are cleared when a root agent's connection closes), so this is a
    viewer's first and last packets to the region: UseCircuitCode, CompleteAgentMovement, and once the region says
    the arrival is complete, LogoutRequest, until the console's users no longer list the avatar. It is in the region
    for a moment between the last two."""
    import socket
    import struct
    agent, session = uuid.UUID(answer["agent_id"]).bytes, uuid.UUID(answer["session_id"]).bytes
    code = struct.pack("<I", int(answer["circuit_code"]))
    sim = (answer["sim_ip"], int(answer["sim_port"]))
    USE_CIRCUIT_CODE, COMPLETE_AGENT_MOVEMENT, AGENT_MOVEMENT_COMPLETE, LOGOUT_REQUEST = 3, 249, 250, 252
    sent = 0

    def send(number, body):
        nonlocal sent
        sent += 1   # (reliable, sequence number, no extra header; a low-frequency message's number)
        so.sendto(struct.pack(">BIB", 0x40, sent, 0) + struct.pack(">HH", 0xFFFF, number) + body, sim)

    def got(number, seconds, again):
        """Whether the region sent that message within seconds, our own sent again each second it hasn't (a number
        of None: anything at all). What it sends is never acknowledged: it resends until the logout, no harm."""
        end = time.time() + seconds
        while time.time() < end:
            try:
                data = so.recv(4096)
            except socket.timeout:
                again()
                continue
            except OSError:   # (Windows reports a closed port as a reset)
                return False
            head = data[6 + data[5]:][:8]
            if data[0] & 0x80:   # zero-coded: a zero byte is followed by how many zeros it stands for
                plain, i = b"", 0
                while i < len(head) - 1 and len(plain) < 4:
                    plain, i = (plain + bytes(head[i + 1]), i + 2) if head[i] == 0 else (plain + head[i:i + 1], i + 1)
                head = plain
            if number is None or head[:4] == struct.pack(">HH", 0xFFFF, number):
                return True
        return False

    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as so:
        so.settimeout(1)
        use = lambda: send(USE_CIRCUIT_CODE, code + session + agent)
        use()
        if not got(None, timeout, use):
            return "the region didn't answer the circuit"
        send(COMPLETE_AGENT_MOVEMENT, agent + session + code)
        if not got(AGENT_MOVEMENT_COMPLETE, timeout, lambda: None):   # (not sent twice: the region would arrive it twice)
            return "the region didn't complete the arrival"
        # (its LogoutReply isn't waited for: the region closes the connection as it queues it, and none came out)
        name = re.compile(r"\s*%s\s+%s\s" % tuple(re.escape(answer[k].strip('"')) for k in ("first_name", "last_name")))
        end = time.time() + timeout
        while True:
            send(LOGOUT_REQUEST, agent + session)
            time.sleep(0.05)
            if not any(name.match(l) for l in console("show users")):
                return None
            if time.time() >= end:
                return "the region still has the avatar after its logout request"


WARMUP = ("Grid", "Warmup")


def warm(timeout=60):
    """One whole login by an account of its own, logged out again, before start() says the grid is up; None, or why
    it failed. The login service's tables each read their column names at first use, without a lock: when a grid's
    first logins arrive together, the second reads rows through a list the first is still filling, and fails with "The
    given key 'Created' (user accounts) or 'Name' (avatars) was not present in the dictionary" (every time in three
    weeks of OpenSim.log that the first two logins came within 50 ms of each other, never otherwise). A console
    command doesn't do it: the login service has its own instances of the services. After one login has gone all the
    way through, any number can arrive at once. The logout leaves the grid as any account's visit does: nobody
    online, nothing waiting in the region (a login left standing wasn't said or counted by Sojourn Access's people,
    region, search and friends steps either, but the grid had the account online until it stopped)."""
    import xmlrpc.client
    from xml.parsers.expat import ExpatError
    end = time.time() + timeout
    while True:
        try:
            account(*WARMUP)
            answer = login(*WARMUP)
            if answer.get("login") == "true":
                # (the warm-up is done either way: a logout that failed is said, the login not made again)
                left = logout(answer)
                return left and f"it logged in, but not out ({left}): {' '.join(WARMUP)} may still count as online"
            why = answer.get("message") or str(answer)[:200]
        except (OSError, ET.ParseError, ExpatError, xmlrpc.client.Error) as e:
            why = str(e) or type(e).__name__
        if time.time() >= end:
            return f"{why}; the grid's first logins may fail if two arrive together"
        time.sleep(2)


def stop():
    if ready():
        try:
            console("quit", wait=1)
        except Exception:
            pass


COPY_PORT = 9760   # the second grid's first port (its regions the next three up, its private port nine up)


def copy(name=None, port=COPY_PORT):
    """This grid again in local/NAME, on ports of its own, so two scripted runs can go at once, each with a grid to
    itself. The databases are copied by SQLite's own backup, whole even while this grid is up; the logs stay behind.
    One already there and down is made afresh (its console password a new one)."""
    import shutil
    import sqlite3
    dest = LOCAL / (name or f"{GRID.name}-2")
    if dest == GRID:
        return "a copy needs another name"
    old = _port()
    if not old <= port - 10 and not port + 10 <= old:
        return f"ports {port} up overlap this grid's ({old} up)"
    pid = dest / "grid.pid"
    if pid.exists():
        r = subprocess.run(["tasklist", "/FI", f"PID eq {pid.read_text().strip()}", "/NH"], capture_output=True, text=True,
                           creationflags=0x08000000)
        if "dotnet" in r.stdout:
            return f"{dest.name} is up (SOJOURN_GRID={dest.name} python tools/grid.py stop)"
    if dest.exists():
        if not (dest / "bin" / "OpenSim.dll").exists():
            return f"{dest} is there and isn't a grid"
        shutil.rmtree(dest)
    # (assetcache: 6,000 small files the grid fills again from Asset.db)
    shutil.copytree(BIN, dest / "bin", ignore=lambda d, names: [n for n in names if n.endswith((".db", ".db-journal", ".db-wal", ".db-shm"))
                    or n in ("OpenSim.log", "OpenSimStats.log") or (n == "assetcache" and Path(d) == BIN)])
    for db in BIN.glob("*.db"):
        a, b = sqlite3.connect(f"file:{db.as_posix()}?mode=ro", uri=True, timeout=30), sqlite3.connect(dest / "bin" / db.name)
        a.backup(b)
        a.close()
        b.close()
    for ini in [dest / "bin" / "OpenSim.ini", *(dest / "bin" / "Regions").glob("*.ini"), *(dest / "bin" / "config").glob("*.ini")]:
        raw = ini.read_bytes()
        # (the grid's own ten ports alone; a comment's and Janus's stay)
        new = re.sub(rb"(?<!\d)%d(\d)(?!\d)" % (old // 10), lambda m: str(port // 10).encode() + m[1], raw)
        if new != raw:
            ini.write_bytes(new)
    said = set_console_password(dest / "bin")
    return f"{dest.name}: a copy of {GRID.name} on ports {port} up, {said}; SOJOURN_GRID={dest.name} uses it"


def stop_and_wait():
    """Asks it to quit and waits; one that hasn't gone within a minute is ended (its keeper notes the end, as for any): a
    simulator locked up (2026-12-13, no CPU, the console taking sessions but never answering) heard no quit, so stop
    returned with it still there and start saw it "up"."""
    stop()
    pid = int((GRID / "grid.pid").read_text()) if (GRID / "grid.pid").exists() else 0

    def alive():
        return subprocess.run(["tasklist", "/FI", f"PID eq {pid}"], capture_output=True, text=True).stdout.count("dotnet") > 0

    end = time.time() + 60
    while pid and time.time() < end and alive():
        time.sleep(2)
    if pid and alive():
        print(f"it didn't quit within a minute: ending pid {pid}")
        subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)
        end = time.time() + 20
        while time.time() < end and alive():
            time.sleep(1)


# --- voice: legion-voice-mixer (a Janus plugin speaking SL's WebRTC voice protocol, GPL-3) in Docker Desktop ---

VOICE = LOCAL / "voice-server"
VOICE_INI = BIN / "config" / "os-webrtc-janus.ini"
DOCKER_DESKTOP = Path(r"C:\Program Files\Docker\Docker\Docker Desktop.exe")
JANUS = "http://127.0.0.1:14223/voice"
# OpenSim talks to the mixer through tools/janus_name_proxy.py (its Janus service names the stock AudioBridge plugin);
# the admin API and the media ports go straight to Janus.
COMPOSE = """services:
  janus:
    image: ghcr.io/johnlegionh/legion-voice-mixer:1.2.0
    ports:
      - "127.0.0.1:14225:14225/tcp"
      - "10000-10100:10000-10100/udp"
    env_file: [.env]
    restart: "no"
    logging:
      driver: json-file
      options: {max-size: "10m", max-file: "2"}
  proxy:
    image: ghcr.io/johnlegionh/legion-voice-mixer:1.2.0
    entrypoint: ["python3", "-u", "/proxy.py", "14223", "http://janus:14223"]
    volumes: ["{proxy}:/proxy.py:ro"]
    ports:
      - "127.0.0.1:14223:14223/tcp"
    depends_on: [janus]
    restart: "no"
"""
VOICE_INI_TEXT = """; Written by tools/grid.py voice up. OpenSim reads every .ini in bin/config at start.
[WebRtcVoice]
    Enabled = true
    SpatialVoiceService = WebRtcJanusService.dll:WebRtcJanusService
    NonSpatialVoiceService = WebRtcJanusService.dll:WebRtcJanusService
    WebRtcVoiceServerURI = ${{Const|PrivURL}}:${{Const|PrivatePort}}
    MessageDetails = false
[JanusWebRtcVoice]
    JanusGatewayURI = http://127.0.0.1:14223/voice
    APIToken = {api}
    JanusGatewayAdminURI = http://127.0.0.1:14225/voiceAdmin
    AdminAPIToken = {admin}
    MessageDetails = false
"""
ALLOW_VOICE, USE_ESTATE_VOICE = 1 << 29, 1 << 30   # ParcelFlags


def lan_ip():
    """The address the host's default route uses (no packet is sent). Janus advertises it as its media address:
    Docker Desktop publishes the UDP range on every host interface, and our client's host candidates reach it."""
    import socket
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.connect(("192.0.2.1", 9))
        return s.getsockname()[0]
    finally:
        s.close()


def docker(*args, **kw):
    return subprocess.run(["docker", *args], capture_output=True, text=True, creationflags=BELOW_NORMAL, **kw)


def ensure_docker(timeout=180):
    if docker("info", "--format", "{{.ServerVersion}}").returncode == 0:
        return True
    subprocess.Popen([str(DOCKER_DESKTOP)], creationflags=DETACHED)
    end = time.time() + timeout
    while time.time() < end:
        if docker("info", "--format", "{{.ServerVersion}}").returncode == 0:
            return True
        time.sleep(3)
    return False


def voice_secrets():
    env = VOICE / ".env"
    vals = {}
    if env.exists():
        for line in env.read_text().splitlines():
            if "=" in line and not line.startswith("#"):
                k, v = line.split("=", 1)
                vals[k] = v
    return vals.get("JS_API_SECRET") or os.urandom(32).hex(), vals.get("JS_ADMIN_SECRET") or os.urandom(32).hex()


def janus_up():
    try:
        with urllib.request.urlopen(JANUS + "/info", timeout=3) as r:
            return b"server_info" in r.read()
    except OSError:
        return False


def set_parcel_voice(mode):
    """estate: every parcel on the estate channel; parcel: voice, each parcel its own channel; off: no voice.
    Edits the region database, so the grid must be stopped."""
    import sqlite3
    c = sqlite3.connect(BIN / "OpenSim.db")
    for rid, lid, flags in c.execute("select RegionUUID, LocalLandID, LandFlags from land").fetchall():
        flags &= ~(ALLOW_VOICE | USE_ESTATE_VOICE)
        flags |= {"estate": ALLOW_VOICE | USE_ESTATE_VOICE, "parcel": ALLOW_VOICE, "off": 0}[mode]
        c.execute("update land set LandFlags=? where RegionUUID=? and LocalLandID=?", (flags, rid, lid))
    c.execute("update estate_settings set AllowVoice=1")
    c.commit()
    c.close()


def voice_up():
    if not ensure_docker():
        return "Docker Desktop didn't start"
    VOICE.mkdir(parents=True, exist_ok=True)
    api, admin = voice_secrets()
    ip = lan_ip()
    env = [f"JS_PUBLIC_IP={ip}", "JS_KEEP_PRIVATE_HOST=false", f"JS_API_SECRET={api}", f"JS_ADMIN_SECRET={admin}",
           "JS_RTP_PORT_RANGE=10000-10100", "JS_HTTP_PORT=14223", "JS_ADMIN_PORT=14225", "JS_WS_ENABLED=false",
           "JS_SELFCHECK=off"]
    (VOICE / ".env").write_text("".join(line + chr(10) for line in env))
    (VOICE / "docker-compose.yml").write_text(COMPOSE.replace("{proxy}", (ROOT / "tools" / "janus_name_proxy.py").as_posix()))
    r = docker("compose", "-p", "sojourn-voice", "-f", str(VOICE / "docker-compose.yml"), "up", "-d", cwd=VOICE)
    if r.returncode:
        return "docker compose up failed: " + r.stderr
    end = time.time() + 60
    while time.time() < end and not janus_up():
        time.sleep(1)
    if not janus_up():
        return "the mixer didn't answer on " + JANUS
    ini = VOICE_INI_TEXT.format(api=api, admin=admin)
    if not VOICE_INI.exists() or VOICE_INI.read_text() != ini:
        was_up = ready()
        stop_and_wait()
        VOICE_INI.write_text(ini)
        set_parcel_voice("estate")
        if was_up:
            start()
        return f"voice up (media on {ip}); OpenSim configured" + (" and restarted" if was_up else "")
    return f"voice up (media on {ip})"


def voice_down():
    r = docker("compose", "-p", "sojourn-voice", "-f", str(VOICE / "docker-compose.yml"), "down", cwd=VOICE)
    return "voice down" if r.returncode == 0 else r.stderr


def voice_status():
    if not janus_up():
        return "mixer down"
    return "mixer up" + ("".join(chr(10) + l for l in console("janus list rooms", wait=1)) if ready() else "")


def scene(name):
    """Swap in a saved region database (local/grid/scenes/NAME/OpenSim.db): light is Multitude's Atelier scene as
    built, dense the same with 20 more copies of it spread over the four regions (load oar --merge --displacement)."""
    import shutil
    src = GRID / "scenes" / name / "OpenSim.db"
    if not src.exists():
        return f"no scene {name} (have: {', '.join(p.name for p in (GRID / 'scenes').iterdir())})"
    stop_and_wait()
    shutil.copyfile(src, BIN / "OpenSim.db")
    if VOICE_INI.exists():
        set_parcel_voice("estate")
    return f"scene {name}: " + ("up" if start() else "failed")


def account(first, last, pw="sojourn-local"):
    shown = console(f"show account {first} {last}")
    if any(f"{first} {last}" in l for l in shown) and not any("No user named" in l for l in shown):
        return "exists"
    return "\n".join(console(f"create user {first} {last} {pw} none@localhost {uuid.uuid4()}", wait=2, answers=("",)))


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "status"
    if cmd == "start":
        print("up" if start() else "failed")
    elif cmd == "stop":
        stop_and_wait()   # a plain stop returns while it's still answering, so a start straight after saw it "up"
    elif cmd == "keep":
        keep()
    elif cmd == "console-password":
        if ready():
            print("stop the grid first (python tools/grid.py stop)")
        else:
            print(set_console_password())
    elif cmd == "status":
        up = ready()
        print("up" if up else "down")
        if not up:
            print(how_ended(wait=0))
    elif cmd == "console":
        print("\n".join(console(sys.argv[2], wait=float(sys.argv[3]) if len(sys.argv) > 3 else None)))
    elif cmd == "account":
        print(account(*sys.argv[2:]))
    elif cmd == "copy":
        print(copy(*sys.argv[2:3], **({"port": int(sys.argv[3])} if len(sys.argv) > 3 else {})))
    elif cmd == "scene":
        print(scene(sys.argv[2]))
    elif cmd == "voice":
        sub = sys.argv[2] if len(sys.argv) > 2 else "status"
        if sub == "up":
            print(voice_up())
        elif sub == "down":
            print(voice_down())
        elif sub == "parcels":
            was_up = ready()
            stop_and_wait()
            set_parcel_voice(sys.argv[3])
            print(f"parcels: {sys.argv[3]}" + (("; " + ("up" if start() else "failed")) if was_up else ""))
        else:
            print(voice_status())
