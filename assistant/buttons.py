"""Buttons read off a picture, named and placed by one lean call (describer.read_buttons) and kept by the client: a HUD's
(SojournHud) and those of a thing in the world, a contest board, a vendor, a teleport panel (SojournButtons,
src/Sojourn.Session/Buttons/). Sojourn Access's reading line comes here through brain.py without a session; the
assistant itself reads and presses a thing's with the buttons tool. Claude Opus 5.6, 2026-12-21.
"""
import json

from claude_agent_sdk import tool

import describe as describemod
import describer
from api import PICTURE_WAIT, ApiError

GATED_TIMEOUT = 150   # (a press on others' things waits up to two minutes for the person)


async def read(kit, subject, hud, by, quality):
    """What can be pressed on a HUD or a thing, read off its picture and kept: {"name", "what", "buttons" (names, in reading
    order), "dropped", "no_touch", "shows"}, or None when no lean call can be made or it gave nothing usable. ApiError when
    it can't be seen."""
    pump, key = ("SojournHud", "hud") if hud else ("SojournButtons", "id")
    look = await kit.call(pump, "look", PICTURE_WAIT, **{key: subject})
    name = next((h.get("name") for h in look.get("huds") or [] if h.get("id") == subject), None) if hud else look["object"].get("name")
    got = await describer.read_buttons(look, quality, log=kit.log, hud=hud)
    if got is None:
        return None
    what = str(got.get("what") or "").strip().rstrip(".")
    out = {"name": name or "it", "what": what[:1].upper() + what[1:], "buttons": [], "dropped": [], "no_touch": [],
           "shows": [str(r.get("text")).strip() for r in got.get("readouts") or [] if isinstance(r, dict) and r.get("text")]}
    seen = [{"name": str(b["name"]).strip(), "rect": b["box"], **({"part": b["part"]} if isinstance(b.get("part"), int) else {})}
            for b in got["buttons"]]
    if seen:
        saved = await kit.call(pump, "save_buttons", 15, picture=look["picture"], buttons=seen, by=by, **{key: subject})
        out |= {k: saved.get(k) or [] for k in ("buttons", "dropped", "no_touch")}
    return out


def reply(got):
    """What was read, for the person."""
    name, names, dropped, dead = got["name"], got["buttons"], got["dropped"], got["no_touch"]
    said = f"{got['what']}. " if got["what"] else ""
    if names:
        said += f"{len(names)} button{'' if len(names) == 1 else 's'} on {name}: {', '.join(names)}."
        if dropped:
            said += f" {len(dropped)} more I saw weren't on it: {', '.join(dropped)}."
        if dead:
            said += f" {', '.join(dead)} {'takes' if len(dead) == 1 else 'take'} no touches."
        said += " They're listed after its parts."
    elif dead:
        said += f"{', '.join(dead)} {'takes' if len(dead) == 1 else 'take'} no touches, and I saw no other buttons on {name}."
    elif dropped:
        said += f"None of the buttons I saw landed on {name}."
    else:
        said = f"I couldn't make out any buttons on {name}" + (f": {got['what']}." if got["what"] else ".")
    if got["shows"]:
        shows = "; ".join(got["shows"][:6])
        said += f" It shows: {shows}" + ("" if shows[-1:] in ".?!" else ".")
    return said


def build_buttons(kit):
    def error(e):
        return {"content": [{"type": "text", "text": f"error: {e}"}], "is_error": True}

    def text(value):
        return {"content": [{"type": "text", "text": value if isinstance(value, str) else json.dumps(value, ensure_ascii=False)}]}

    @tool("buttons", "The buttons of a thing in the world: a contest board, a vendor, a rental box, a teleport, dance or game "
          "panel, a sign with choices. Most are unnamed parts or painted on one face, so touching the whole thing often does "
          "nothing. id: the thing's (from nearby, or what they selected). action: list (first: the buttons already known, by "
          "name and place, and any parts with names of their own, which touch takes by id; changed: that spot shows something "
          "else than when it was read); read (names its buttons off a picture of it now, some ten seconds and a little of "
          "their allowance: when list has none that fits, or they've changed); press (button: its name or number from list "
          "or read; hold: seconds). What it answers comes in recent_chat or dialogs. When read gives you a picture instead "
          "of names, name what a click would act on and save it (action save, buttons: [{name, rect: [x, y, w, h] in the "
          "picture's pixels, part: its n where it is one part}]).",
          {"type": "object", "properties": {
              "action": {"type": "string", "enum": ["list", "read", "press", "save"]}, "id": {"type": "string"},
              "button": {"type": "string"}, "hold": {"type": "number"},
              "buttons": {"type": "array", "items": {"type": "object"}}}, "required": ["action", "id"]})
    async def buttons(args):
        act, thing = args["action"], args["id"]
        try:
            if act == "list":
                return text(await kit.call("SojournButtons", "buttons", id=thing))
            if act == "save":
                return text(await kit.call("SojournButtons", "save_buttons", id=thing, buttons=args.get("buttons") or []))
            if act == "press":
                if not args.get("button"):
                    return error("button: which one, its name or number")
                kit.did(f"pressing {args['button']}")
                return text(await kit.call("SojournButtons", "press", GATED_TIMEOUT, id=thing, button=args["button"],
                                           **({"hold": args["hold"]} if args.get("hold") else {})))
            kit.did("reading its buttons")
            if describer.available():
                got = await read(kit, thing, False, "the assistant", await describemod.quality(kit))
                if got is not None:
                    return text(got)
            look = await kit.call("SojournButtons", "look", PICTURE_WAIT, id=thing)
            png = look.pop("png")
            return {"content": [{"type": "image", "data": png, "mimeType": "image/png"}, *text(look)["content"]]}
        except ApiError as e:
            return error(e)

    return buttons
