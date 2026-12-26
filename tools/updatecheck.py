"""Sojourn Access's updates checked without its window, a grid or GitHub (docs/access-testing.md > Updates).

  python tools/updatecheck.py            made-up builds of a few files: every way an update can go, about half a minute
  python tools/updatecheck.py OLD.zip NEW.zip [--keep]
        two real packages (tools/access.py package): OLD unpacked, updated to NEW from its zip and .update, and every
        file compared with NEW's; what was downloaded, how long it took and the memory it had
  python tools/updatecheck.py app OLD.zip NEW.zip [--no-grid] [--busy] [--keep]
        the two as a tester has them, on a hidden desktop: OLD unpacked and logged in to the local grid, told of NEW, one
        press, and logged in on NEW (NEW.update beside it, signed with the studio's key); then OLD's folder opened again
        starts NEW, NEW's Go back at the login window, and NEW spoilt gives way to OLD, saying so. --no-grid: the update
        made by tools/updatecheck instead, and only what comes after it. --busy: stopped once on the way, and something half
        written in Say when it's ready, so it waits for the key

tools/updatecheck is Builds.cs and Updater.cs as a console program; the zips and lists are made by tools/access.py's own
zip_stage and update_list, signed with a key made for the run; GitHub is a server on 127.0.0.1, which can drop, cut short,
refuse and change what it sends. Claude Opus 5.6.
"""
import hashlib
import http.server
import json
import os
import random
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import access   # noqa: E402
import package   # noqa: E402

EXE = "SojournAccess.exe"
MZ = b"MZ\x90\0\x03\0\0\0"
failed = []


def check(ok, what, detail=""):
    print(f"{'ok  ' if ok else 'FAIL'} {what}" + (f": {detail}" if detail else ""), flush=True)
    if not ok:
        failed.append(what)
    return ok


# ---- a key of the run's own ----------------------------------------------------------------------------------------------

def make_key():
    r = subprocess.run([str(access.VENV_PY), "-c", package.KEYGEN], capture_output=True, text=True, check=True)
    public, pem = r.stdout.split("\n", 1)

    def sign(f):
        r = subprocess.run([str(access.VENV_PY), "-c", package.SIGN, str(f)], input=pem.encode(), capture_output=True, check=True)
        Path(f"{f}.sig").write_bytes(r.stdout)
    return public, sign


# ---- GitHub ----------------------------------------------------------------------------------------------------------------

class Feed(http.server.ThreadingHTTPServer):
    """releases/latest and the files of a folder, by range. faults: a function of (name, start, body) that may return other
    bytes, or raise Cut(n) to drop the connection after n bytes. sent counts the zip's bytes."""
    daemon_threads = True

    def __init__(self, folder):
        super().__init__(("127.0.0.1", 0), Handler)
        self.folder, self.version, self.assets, self.faults, self.sent, self.ranges = folder, None, [], None, 0, True
        self.url = f"http://127.0.0.1:{self.server_address[1]}"
        threading.Thread(target=self.serve_forever, daemon=True).start()

    def handle_error(self, request, address):   # (a client that was killed)
        pass


class Cut(Exception):
    pass


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def do_GET(self):
        feed, name = self.server, self.path.rsplit("/", 1)[-1]
        if name == "latest":
            return self.send(200, json.dumps({"tag_name": f"v{feed.version}", "html_url": f"{feed.url}/page", "assets": [
                {"name": a, "browser_download_url": f"{feed.url}/{a}"} for a in feed.assets]}).encode())
        f = feed.folder / name
        if not f.exists():
            return self.send(404, b"")
        size, start, end = f.stat().st_size, 0, f.stat().st_size - 1
        m = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", "")) if feed.ranges else None
        if m:
            start, end = int(m[1]), min(int(m[2]), size - 1)
        with open(f, "rb") as h:
            h.seek(start)
            body = h.read(end - start + 1)
        cut = None
        if feed.faults:
            try:
                body = feed.faults(name, start, body) or body
            except Cut as c:
                cut = c.args[0]
        if name.endswith(".zip"):
            feed.sent += len(body) if cut is None else cut
        self.send(206 if m else 200, body, {"Content-Range": f"bytes {start}-{end}/{size}"} if m else {}, cut)

    def send(self, status, body, headers=None, cut=None):
        self.send_response(status)
        for k, v in {"Content-Length": str(len(body)), **(headers or {})}.items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body if cut is None else body[:cut])
        if cut is not None:
            self.wfile.flush()
            self.connection.close()
            self.close_connection = True


