"""The client's agent API (loopback HTTP: Tessel's bridge API over the emulated LEAP ops), as the sidecar uses it."""
import json
import urllib.error
import urllib.request


# How long an op that draws pictures may take (the describe tool's look, the look tool's snapshot, a HUD's picture): the
# client bounds its own wait, 26 s on a GPU and up to minutes for a first picture drawn on the processor (a small PC
# without a usable GPU compiles its shaders as it first draws), so this only has to be longer than any of those
PICTURE_WAIT = 330


class ApiError(Exception):
    pass


class Api:
    def __init__(self, base):
        self.base = base.rstrip("/")

    def _req(self, path, body=None, timeout=20):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method="GET" if body is None else "POST",
                                     headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=timeout) as r:
                raw = r.read()
        except urllib.error.HTTPError as e:
            raise ApiError(f"{path}: HTTP {e.code} {e.read()[:200].decode(errors='replace')}") from e
        except OSError as e:
            raise ApiError(f"{path}: {e}") from e
        return json.loads(raw) if raw else None

    def cmd(self, pump, op, wait=15, **args):
        """One op; raises ApiError on {error}. `wait`: how long the API gives it (gated ops wait for the person on
        top of that: two minutes, longer while they read the confirmation's list or answer one before it; giving up here
        takes the question away). An op's own `timeout` argument goes in args."""
        person = 600 if wait >= 15 else 140   # (the quick reads, never gated, notice a client that hangs sooner)
        r = self._req("/cmd", {"pump": pump, "data": {"op": op, **args}, "timeout": wait}, timeout=wait + person)
        if isinstance(r, dict) and r.get("error"):
            raise ApiError(str(r["error"]))
        return r

    def status(self):
        return self._req("/status", timeout=5)

    def events(self, since, wait=0.0):
        return self._req(f"/events?since={since}&wait={wait}", timeout=wait + 10) or []

    def panel(self, **fields):
        try:
            self.cmd("SojournAssistant", "panel", **fields)
        except ApiError:
            pass
