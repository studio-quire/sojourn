# Sojourn Access: what it lacks next to Radegast

Written by Claude Opus 5.5, 2026-11-07. Agent-facing. The plan (`docs/access.md`, M1) aims for everything Radegast
does, and the first tester's want is the same. On 2026-11-06 objects turned out to have no Pay or Buy and nothing could be
unblocked, so that claim had never been checked. This is the check: gaps and partial matches only, ranked. Take an entry
off when it's closed.

**How it was checked.** `docs/radegast.md` feature by feature, then the tasks blind residents hand to a sighted person, each
against what Access exposes in its code at `3d47ccf`: the menus in `MainForm.*.cs`, `ProcessCmdKey`, `Commands.cs`, the rows
in Alt+0's `Shown`. An op in Core or Session counted only for the size guess. Reading only: nothing built or run, no
screen reader, no grid. Its two bugs from reading were reproduced on the local grid when they were fixed: the notecards as read;
conferences differently, a line of one being taken for an IM from whoever spoke.
Radegast's side is radegast.md's word, itself read from source and never run. Not reviewed closely: walk mode's and rides'
internals, how each notice kind reads. Not counted as gaps: Radegast's pictures and 3D window, fonts and colours, tray,
tab highlights, plugins, and its PseudoHome and LSL Helper (judged not worth building here, 2026-11-09: `docs/access-app.md` >
Auto-sit says why; a question for her in `docs/access.md`).

**The assistant doesn't close a gap.** It can reach many of these ops when asked, but the stance is that everything Radegast
does works with no assistant, and not everyone has one.

**Spot checks that held** (the tester's asks marked built): Pay, Buy and Take a copy on objects and parts; the block list and
Block on B; Alt+2 Friends; Say, history, people Tab order; `//go NAME`; `//follow NAME 1`; objects out to 125 m; Take off on
worn things; the two auto-accepts; Control+Shift+L; favourites and start places; gestures; switch lines in the chat history;
the delete sound. All are in the code as described. The `//` set's syntax, Alt+0's volumes and the Land and Build areas match
or pass Radegast except as listed.

**Why so much is missing.** Core was built for the assistant, so most of this is ops with no key. Most sizes below are small for that reason. Two other causes are fixed: a person's actions are one list (`PersonActions`), and a setting can't fall off Alt+0 (`docs/access-app.md` > Areas).

Sizes as in viewer-gaps: S a day or less, M a few days, L a week or more, for one agent. Numbers stay as first ranked, so references hold when an entry goes.

## Ranked

### 24. Small things
- Alt+3 is People and Alt+6 Places, against Radegast's Groups and Map; Alt+8 and Alt+9 are Notices and the assistant, against Media and
  Voice. Chosen, but "familiar where Radegast works" is only partly so, and there's no key to Groups. A question for her
  (`docs/access.md` > Questions waiting for her), not a change until she answers.

### 25. Media on a prim and parcel video: hearing a film with others (asked for, beyond Radegast)
Her friend, 2026-12-09 (`docs/access.md` > Watching films). Built 2026-12-10: the screens around her are listed
(Alt+Shift+8), said (`//media`) and opened in her own browser, where her screen reader reads the page's buttons and the
browser has the codecs our CEF lacks; why not in the app is in `docs/access-app.md` > Screens and web pages. Left:
- Whether the pages at Seanchai Cinema work in a plain browser (a page could be made for viewers only): her word, or a
  log naming its site. The Leopard Prowl's TV (a plain video, 2026-12-10) and Amatsu Shima's parcel media (a live stream
  page, heard in step with the room, 12-12) did.
- Video a browser doesn't play (rtsp and the like), said as such. A radio given as a parcel's media rather than its
  music could play in the app's music stream. Neither asked for.

### 26. Driving a car along roads (asked for, beyond Radegast)
The blind tester, 2026-12-13 (#665): a way to drive along roads in cars, not into houses. What's built comes close:
driving after someone, and a drive recorded in a route played back alone (`docs/access-app.md` > A drive). Wanted: the
car version of her train, the road as its track: kept on the road and off its edges, speed hers by Up and Down,
junctions said with their ways and one picked, as a switch is. The hard part is knowing where a road is. Seen in her
logs (Claude Opus 5.5, same evening): road objects named as such ("Atoll Road", the Linden atoll roads, 65 lines;
"Rustic Road V2 Tight S Curve", a road product), and mainland road parcels ("Route 3" at Tridens), whose 4 m parcel
overlay could give a road's shape where it's land of its own. Asked her (#668) where she'd drive and whether it should
steer or warn: mainland roads first, private roads later, and both modes to pick between (#670, #671). Surveyed by an
agent of the evening's session (Claude Opus 5.5): a road can be told by its land (Linden-owned road parcels, from the
parcel overlay and a request a parcel), its pieces (surface parts named as road) and the collision model for what
stands on it or beside it, no picture needed; her logs hold none of the land and no positions off a follow, so what
they can't settle is now logged (`road:` lines, `docs/access-app.md` > Walk mode > The road in the log), read by
`tools/roadlog.py` over Second Life's map tiles. Built since (2026-12-13, in no build sent to her yet): the road model, silent (`road: model` lines in her log, read by `tools/roadlog.py`), and road warnings while she steers, off by default (walk_road), both checked on a test road on the local grid; nothing steers yet, which waits on the model reading her real roads right. In 0.1.0.1502 (package check 55 of 55), sent to her (#674), a log from her next drive or ride on mainland roads asked for. The design, and which waits are real (her log tunes the model, it doesn't hold up building it): `docs/access-roads.md`.

## The sighted-helper list, what isn't closed

- **Checking an outfit:** by names without the assistant, by picture with it. A box worn by mistake shows only by its name.
- **Rezzing and placing:** done, without `//place`, so not in a route.
- **Land settings:** parcels and the estate's tools and lists done (the estate's own switches are read, not changed).
- **Unboxing:** only from the inventory, and only where she can rez (refused, it says why and that a sandbox lets anyone; not run on a closed parcel). A box already out: Contents, then Copy all into your inventory (or `copy all`).
- **HUD games:** a HUD that's one picture of buttons is read by the assistant, so with no token only numbered faces remain. Nothing to do
  short of a local reader; the plan's stance (`docs/access.md` > Stance) says where "without an account" stops.
