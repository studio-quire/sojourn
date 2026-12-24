# Sojourn, for an agent working on this source

Two Second Life viewers from one codebase: Sojourn, VR first, and Sojourn Access, for using Second Life without sight. What each is: `README.md`. Building and starting them for a person: `BUILDING.md`. Being the assistant in a running Sojourn: `DEV-MODE.md`.

## Layout

- `src/` a .NET 10 solution:
  - `Sojourn.Core` login, the world model, the session APIs, appearance. `Sojourn.Render` the Vulkan port of the official viewer's deferred pipeline (`Realtime/FrameRenderer.cs` draws the frame).
  - `Sojourn.Session` what both apps share, with no window, OpenXR or drawn menus: `SessionHost.cs` starts it; the agent API, the assistant and its confirmations, voice, audio, social, inventory, building, land, map, media, incognito, the collision model.
  - `Sojourn.Client` SojournVR.exe: the window, the headset, controls, the frame loop and drawn menus. `Sojourn.Launcher` Sojourn.exe, how a person starts it.
  - `Sojourn.Access` Sojourn Access, WinForms on `Sojourn.Session`.
  - `Sojourn.Voice.Native`, `Sojourn.Media.Native` C++ helpers for voice, sound, web pages and video. `Sojourn.SessionProbe` a session with no interface, for tests.
- `assistant/` the assistant's Python side: speech recognition, the Claude sessions and their tools and prompts, spoken replies.
- `tools/` build, run and test scripts, mapped in `tools/README.md`. Many tests expect our own machine and local OpenSim grid.
- `docs/` how the parts work. Start from `docs/client.md` (running, architecture, the agent API), `docs/vr.md`, `docs/rendering.md`, `docs/assistant.md` or `docs/access-app.md`.

## Things to know before changing it

- **Second Life's rules come first**: `docs/tpv-policy.md`. A person answers the grid's terms and codes and types their own password; nothing answers for them.
- **Spending, giving, deleting, permission changes and new scripts wait for the person's own key or press**, enforced where the operations run, so it holds for every caller. Keep it there.
- **Never point a test at Second Life itself.** Use an OpenSim grid of your own.
- **Sojourn Access never moves the focus unasked**, and everything in it works from the keyboard and without the assistant.
- **Every setting is on the agent API** (`SojournSettings`), which is how the menus, the assistant and Access's settings area all reach it.

Comments and docs sometimes name a document that isn't here (`docs/access.md`, `docs/viewer-gaps.md`, `docs/driving.md` and others). Those are Studio Quire's working notes: plans, checklists, and what testers told us, which stays between them and us. "The user" in these docs is Shoalstone, the person behind Studio Quire.