# ---- builds ----------------------------------------------------------------------------------------------------------------

def tree(folder):
    return {f.relative_to(folder).as_posix(): hashlib.sha256(f.read_bytes()).hexdigest() for f in folder.rglob("*") if f.is_file()}


def fake_build(n, seed=1):
    """A build's files: an exe of a few 'libraries', one of which changes with n, and files that stay, change, come and go."""
    r = random.Random(seed)
    libs = [MZ + r.randbytes(s) for s in (900, 3_000_000, 70_000, (1 << 20) - 8, 1 << 20, 5)]
    libs[2] = MZ + random.Random(n).randbytes(60_000 + 1000 * n)   # (another length: what follows moves)
    return {EXE: b"".join(libs) + b"tail", "same.dll": r.randbytes(400_000), "sub/same.txt": b"the same\n" * 1000, "empty.txt": b"",
            "d" * 90 + "/" + "e" * 90 + "/deep.txt": b"past 260 characters, where it goes\n", f"only{n}.txt": b"x" * n, "changes.dll": random.Random(n * 7).randbytes(300_000), "Sub Folder/ch\u00e4nges.txt": f"build {n}\n".encode() * 500}


def write(files, folder):
    for path, data in files.items():
        f = folder / path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_bytes(data)


def release(feed, version, files, sign, work):
    stage = work / f"stage-{version}"
    write(files, stage)
    zipped = feed.folder / f"SojournAccess-{version}-win-x64.zip"
    parts = access.zip_stage(stage, zipped, f"Sojourn Access {version}")
    listed = access.update_list(zipped, version, parts, sign)
    with zipfile.ZipFile(zipped) as z:
        check(z.testzip() is None and {i.filename.split("/", 1)[1]: hashlib.sha256(z.read(i)).hexdigest() for i in z.infolist()} == tree(stage),
              f"{version}'s zip, its exe in {len(parts[EXE])} pieces, unzips as any does")
    if shutil.which("tar"):   # (Windows' own reads zips: a reader that isn't Python's)
        out = work / f"tar-{version}"
        out.mkdir()
        subprocess.run([r"C:\Windows\System32\tar.exe", "-xf", str(zipped), "-C", str(out)], check=True)
        check((out / f"Sojourn Access {version}" / EXE).read_bytes() == files[EXE], "and by Windows' own tar")
    publish(feed, version)
    return zipped, listed


def publish(feed, version):
    feed.version, feed.assets = version, [f"SojournAccess-{version}-win-x64.zip", f"SojournAccess-{version}-win-x64.update"]


class Pc:
    """A tester's: the data folder, and the build that's running."""

    def __init__(self, dll, data, folder, version, feed, key):
        self.dll, self.data, self.folder, self.version, self.feed, self.key = dll, data, folder, version, feed, key

    def args(self, *a):
        return [str(package.DOTNET), str(self.dll), str(self.data), str(self.folder), self.version, *a]

    def do(self, *a):
        r = subprocess.run(self.args(*a), capture_output=True, text=True, encoding="utf-8", errors="replace")
        return r.returncode, (r.stdout + r.stderr).strip()

    def update(self):
        return self.do("update", f"{self.feed.url}/latest", *([self.key] if self.key else []))

    def as_build(self, folder, version):
        return Pc(self.dll, self.data, Path(folder), version, self.feed, self.key)

    def starts(self):
        out = self.do("start")[1]
        return None if out == "me" else Path(out)

    @property
    def state(self):
        f = self.data / "builds" / "state.json"
        return json.loads(f.read_text(encoding="utf-8")) if f.exists() else {}


