# Sojourn Access: how it works

For people reading or changing the source. Using the app is covered by its own README (https://github.com/studio-quire/sojourn-access), by F1 (the keys) and by `//help` (the commands) inside it; those follow the build you have, so they aren't repeated here.

## The idea

A window of standard Windows controls over the same session the VR client runs (`Sojourn.Session`), so a screen reader reads it as it reads any program.

- What arrives is spoken through the person's own screen reader: NVDA by its controller client when it runs, otherwise UI Automation notifications (`docs/screen-reader.md`). The app has no voice of its own.
- Nothing takes the focus but the person's keys. New things are announced and wait in Notices.
- People and things are given by clock face and distance from where the person faces.
- Commands typed with `//` follow Radegast's syntax, so routes written for it run here.
- Every sound has an equivalent in words.
- The assistant is a layer on top. Without it everything still works except describing what only a picture shows.

## Areas

Alt and a number, as in Radegast where it has the same area: 1 nearby chat, 2 friends, 3 people, 4 inventory, 5 search, 6 places, 7 objects nearby, 8 notices, 9 the assistant, 0 settings. Control+Tab goes through conversations, Control+B opens the build editor, Control+L About Land, F3 walk mode. A menu bar (Alt or F10) lists everything with its key.

## Where things are (`src/Sojourn.Access`)

- `Program.cs` the login form, then the session. `LoginForm.cs` also has the windows for the grid's terms and codes.
- `MainForm.cs` starts the session, shapes what's read out and handles keys. Each area is a part of the same class: `MainForm.Chat.cs`, `.People.cs`, `.Inventory.cs`, `.Places.cs`, `.Notices.cs`, `.Settings.cs`, `.Build.cs`, `.Land.cs` and so on.
- `ReaderList.cs` and `ReaderTree.cs` the list and tree every area uses: they announce an item only while they have the focus, and number items as a screen reader expects.
- `Commands*.cs` the `//` commands. `Bearings.cs` clock faces, compass points and SLurls.
- `Linkset.cs`, `MainForm.Parts.cs` the parts of an object and the faces of a part, so any of them can be touched by keys.
- `Walk/` walk mode, following, paths, routes and driving. `Sound/` the sounds that go with them.
- `PersonOps.cs` the person's own actions, and errors put into their words. `RealInput.cs` tells a person's key from a program's.
- `SendLog.cs` sending a session's log, and `Sojourn.Session/LogShare.cs` what's taken out of it first.

## Rules the code keeps

- **Whose action it is.** An action that began with the person's own key runs directly. One begun by a timer, a script or another program goes through the same gate as the assistant's.
- **Confirmations.** Spending, giving and deleting are confirmed by the person even when they asked for it. The confirmation comes up in Notices with the focus on it, takes Enter only after a moment, so a key already on its way can't answer it, and the focus goes back afterwards.
- **Walking.** The avatar moves by the region's own movement, as in any viewer. The local collision model says what's ahead, plans paths and warns; it never moves anyone.
- **The view out of sight.** The renderer runs without a window, for descriptions and to know which face of a thing is where. On a PC without a suitable GPU it uses Mesa's software driver, or starts without a view (`--no-render`).
- **Logs.** Each line that carries words is recorded with whose words they are, so sending a log can leave out everything other people said.

## Running and packaging

`python tools/access.py run` builds it and starts it with the login form. `python tools/access.py package` makes the zip that's released: the program with .NET inside it, the native libraries, the assistant with a Python of its own, and the licences of what it includes. `--help` on each lists the rest.