def last(out):
    return next((l for l in reversed(out.splitlines()) if not l.startswith("at ")), "")


# ---- the checks --------------------------------------------------------------------------------------------------------------

def made_up(work, dll):
    key, sign = make_key()
    feed = Feed(work / "feed")
    feed.folder.mkdir()
    builds = {n: fake_build(n) for n in (1, 2, 3, 4)}
    unzipped = work / "Downloads" / "Sojourn Access 0.1.0.1"
    write(builds[1], unzipped)
    was = tree(unzipped)
    pc = Pc(dll, work / "data", unzipped, "0.1.0.1", feed, key)
    zipped, listed = release(feed, "0.1.0.2", builds[2], sign, work)
    good = listed.read_bytes()

    print("-- refused, each leaving the build she has as the one that runs")
    listed.write_bytes(good[:-20] + bytes([good[-20] ^ 1]) + good[-19:])
    rc, out = pc.update()
    check(rc and "isn't signed by Studio Quire" in out and pc.starts() is None and not feed.sent, "a list with one bit changed", last(out))
    other = make_key()[1]
    access.update_list(zipped, "0.1.0.2", {}, other)
    rc, out = pc.update()
    check(rc and "isn't signed by Studio Quire" in out, "a list signed by someone else", last(out))
    listed.write_bytes(good)
    # an older release's own list, signed, put up as a newer one
    feed.version = "0.1.0.9"
    feed.assets = ["SojournAccess-0.1.0.9-win-x64.update"]
    (feed.folder / feed.assets[0]).write_bytes(good)
    rc, out = pc.update()
    check(rc and "for another build" in out, "another build's signed list", last(out))
    publish(feed, "0.1.0.2")
    feed.faults = lambda name, start, body: bytes([body[0] ^ 0xFF]) + body[1:] if name.endswith(".zip") else None
    rc, out = pc.update()
    check(rc and "isn't what Studio Quire published" in out and pc.starts() is None, "a zip that isn't the one signed for", last(out))
    feed.faults = None
    feed.ranges = False
    rc, out = pc.update()
    check(rc and "won't send part of a file" in out and pc.starts() is None, "a server that won't send ranges", last(out))
    feed.ranges = True
    feed.assets.pop(0)
    rc, out = pc.update()
    check(rc and "aren't all on GitHub yet" in out, "a release whose zip isn't up yet", last(out))
    publish(feed, "0.1.0.2")

    print("-- an update through dropped connections")
    drops = iter([0, 5000, 40_000])

    def dropping(name, start, body):
        if name.endswith(".zip") and (n := next(drops, None)) is not None:
            raise Cut(min(n, len(body) - 1))
    feed.faults, feed.sent = dropping, 0
    rc, out = pc.update()
    feed.faults = None
    size = int(re.search(r"to download (\d+)", out)[1]) if "to download" in out else 0
    one = work / "data" / "builds" / "1"
    check(rc == 0 and pc.starts() == one, "made, and the one that starts", last(out))
    check(tree(one) == {k: hashlib.sha256(v).hexdigest() for k, v in builds[2].items()}, "every file as published, and no others")
    check(feed.sent == size < zipped.stat().st_size / 2, "each byte fetched once, over three drops", f"{feed.sent:,} of the zip's {zipped.stat().st_size:,}")
    check(tree(unzipped) == was, "the folder she unzipped untouched")
    check(all(os.path.samefile(one / p, unzipped / p) for p in ("same.dll", "d" * 90 + "/" + "e" * 90 + "/deep.txt")) and "(0 bytes of them copied" in out,
          "what's the same is the same file on the disk, a path past 260 characters too", f"{len(str(one / ('d' * 90) / ('e' * 90) / 'deep.txt'))}")
    check(sorted(p.name for p in (work / "data" / "builds").iterdir()) == ["1", "1.json", "state.json"], "nothing left over")

    print("-- starting")
    new = pc.as_build(one, "0.1.0.2")
    check(new.starts() is None, "the new build runs itself")
    pc.do("trying")
    new.do("up")
    check(pc.state["Tries"] == 0 and pc.starts() == one, "up once: kept")
    pc.do("trying"), pc.do("trying")
    check(pc.starts() is None and pc.state["Failed"] == "0.1.0.2" and Path(pc.state["Use"]["Folder"]) == unzipped,
          "twice not as far as its login window: the one before it runs", str({k: pc.state[k] for k in ("Skip", "Failed")}))
    check(new.starts() == unzipped, "and runs from the given-up build's own folder too")
    rc, out = pc.update()
    check(rc == 0 and "to download 0" not in out and pc.starts() == one and pc.state["Skip"] is None, "got again when asked, its files not taken on trust", last(out))
    new.do("up"), new.do("back")
    check(pc.starts() is None and new.starts() == unzipped, "Go back: the build before, whichever is opened")
    pc.update(), new.do("up")
    by_hand = work / "Downloads" / "Sojourn Access 0.1.0.3"
    write(builds[3], by_hand)
    hand = pc.as_build(by_hand, "0.1.0.3")
    check(hand.starts() is None, "a newer build unzipped by hand runs itself")
    hand.do("up")
    check(pc.starts() == by_hand and new.starts() == by_hand, "and from then on the older ones start it")
    shutil.rmtree(by_hand)
    check(pc.starts() is None, "its folder deleted: the one opened runs")
    (work / "data" / "builds" / "state.json").write_bytes(b"\0" * 300)
    check(pc.starts() is None, "state.json unreadable (zeros, as a power cut leaves): the one opened runs")

    print("-- the next updates, killed at every stage")
    (work / "data" / "builds" / "state.json").unlink()
    pc.update(), new.do("up")
    release(feed, "0.1.0.3", builds[3], sign, work)
    feed.faults = lambda name, start, body: time.sleep(0.12)
    want = {k: hashlib.sha256(v).hexdigest() for k, v in builds[3].items()}
    two, kills, stages = work / "data" / "builds" / "2", 0, set()
    for delay in [0.03 * i for i in range(4, 60)]:
        p = subprocess.Popen(new.args("update", f"{feed.url}/latest", key), stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        try:
            p.wait(delay)
        except subprocess.TimeoutExpired:
            p.kill()
            kills += 1
        p.communicate()
        left = {f.name.split(".")[-1] for f in (work / "data" / "builds").iterdir()} | ({"2 with files"} if two.exists() and any(two.iterdir()) else set())
        stages.add(" ".join(sorted(left - {"1", "json"})))
        start = new.starts()
        if start is not None and tree(start) != want or start is None and tree(one) != {k: hashlib.sha256(v).hexdigest() for k, v in builds[2].items()}:
            check(False, f"killed after {delay:.2f} s: what starts isn't whole")
            break
        if start is not None and p.returncode == 0:
            break
        if start is not None:
            (work / "data" / "builds" / "state.json").write_text(json.dumps({"Use": {"Version": "0.1.0.2", "Folder": str(one)}}))
    feed.faults = None
    check(kills > 3, f"killed {kills} times, whatever starts was whole each time", " | ".join(sorted(stages)))
    rc, out = new.update()
    check(rc == 0 and new.starts() == two and tree(two) == want, "then made whole", last(out))
    third = pc.as_build(two, "0.1.0.3")
    third.do("up")
    release(feed, "0.1.0.4", builds[4], sign, work)
    before = tree(one)
    feed.faults = lambda name, start, body: time.sleep(0.3)
    p = subprocess.Popen(third.args("update", f"{feed.url}/latest", key), stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    time.sleep(1.2)
    p.kill()
    p.communicate()
    feed.faults = None
    back = json.loads((work / "data" / "builds" / "state.json").read_bytes()).get("Before") or {}
    check(third.starts() is None and back.get("Version") == "0.1.0.2" and tree(one) == before, "stopped on the way: the build Go back goes to is still there, whole", str(back))
    rc, out = third.update()
    three = work / "data" / "builds" / "3"
    want4 = {k: hashlib.sha256(v).hexdigest() for k, v in builds[4].items()}
    check(rc == 0 and third.starts() == three and tree(three) == want4, "the one after, in a third folder", last(out))
    fourth = pc.as_build(three, "0.1.0.4")
    fourth.do("up")
    release(feed, "0.1.0.5", builds[4], sign, work)
    rc, out = fourth.update()
    check(rc == 0 and fourth.starts() == one and tree(one) == want4, "and the next where the first was, only what's listed left there", last(out))
    check(tree(two) == want, "and what it was linked from is untouched")
    check(tree(unzipped) == was, "as is the folder she unzipped")
    feed.shutdown()


def real(work, dll, old, new):
    key, sign = make_key()
    feed = Feed(work / "feed")
    feed.folder.mkdir()
    version = lambda z: re.search(r"SojournAccess-(0\.1\.0\.\d+)", z.name)[1]
    with zipfile.ZipFile(old) as z:
        z.extractall(work / "Downloads")
    unzipped = next((work / "Downloads").iterdir())
    # the zip made again from what it unpacks to, its exe in pieces (one from before 2026-12-25 isn't), and listed
    with zipfile.ZipFile(new) as z:
        z.extractall(work / "stage")
    stage = next((work / "stage").iterdir())
    zipped = feed.folder / f"SojournAccess-{version(new)}-win-x64.zip"
    t0 = time.time()
    parts = access.zip_stage(stage, zipped, stage.name)
    listed = access.update_list(zipped, version(new), parts, sign)
    print(f"     {zipped.stat().st_size:,} bytes against {new.stat().st_size:,}; its list {listed.stat().st_size:,}; {time.time() - t0:.0f} s to make")
    publish(feed, version(new))
    pc = Pc(dll, work / "data", unzipped, version(old), feed, key)
    for go in ("the first update, every file read", "again into another folder, the record of the last one trusted"):
        feed.sent, t0 = 0, time.time()
        rc, out = pc.update()
        check(rc == 0, go, f"{time.time() - t0:.0f} s, {feed.sent:,} bytes fetched; {last(out)}")
        print("\n".join(f"     {l}" for l in out.splitlines() if l.startswith("update:")))
        if rc:
            break
        folder = pc.starts()
        t = tree(stage)
        check(tree(folder) == t, f"all {len(t)} files as the zip has them")
        # (as if the build it made were an older one: it takes no files but its own)
        pc = pc.as_build(folder, version(old))
    feed.shutdown()


# ---- the app -----------------------------------------------------------------------------------------------------------------

def in_the_app(work, dll, old, new, grid_up, busy=False):
    """OLD and NEW as access.py package made them."""
    from access import alive, find, focus_label, key, kill, label, launch_hidden_on, mark, port_free, say_in_app, u, wait, wait_focus
    version = lambda z: re.search(r"SojournAccess-(0\.1\.0\.\d+)", z.name)[1]
    was, now = version(old), version(new)
    access.Q_PORT, access.API_PORT, access.EVENTS = access.CHECK_Q_PORT, access.CHECK_API_PORT, work / "events.jsonl"
    if not check(port_free(access.Q_PORT) and port_free(access.API_PORT), "the package check's ports are free"):
        return
    run = access.Run()
    run.failed = failed
    feed = Feed(work / "feed")
    feed.folder.mkdir()
    os.link(new, feed.folder / new.name) if Path(new).drive == Path(feed.folder).drive else shutil.copy2(new, feed.folder)
    listed = f"SojournAccess-{now}-win-x64.update"
    shutil.copy2(new.with_suffix(".update"), feed.folder / listed)
    feed.version, feed.assets = now, [new.name, listed]
    with zipfile.ZipFile(old) as z:
        z.extractall(work / "Downloads")
    folder = next((work / "Downloads").iterdir())
    data = work / "LocalAppData" / "Sojourn Access"
    temp = work / "temp"
    for d in (data, temp):
        d.mkdir(parents=True)
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "SOJOURN_", "ACCESS_"))}
    env["SOJOURN_TEST_START_PATIENCE"] = "45000"   # a start that hangs is ended after this, not five minutes
    env.update(TEMP=str(temp), TMP=str(temp), LOCALAPPDATA=str(data.parent), SOJOURN_TEST_INPUT="keys", SOJOURN_TEST_NO_CLIPBOARD="1", SOJOURN_TEST_NO_NVDA="1",
               SOJOURN_VOICE_OUT_FILE=str(work / "heard.wav"), SOJOURN_VOICE_MIC_FILE="none", SOJOURN_UPDATE_FEED=f"{feed.url}/latest")
    common = ["--local", "--user", " ".join(access.CHECK_ACCOUNT), "--reader", "on", "--no-voice", "--base", data, "--port", access.CHECK_API_PORT]
    pc = Pc(dll, data, folder, was, feed, None)
    slot = data / "builds" / "1"

    def ours():
        """Our SojournAccess.exe processes: {pid: the folder it runs from}."""
        import psutil
        out = {}
        for p in psutil.process_iter(["pid", "name"]):
            try:
                if (p.info["name"] or "").lower() == "sojournaccess.exe" and work in Path(p.exe()).parents:
                    out[p.info["pid"]] = Path(p.exe()).parent
            except psutil.Error:
                pass
        return out

    def window(where, words, secs=90):
        """The pid of the app running from this folder once it has a window whose title has the words."""
        return wait(lambda: next((p for p, f in ours().items() if f == where and words in u(f"windows {p}")), None), secs, 0.3)

    def watch(pid):
        access.APP_PID = pid
        u(f"watch {pid}")

    def opened(exe, *extra):
        return launch_hidden_on(access.CHECK_DESKTOP, [exe, *common, *extra], env=env, cwd=Path(exe).parent)

    def closed():
        for p in ours():
            u(f"close {p}")
        if wait(lambda: not ours(), 30) is None:
            for p in ours():
                kill(p)

    server = launch_hidden_on(access.CHECK_DESKTOP, [access.QUIREUIA, "serve", "--port", access.Q_PORT, "--log", access.EVENTS])
    try:
        wait(lambda: u("help", timeout=5), 20)
        wait(lambda: any(e.get("kind") == "listening" and e.get("text") == "com notification" for e in access.events()), 15, 0.5)
        if grid_up:
            import grid
            grid.account(*access.CHECK_ACCOUNT, access.PASSWORD)
            print(f"-- {was}, logged in, told of {now}, and one press")
            opened(folder / EXE, "--password", access.PASSWORD, "--start", "uri:%s&%d&%d&%d" % (access.REGION, *access.TESTER_START), "--autologin")
            pid = window(folder, "Access: Package Tester", 120)
            if not check(pid, f"{was} logged in"):
                return
            watch(pid)
            m = 0
            run.expect("the newer build is said, and its key", [f"and {now} is out", "Control+Shift+U gets it and starts it"], m, 40)
            try:
                u(f"activate {pid}")
            except access.ToolError as e:
                print(f"     (activate: {e})")
            wait_focus(lambda d: d["id"] == "chatInput", 10)
            m, t0 = mark(), time.time()
            key("ctrl+shift+u")
            run.expect("the press starts it, and what will happen is said", [f"Getting Sojourn Access {now}", "logged in where you were"], m, 5)
            time.sleep(1)
            m2 = mark()
            key("ctrl+shift+u")
            run.expect("the key again says how far it is", ["The new build:", "//update stop"], m2, 5)
            if busy:   # (stopped while it's still checking files: the download may take a second)
                m = mark()
                say_in_app("//update stop")
                run.expect("//update stop stops it", ["Stopped. You're still on " + was], m, 15)
                key("ctrl+shift+u")
            run.expect("how much there is to download is said", ["MB to download"], m, 300)
            if busy:
                access.type_text("half a thought", "id=chatInput")
                run.expect("ready, it waits and says why", [f"{now} is ready, and waits because you're writing"], m, 300)
                time.sleep(6)
                check(alive(pid) and access.value_of("id=chatInput") == "half a thought", "and is still there, the words too")
                key("ctrl+shift+u")
                run.expect("the key starts it", [f"Logging out and starting Sojourn Access {now}."], m, 10)
            else:
                run.expect("ready, and restarting is said", [f"{now} is ready. Logging out and starting it now."], m, 300)
            t1 = time.time()
            u("watch 0")
            starting = wait(lambda: next((w for p in ours() for w in u(f"windows {p}").splitlines() if "Starting Sojourn Access" in w), None), 30, 0.05)
            check(starting, "a window says it's starting meanwhile", str(starting))
            print(f"     ready {t1 - t0:.0f} s after the press; {feed.sent:,} bytes of the zip fetched")
            pid2 = window(slot, "Access: Package Tester", 150)
            t2 = time.time()
            if not check(pid2, f"{now} logged in, by itself", f"{t2 - t1:.0f} s from ready to in world, {t2 - t0:.0f} s from the press"):
                print(f"     processes: {ours()}; windows: {[u(f'windows {p}') for p in ours()]}")
                return
            check(wait(lambda: len(ours()) == 1, 20), "the old one and the one that started it have ended", str(ours()))
            said = [e.get("text") or "" for e in access.said_since(m)]
            print("     all it said on the way: " + " | ".join(said))
            watch(pid2)
            check(wait_focus(lambda d: d["id"] == "chatInput", 15), "the focus is in the Say box", focus_label())
            run.expect("which build she's on now is said", [f"You're on Sojourn Access {now} now", "Go back to " + was], m, 30)
            m = mark()
            say_in_app("//status")
            wait(lambda: access.said_since(m), 5)
            here = " ".join(e.get("text") or "" for e in access.said_since(m))
            check(access.REGION in here, "where she was", here[:160])
            import psutil
            leaks = [p.pid for p in [psutil.Process(pid2), *psutil.Process(pid2).children(recursive=True)] if any(k in p.environ() for k in ("SOJOURN_LOGIN_AGAIN", "SOJOURN_STARTED_BY"))
                     and p.pid != pid2]
            check(not leaks and access.PASSWORD not in " ".join(psutil.Process(pid2).cmdline()), "the password on no command line, nor handed to what it starts", str(leaks or ""))
            m = mark()
            key("ctrl+shift+u")
            run.expect("the key now says it's the newest", ["You're on the newest", now], m, 20)
            key("alt+h")
            check(access.menu_open(f"Go back to {was}..."), "Help has Go back", focus_label())
            key("esc"), key("esc")
            closed()
            check(not grid.ready() or wait(lambda: not access.online(*access.CHECK_ACCOUNT), 30, 1), "logged out")
        else:
            rc, out = pc.update()
            check(rc == 0, "the update made by tools/updatecheck, signed with the studio's key", last(out))
        with zipfile.ZipFile(new) as z:
            check(access.tree_sums(slot) == access.zip_sums(z, z.namelist()[0].split("/")[0]), f"its folder is {now}'s zip, byte for byte")

        print("-- the folder she unzipped, opened again")
        m = mark()
        first = opened(folder / EXE)
        pid = window(slot, "log in")
        check(pid, f"{was}'s program starts {now}")
        check(wait(lambda: not alive(first), 10), "and ends")
        if not pid:
            return
        watch(pid)
        d = wait_focus(lambda d: d["id"] == "password", 10)
        check(d, "its login window has the focus", label(d) if d else focus_label())
        run.check("with a way back", find("id=goBack"), str([d["name"] for d in find("id=goBack")]))
        check(pc.state["Tries"] == 0, "counted as started")
        u("click id=goBack")
        pid = window(folder, "log in")
        check(pid and wait(lambda: len(ours()) == 1, 10), f"Go back there starts {was}", str(ours()))
        closed()
        opened(folder / EXE)
        check(window(folder, "log in"), f"and {was} it stays", str({k: pc.state[k] for k in ("Skip", "Failed")}))
        closed()

        print(f"-- {now} spoilt")
        rc, out = pc.update()
        check(rc == 0 and pc.starts() == slot, "got again", last(out))
        exe = slot / EXE
        whole = exe.read_bytes()
        for what, bytes_ in (("cut short", whole[:len(whole) // 2]), ("not a program", b"no" * 5000),
                             ("a program that ends with an error at once", Path(r"C:\Windows\System32\where.exe").read_bytes()),
                             ("one that quits as if all were well", Path(r"C:\Windows\System32\winver.exe").read_bytes()),
                             ("one that hangs", Path(r"C:\Windows\System32\cmd.exe").read_bytes())):
            exe.write_bytes(bytes_)
            m = mark()
            u("watch 0")
            opened(folder / EXE)
            pid = window(folder, "log in", 120)
            check(pid and pc.state["Failed"] == now, f"{what}: {was} runs", str({k: pc.state.get(k) for k in ("Skip", "Failed")}))
            if pid:
                texts = wait(lambda: [d["name"] for d in find("id=status") if "didn't start" in d["name"]], 10)
                check(texts, "and says so", str(texts or [d["name"] for d in find("id=status")]))
            closed()
            exe.write_bytes(whole)
            (data / "builds" / "state.json").write_text(json.dumps({"Use": {"Version": now, "Folder": str(slot)}, "Before": {"Version": was, "Folder": str(folder)}}))
        left = [p.name for p in temp.iterdir()]
        print(f"     left in %TEMP%: {left}")
    finally:
        for p in ours():
            kill(p)
        try:
            u("quit", timeout=5)
        except Exception:
            pass
        if wait(lambda: not alive(server), 5) is None:
            kill(server)
        feed.shutdown()


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    zips = [Path(a).resolve() for a in sys.argv[1:] if a.endswith(".zip")]
    if access.dotnet_build(ROOT / "tools" / "updatecheck" / "updatecheck.csproj"):
        return 1
    dll = ROOT / "tools" / "updatecheck" / "bin" / "Release" / "net10.0-windows" / "updatecheck.dll"
    if os.environ.get("SOJOURN_BUILD_ROOT") and (Path(dll.anchor) / dll).exists() is False:
        dll = Path(os.environ["SOJOURN_BUILD_ROOT"]) / "bin" / "updatecheck" / "Release" / "net10.0-windows" / "updatecheck.dll"
    work = Path(tempfile.mkdtemp(prefix="sojourn-updatecheck-"))
    try:
        if "app" in sys.argv[1:2]:
            in_the_app(work, dll, *zips, grid_up="--no-grid" not in sys.argv, busy="--busy" in sys.argv)
        elif zips:
            real(work, dll, *zips)
        else:
            made_up(work, dll)
    finally:
        if "--keep" in sys.argv:
            print(f"     (kept: {work})")
        else:
            shutil.rmtree(work, ignore_errors=True)
    print(f"\n{'all passed' if not failed else 'failed: ' + '; '.join(failed)}")
    return len(failed)


if __name__ == "__main__":
    sys.exit(main())
