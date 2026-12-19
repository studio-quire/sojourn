# Sojourn Access: testing

Written by Claude Opus 5.5, 2026-10-29 (split out of `docs/access-app.md` on 2026-10-31). Agent-facing; the guided
tests at the end are for walking the user or a tester through it. How the app works is `docs/access-app.md`; what
testers said is `docs/access.md` > What a blind tester tells us.

## The scripted test

`python tools/access.py test`: on the local grid, nothing on the visible desktop; it builds the app and the visitor
first when their sources are newer than their builds (QuireUia only by `python tools/access.py tools`).

**Which steps to run** (Claude Fable 5.2, 2026-11-09). The steps below are a menu: run the ones a change could break
(the studio's `docs/agent-briefs.md` > Checking in proportion). `ACCESS_STEPS=WORDS` picks them by words in their names,
`=NAME` one by its whole name; `python tools/access.py steps [WORDS]` lists the steps with how long each took when it
last ran on this PC, and what a choice of words adds up to. Which steps a change touches is the session's own reading
of the names and the steps' docstrings: nothing works that out. A run of some steps costs about half a minute around
them (some 20 s to the first step, 10 s to close; it was 100 s). A run prints its answer (2026-11-10): a step whose
checks all passed is one line (`ok   auto-sit: 20 checks, 51 s`), a failed check's line comes out whole under its
step's name, and the run ends with its totals and the steps that had failures, which are the words for running those
again (a name with commas in it alone, as `=NAME`: as words its pieces take other steps too). A line beginning `NOTE`
comes out too, with its step: what no check fails on but a reader should see (the app killed at the end because it
didn't close within 10 s, QuireUia started afresh and not listening). Every line (each check
with its detail, the remarks in parentheses) is in the run's own file in `local/access-runs/`, named on the run's last
line, the newest 40 runs kept, so a run needn't be redirected to be read afterwards; `ACCESS_BRIEF=0` prints every
line as it comes, as before. A full run is 55 minutes (2026-11-10, one session, 3317 s: stopping a vehicle 3.5,
walk mode 3, walking round people 2.5 to 3.5, the estate 2; 76 by the steps' times before that day's faster `set`,
shorter scripts step and fewer stop trials, below). Steps are picked by what a change can break, read
from the change itself, not by where it sits: running steps a change can't break is a major process failure, and a
change every step can break gets every step (the user, 2026-12-11). On 12-11 a change in the reader marking quoted
words left every unmarked line on the same path as before, so only the eight steps hearing a marked answer or reading
the log could break (found by grepping the test for each marked answer's words); of the 17 first run, 11 couldn't
break, and two that could (route notes on arriving, `//parcelinfo`) weren't among them; a full run was started anyway, because the reader "sits under most steps", and then split into
pieces, which keeps nothing a full run has over its steps (one long session). A step you're not sure a change can break runs (the careful option), weighed against the cost: a full run holds the
shared machine and the app for well over an hour. Unsure which steps those are? A reviewer agent or two reading the
change against the steps' functions can say which are relevant and what might break (the user, 2026-12-11); grepping
the test for the words a changed line says is a quick start. So a full run is for a change that can
break every step (the test's start and its reading of the log, the login, the session host's main loop), never for
time passed or commits gone in since the last, each checked by its own steps. A build for a tester needs the steps of
what changed since they last ran, and `package --check` for the packed files. The test's start, its reading of the log and its end run the same
under any step, so a change there is checked by a few steps (one that starts the app again, and `ACCESS_FRESH_SECS=20`
for QuireUia started afresh between them). What a run of some steps doesn't show: the app an hour into one session
(2026-11-07's stall came only late in full runs), and what one feature leaves for another (a tab open, a mode on, the
focus elsewhere), so a new step hasn't met the others until a full run has had it. And what only a step run alone
meets: a list's first fill of the session, held back 3 s (auto-sit's walk down Objects started under it and failed 2 of
2 alone, having passed in every full run; `select_in` now waits for the fill).

Where she is, in a step (Claude Opus 5.5, 2026-12-16): `LLAgent getPosition` is the region's last word, which can stay
the same through 2 s of straight walking, so sampled for stops it read a walk that never stood as standing 1.9 s.
Whether she's moving is `SojournWalk status`' `reported.vel` (the region's last velocity), where she is its `pos`
(dead-reckoned). A check that something doesn't happen gets a control in the same run that makes it happen, so the run
shows its measure can see it (`route_crossing`'s zigzag, then the same with a `//pause 0` after each point).

Last full run 2026-12-18, 18:42, on main at `c1f6dab` with that evening's changes (build of 0.1.0.1567's tree plus
LibreMetaverse's UDP throttle taken away and the route fixes; Claude Opus 5.5, the evening's dev session): 133 steps,
58 minutes, 2261 of 2331. The group steps found her powers in her own group stale ("groups: running one",
"settings and roles", 14 misses) and left its window holding the focus, so 40 steps after them couldn't find the main
window's controls; all three pass alone and with "the session itself" before them (an open thread in `docs/access.md`).
Run again from the scripts step on, with the drive fixes built: 1345 of 1351, the misses (turning a step, a sit onto a
second kart, the ride step's own new check, which played standing after the route's `//stand`, fixed) passing alone
after. Two first-half misses (a menu's answer heard, an animation playing) passed alone. The one before, 2026-12-09,
18:56, on main at `996c13c` (build 0.1.0.1423; Claude Opus 5.5, the evening's dev session,
24 commits after the one before): 119 steps, 82 minutes, 3240 of 3245. The misses: the scripts step's second Space and
the three checks after it, as on 12-07 (66 of 66 alone after, both times: a full run's own, not the step's); and
inventory's unboxing folder listing one of its two notecards, as on 11-27 (67 of 67 alone after; the app's, through
LibreMetaverse's store, fixed 2026-12-12: `docs/inventory.md` > Loading). The one before, 2026-12-07, 19:18, on main
at `14dca0a` (build 0.1.0.1396; Claude Opus 5.5, the evening's dev session, ten days and some 150 commits after the one before): all 119 steps in one session, 78 minutes, 3145 of 3151. The
misses: **stopping a vehicle hadn't run since `9f4eeb3`** (2026-12-05), which put the drive-recording step's functions
in the place of its `def` line and left its body unreachable after `replay_drive`'s return (the run's NameError;
restored, 46 of 46 alone after); her own deletes' "half a second on is too soon" heard the other refusal ("That changed
just as you pressed", still not a delete), 35 of 35 alone after; the scripts step's second Space didn't start the
script again and three checks fell with it, 66 of 66 alone after. A step the list names with no function behind it
would show only when that step runs: checked now by reading (121 names, none missing). The one before, 2026-11-27 at
`73f3147` (after 1240): 2866 of 2867, inventory's unboxing missed once, passed alone. Older full runs are in git's
history of this file.

**The test client's references.** Every element QuireUia's managed UI Automation client (System.Windows.Automation)
hands out stays a reference in the app's UIA server for as long as QuireUia is connected: GC and finalizers don't let it
go. The server keeps them in a list and walks the whole list for each reference whenever a provider is disconnected,
which WinForms does for every tree item as a tree is emptied (`TreeNode.Remove`), for list items, and for every control
as a window closes. So a long run makes those slower and slower. When QuireUia's `find` walked the whole window, each
find left a reference per element, some 290,000 late in a full run, and emptying the inventory's tree for a search (at
`delete_by_search` after recording a route, three full runs of three on 2026-11-07) held the window for over three
minutes: "the client is busy", every later step failing. The window's thread sat in `UiaDisconnectProvider`, waiting
in a COM call on one of UIA's own threads, which was walking the list at a full core (so it still answered pings, and
looked idle in `dotnet-stack`). Killing QuireUia freed the window at once. Since then (QuireUia, 2026-11-07) a find's
exact parts (`id`, `name`, `type`, `class`) go to UIA as a condition checked in the app, so only matches come back
(`name~` still walks the window, so use it sparingly); `focus` leaves out the ancestors unless asked (`focus up`); and
event senders are let go of at once. A few references per command still stay (measured on a WinForms tree of 300 rows
in a window of its own, reading the server's list size with cdb: 40 whole-window finds left 12,000 before and about 120
after), and with those changes alone the same search still held the window 65 s late in a run. So the run starts
QuireUia's server afresh between steps every five minutes (`fresh_server`; `ACCESS_FRESH_SECS` changes it, 0 never): a
new connection starts with none, and the one closing frees its references at once without holding the window (checked
in the lab with 18,000 held). The app isn't activated again after it, and QuireUia's own small window never takes the
activation (it once did, by the look of it, when a dialog of the app closed: the app was left with no focus and every
later step failed); a run of the profile, IM sound and building steps with the server started afresh before every step
passed but for one check that fails without it too. A COM client that releases its elements, as screen readers do, left none from 40 whole-window walks, so this is
our test client's, not a reader's. Long runs of a stall's kind elsewhere ("Wearing" slow to come back, a notecard's
window slow to close) are worth reading the same way first: `cdb -pv -p PID -c "~*k; q"` for every thread's stack
(WinDbg's cdb; `UIAutomationCore!ObjectReferenceManager` busy on a thread is this).

- `ACCESS_STEPS=inventory,walk` runs only the steps whose names have one of those words (after the login's checks);
  `=links` the step named exactly that (`links` alone takes three; a whole name with commas in it works when it's
  all that's asked). A run of some steps waits for the login's own
  arrivals first (the friends' line, a couple of seconds on) and starts the app as already told about chat logs (said
  once, 12 s after a first login), so neither lands in whichever step is first: the links step run alone found the
  friends' line under the one it goes back to. A full run's first steps take both as before.
- `ACCESS_NO_RENDER=1` starts the app with `--no-render`, nothing on the GPU, for the steps that don't need the view
  (e.g. while someone's in the headset). `ACCESS_NO_GPU=1` hides Vulkan's drivers from it
  (`VK_LOADER_DRIVERS_DISABLE=*`), as on a PC whose graphics can't run the view: it then draws on the processor with
  `local/lavapipe` (`python tools/access.py fetch-lavapipe`; the test hands it over as `SOJOURN_SOFTWARE_VULKAN`), and
  the renderer step checks it's on llvmpipe, draws nothing and stays light while idle (CPU over 10 s; with
  `ACCESS_RELAY`, after the warm-up's first frame), lands touches on
  faces and gets the look picture (timed); the describing step prints each look's seconds. With
  `ACCESS_NO_SOFTWARE=1` as well it gives up instead: the renderer step checks it gave up without drawing and the
  collision model still meets the visitor's box, and the walk-mode step runs on the collision model alone.
  `ACCESS_SOFTWARE=1` draws on the processor with the GPU there (`SOJOURN_OFFSCREEN_SOFTWARE=1`).
- `ACCESS_VOICE=1` (with `tools/grid.py voice up`) runs it with voice; otherwise `--no-voice`.
- `ACCESS_RELAY=NAME` runs the app's assistant on Studio Quire's relay with that token (`access-check` is the tests';
  kept in the run's own folder as `SOJOURN_KEYS`), not `--no-assistant`: the HUD step then has the assistant read a
  painted panel's buttons and describe it (a few tenths of a cent); the describing step's no-assistant checks are
  skipped; the builders' step runs on the relay (below). `ACCESS_STEPS=HUD` runs both HUD steps.
- `SOJOURN_BUILD_ROOT=DIR` (absolute) builds and runs the app from a tree of its own, and `tools` builds the visitor
  there too (`DIR/bin/Visitor`), so a second session can test while another run holds the usual binaries open. Keep
  DIR inside the repo (`local/build-NAME`): built outside it, the app finds no repo above itself, takes itself for a
  packaged build and leaves its agent API off, and the run fails at "logged in: not connected after 120 s" (2026-12-04).
- From a git worktree (an agent's branch, say `local/wt/NAME`, which has no `local/` and must never get a junction to
  it): run the worktree's own `tools/access.py` with `SOJOURN_LOCAL` set to the main tree's `local` (absolute), plus
  `SOJOURN_BUILD_ROOT` and `ACCESS_ACCOUNTS=Walk` so it doesn't collide with a run from the main tree. `grid.py` and
  `relay.py` read `SOJOURN_LOCAL` too, and so does the build (`src/Directory.Build.props`' `SojournLocal`, for voice's
  `sojourn_voice.dll`, without which world audio is silent and its checks fail).
- A run with `SOJOURN_BUILD_ROOT` keeps its logs in a folder named for it too (`local/access-test-walk-NAME`), so the
  next agent's run doesn't empty them.
- The grid going down under a run ends the run there: after a step with failures the test asks the grid, and if it
  doesn't answer says so once ("the local grid stayed up": which step, what the grid's `ends.log` has on how it ended,
  the steps not run) where every later step used to fail check by check (19 of them, 2026-11-09).
- `python tools/access.py stop` closes the app, bots and QuireUia server of the run with its accounts and build root
  (the default ones with nothing set), live or left over, anyone's: it isn't a way to look for leftovers. Run to check
  after a run on other accounts, it closed another session's run in its second step (2026-11-10).
- One scripted run is on the grid at a time, whatever its accounts (they share Atelier's spots and fixtures): a run
  holds `local/access-test.lock` and another refuses to start, or waits its turn with `ACCESS_WAIT=1`.
- `ACCESS_ACCOUNTS=Walk` runs it as Walk Tester and Walk Visitor on ports 30 up (10 up are the Radegast tools' own
  QuireUia and visitor: a run beside a Radegast session once took its server for ours), so it never throws out a person's
  guided session as Access Tester; it still uses Atelier's spots, so run it while nobody's testing there. The test
  refuses to start while its tester or visitor is on the grid (two runs kick each other out).
- The app's renderer is light (about 0.2% of the GPU), but a run that wants clean GPU timings elsewhere shouldn't
  overlap it.

**How it runs.** The app runs on a hidden Win32 desktop (`tools/quireuia`, from the Radegast contributions' tools:
`launch` starts a program there, `serve` records the focus, alert and notification events a screen reader gets and
drives the app by UI Automation and posted keys).

**Keys and the modifiers held** (Claude Fable 5.2, 2026-11-10). A posted key is handled under the app's key state, and
QuireUia sets all of it before each one: the modifiers asked for down, every other up, by a thread of its own that
attaches to the app's input once and stays attached (`KeyState` in `tools/quireuia/Server.cs`; a chord's modifiers stay
down 400 ms for the app to take it, then go up; `chars` and `mouse` set it too, all up, since typed text follows a
`set` or `setfocus` as often as a key; it keeps a handle to the app's thread, so the app started again by a step is
never taken for the thread already attached). None of it reaches the PC's own keyboard: both threads are on the hidden
desktop, the state is that input queue's alone, and a lock key's bit written there doesn't reach the system's (tried
with Scroll Lock). Until then it attached for each chord and let go after it, and both
attaching and letting go reset the app's key state from the real keyboard's; UI Automation does the same when it sets
the focus (`set` on a box the focus isn't in, `setfocus`, `toggle`, `select`, `invoke`). So whatever modifier the person
at the PC held in that moment stayed down for the app, and every plain key after it (Tab, arrows, Enter, posted with
the state as it was) arrived with it until the next chord. It was seen first as Alt+Shift+4 for Alt+4 (2026-11-08) and
suspected in the places step (2026-11-09: a Tab gone backwards, as Shift+Tab); the app's log of each key as it arrived
with what was held (`key Tab, Alt`, in test runs) showed it on 2026-11-10, when four runs with the user at the keyboard
each lost steps to it: a Tab arriving as Alt+Tab, a profile window's Escape and Enter doing nothing for a minute,
fourteen Page Downs with Alt and a list walked with Shift held in the settings step. With the state held the same
steps passed in the run after. A key that seems to have done something else: that log first.
`QUIREUIA_KEYS=lent` in the run's environment posts keys the way before.

**A flyout or menu open on the PC's own desktop** (Claude Fable 5.2, 2026-11-10). On a hidden desktop
SetForegroundWindow returns false but still activates the window on its own desktop, which is what WinForms'
`Form.Activate` leans on there. While a Windows flyout is in front on the visible desktop (seen with Quick Settings,
`ControlCenterWindow of ShellHost.exe`, left open by the person, and with the notification centre; a menu or Start
would likely do the same) it does nothing at all, SwitchToThisWindow neither, and Windows activates nothing on the
hidden desktop when its active window closes. So a window of the app's that hands over by `Activate` alone leaves the
app with no active window: a card opened from a card and closed (the notecards step's "Escape comes back to the
card's window", 5 of 5 failing with the flyout open, on the inspector before and after that day's changes, passing
with it closed), and until that day every step after it failed with "nothing focused" (28 of them in the first full
run on the faster inspector). Handovers that set the focus on a control (back to the main window's tree) still work,
since SetFocus activates its window whatever the foreground's state. Now `back_to_chat` notices the app with no focus
after a step, prints a `NOTE` naming what's in front on the PC (class and process, no title), and has QuireUia
activate it again, whose `activate` falls back to SetActiveWindow through attached input; the step it happened in
still fails, and its failures with that NOTE under them are the PC's state, not the app's: run it again. The person
at the app's own window can't meet it (there the app is the foreground process). The app's `Activate`-only handovers
(the card from a card, the group windows, the profile's) setting a control's focus as well would take the test out of
its reach; not done.

A system dialog in front does the same (Claude Opus 5.5, 2026-11-19: `Shell_SystemDialog of PickerHost.exe`, up with
the person away), and UI Automation's SetFocus (`setfocus`) then moves nothing either, in 11-15's build as in 11-19's.
The group steps' first keys went to People nearby (they reach My groups by Alt+2 and Tab now, `to_my_groups`), and
with that fixed the group windows' returns after a confirmation in Notices left the focus in the main window. The
app keeps a focus there, so `focus_lost` doesn't fire: a step with failures prints what's in front on the PC, and a
flyout, menu or system dialog there means closing it and running again. A step that needs the focus somewhere gets
there by keys, or by `focus_on`, which falls back to Tab.

Posted keys aren't the PC's input, which is what tells the app someone is there: from five minutes into a session the tester is away by itself, for
the rest of the run, and set away again within a second of being taken off it. A step that sets Away itself turns
`away_after` off meanwhile (the menu bar's, which reaches it at about the five-minute mark of a full run and failed
there, 2026-11-09). With:
- `SOJOURN_TEST_INPUT=keys`: posted keys judged as the person's hardware presses, every other rule of the real-input
  guard applying, so Ctrl+N then a number and a confirmation then Enter are checked against it (`ACCESS_TEST_INPUT=1`
  lets every key through instead);
- `SOJOURN_TEST_NO_NVDA=1` (on a hidden desktop NVDA's controller client claims NVDA runs, so speech would go nowhere);
- `SOJOURN_TEST_NO_CLIPBOARD=1` (the clipboard left alone);
- `SOJOURN_TEST_LIST_DELAY_MS`: the lists' first fills held back 3 s, as Second Life's objects wait for names.

**Text put in a box, and the typing's pace** (Claude Fable 5.2, 2026-11-10). UI Automation sets the focus on an element
itself before any pattern's method, and off the input desktop then waits 2 s before going on: QuireUia's `set`,
`toggle`, `select`, `invoke`, `expand` and `setfocus` each took 2.07 s whatever they did (a `get` 0.07 s). Say's box is
cleared by a `set` before every line the test types, and in a profile of three steps those were 51 of 59 sets, 106 s
of the run's 621. QuireUia's `set` on a box the focus is already in now goes through a COM client with that turned off
(`IUIAutomation2.AutoSetFocus`): the same provider's SetValue in 0.07 s, with none of the focus events UI Automation
raised for a focus that hadn't moved. A box the focus isn't in goes as before and takes the focus (2 s), as do the
other five commands: a step that wants one fast puts the focus there by keys first. Those 2 s had been pacing the
typing: without them the scripts step typed its second `//touch` 1.2 s after the first one's error was said, inside
its speaking time, so the app took the line for cut off by typing and said it again (`MainForm.CutLines.cs`), and the
check that it isn't said twice failed. So before a `set` the test waits until the lines that have arrived would have
been heard by the app's own reckoning (30 ms a character and half a second at least, each after the one before; only
what UI Automation is handed to read in turn, "All": an answer to her own key cuts in and is never said again), and
never longer than the 2 s it always waited (`heard_out`), which leaves what gets cut and said again as it was. One
other step leaned on those seconds, of the 99, each run on it since (in runs of some, not one session): the ride
step sat back on its train inside the 10 s an object's same line isn't said again, and now waits those out. Whatever
else did shows as a step failing that passed before: `QUIREUIA_SLOW_SET=1` in the run's
environment is every `set` as it was, to tell (the server's `fastset` says which it is, and a server built before this
answers no, so the test paces as it did).

A bot (`tools/visitor`, Access Visitor) talks, IMs, and owns scripted fixtures: a box sending menus, llTextBox,
permission requests and offers; `dancer` (a dance machine, or worn as a HUD with `hud`, asking an avatar and dancing them
with its own looping dances, LoopA and LoopB, on `dancetell`) and `danceball` (sitting on it dances you); `facebox` (says each touch's face and surface coordinates); `treasure` (a chest whose
unnamed lid alone has a script); `sofa` (renames itself while sat on or on a touch); `kart` (a physical LSL car; with `throttle`, a throttle train that says its track ends past `endx`, and with `hover 1` shows its throttle and speed as floating text; `lose N`, `start P` and `quiet 1` for the stop's trials) and `cart` (its script takes the sitter's keys; with `hop METRES SECONDS` it also moves itself in steps while sat on, a seat that reads still between them);
`switch` (a rail switch as the SLRR standard has one: a "Switch Stand" whose description says Main or Branch, a touch
part, two guide rails that swap their names and phantom; a touch or Main and Branch on its channel set it; `stuck`, its rails never told); `rails`
(guide rails laid as given, "Guide" solid and "Alternate Guide" phantom, no scripts) and `stand` (a scriptless "Switch
Stand" with a description), for a track to follow. Menus
open on the Applications key's press (`MenuOn`), not by WinForms' ContextMenuStrip, which opens on WM_CONTEXTMENU and
never for posted keys. Before it logs in, whatever it owns in Atelier and Atelier East goes (an interrupted run's
leftovers: a second fixture box obeys its words too, and every notice step then gets two of each).

The tester is swept the same way before she logs in (`sweep_tester`): her objects in Atelier, Atelier East and Atelier
Northeast, and in the first two the other account set's tester's and visitor's while they're offline (Access or Walk:
both use Atelier's spots), and in her inventory (the grid's `inventory.db`, she being offline) everything but a new account's own (the
system folders, the Default body parts and clothes and Current Outfit's links to them), her calling cards and the
Routes folder; the Trash and Lost and Found are emptied. Steps still leave some of what they make (about 25 things a
full run, more when one is interrupted), and by 2026-11-08 some 1,000 had piled up in Access Tester's inventory, so a
walk down the tree's top level never reached the run's folder. So nothing a step meets comes from an earlier run, and
a person's guided session as the tester keeps nothing past the next scripted run. Walks down the tree's top level go
by `select_top`, which closes any folder an earlier step left open on the way.

She logs in from the login form by keys (the form filled in from the command line, then Enter), not by `--autologin`:
that logs in the moment the form shows, the session's start then holds the window's thread for seconds, and a UI
Automation client that hadn't met the process yet missed "Logged in" said as the main window opened (2026-11-08). A
person's reader has read the form first.

Two more bots, Access Palone and Access Paltwo (`PALS`; Walk's with ACCESS_ACCOUNTS), log in in Atelier Northeast
before the app does, out of every list's way: the tester's friends (made by the first run's friends step, which they
accept, and kept on the grid), so the grid tells of them at login.

**The steps**, by the names `ACCESS_STEPS` matches (in run order; each step's function in `tools/access.py` has a
docstring with its checks in full):
- **the outfit while it arrives** (first, within two minutes of the login): an object linked in Current Outfit but not
  attached (the link written into the grid's inventory database, as another session's Wear leaves one, and read by F5:
  the link op refuses Current Outfit) said as still arriving by Ctrl+Shift+W and in the inventory's words, worn again by Enter, then attached.
- **friends online at login**: the pals (and the visitor, if a friend) said as one "N friends online: ..." line, none
  alone, the history naming all; after the burst a pal logging out and in is said alone. The first run makes the
  friendships and checks this from the next.
- **the window's controls** (again after use), **Tab order**: every area's controls named with their roles; Say,
  People nearby, the history, Say; no tab strip a stop.
- **nearby chat in / out**, **her own lines read back**, **lines cut by typing**, **an IM**: say, whisper, shout; her
  own lines read back (and not, with the row off); lines cut by posted typing said again together after a second's
  pause, once, not after Control alone, not one heard out before the typing, not her own; busy chat (the visitor
  talking every second or so for 20 s while a thread posts keys every 0.15 s, a line of her own sent halfway): each
  line said at most twice, the cut ones said again in one go after the pause, the newest three after how many there
  were, her own read back once; an IM's tab arriving without taking the focus, Ctrl+Tab and Ctrl+W.
- **a chat relay's lines**: the fixture passing lines on to her renamed as the visitor (`frelay`), as a parcel's chat
  relay does: an IM, an emote and an llRegionSayTo read as the visitor speaking nearby and in the Nearby chat history,
  never as an IM; its copy of a line the visitor said in range not said again; a name of no one here read as the
  object's own line, not an IM; the session's log as sent (`//log`) holding none of their words, the lines marked
  passed on.
- **a long line in parts**: about 2,600 bytes typed in Say and put in an IM's box whole (UI Automation's SetValue: the
  posted characters pass through the ANSI code page, which loses three-byte ones), every sentence with non-ASCII
  characters: the visitor gets every part, in order, all the text, none over 1000 bytes, each ending at a sentence's
  end; "Sent in N parts." said and the parts not read back; a line of 13 parts waits for Enter again, then all go.
- **the builders' tab** (`builders`): without ACCESS_RELAY, Control+Shift+B's tab saying how to reach us without a
  token, Enter saying it again and keeping the text. With it, on the live relay with that token (its messages deleted
  after): a reply posted before the app started said once after logging in, the introduction the first time, Enter
  sending ("Sent.", her words on the relay), replies posted by the admin path read in the tab without a sound and in
  Say as an IM's with its sound, the focus staying, the reply marked delivered, Control+W and Help's item, the setting
  off. The app asks the relay every 3 s in the test (`SOJOURN_BUILDERS_POLL`).
- **people and objects**: bearings measured against positions; arriving before the first fill (held back 3 s), the
  list says "looking"; once filled, its own item the only one focused and the last focus event, by UI Automation and
  MSAA; the `sofa` renamed by Touch from the list: unchanged while she's in it, its new name on F5 (the item she's on,
  read), its parts named for it, and renamed back by Enter on its part, followed by the list while she's in the parts.
- **people beside chat, friends on Alt+2**: Tab from Say into People nearby, its menu and Control+D, the list left
  alone while the visitor walks off and current again from Say; Alt+2 to Friends; View's Friends and Conversations;
  Control+Tab with none open.
- **names a screen reader can't say** (the app runs with `SOJOURN_TEST_NAMES=1`: the local grid has no display names,
  so `SojournTestNames display` gives the visitor one in mathematical bold script with a sparkle): its line read as
  "Marigold: ..."; `//find marigold` and People nearby by the plain name; Alt+0's People's names row read and stepped
  by Enter, said, and the next line "Marigold (Walk Visitor): ..."; the username alone; as written; a display name of
  symbols alone said as the username; `//profile marigold` naming them so, with the display name as written. Put back
  after. The folding itself: `tools/namecheck` (`docs/access-app.md` > People's names).
- **the renderer out of sight** (the app runs with `SOJOURN_OFFSCREEN_LOSE_AFTER=15`, so its GPU is "lost" once first):
  back with one loss counted, unseen; `facebox` met by `SojournCollision collide` and `SojournView collide` at the
  same distance; two touches through the person's confirmation (one on face 4, the far side; a plain one on the face
  toward the eyes), the box reporting both; then `saveSnapshot` gives a picture that isn't flat, and the view is drawn
  whole for the next 10 minutes of the run.
- **keys**: F1's window (every key, Escape back to Say), Ctrl+Backspace, Ctrl+R, F6 muting.
- **the assistant's last answer**: a two-paragraph answer put on the panel by the agent API, its paragraphs on lines
  of their own in Alt+9's history, Ctrl+Shift+L saying it copied every word (the count is the check: the clipboard is
  left alone), Read-out's item with its key.
- **the menu bar and the review's new keys**: the World, View and Help menus with each item's key shown (QuireUia's
  `get` gives UI Automation's access and accelerator keys), items doing what their keys do, the context menus' keys,
  Control+1 to 9, a notice's keys on its Applications key, Escape from Notices back where Control+N came from,
  the no-conversations line, Control+Page Up and Down, the StatusBar with the location; World > Away on and off, and
  picked while away by itself (the test's own `//awaybyitself`, with `SOJOURN_TEST_AWAY_BY_ITSELF=1`: posted keys
  can't be waited out) saying "Away." and leaving it hers. Alt alone and F10 aren't
  pressed (WinForms opens the menu bar for them only in the foreground window, which a hidden desktop never has).
- **settings**: Alt+0's groups: Page Down through all of them, each heading said and selected and the list named for it, round
  both ends; the list of groups a Tab away by arrows and a letter, back by Tab and Enter; a heading's Enter, Left and Right;
  back on the same row after leaving, and Alt+0 pressed there; every registered setting with a row in a group or left out on
  purpose, Everything being all the rows and only those, A to Z. Then the rows (no two starting with the same three words,
  Right and Left stepping), SojournSettings
  refusing to lower `access_answers_without_key`, the music and world sounds starting at 0.15 and 0.5 (applied once),
  the music's volume stepped, `//status music`; the answers-without-a-key row and its description in plain words; the
  sound output row stepping the default and the first device, Ctrl+Shift+O (world audio goes to a file whatever is
  chosen, so the PC's devices are never played to).
- **my profile, notes**: `//profile`, its boxes changed and saved by Control+S and read back from the grid; Escape with changes asking; a picture uploaded from the window, its fee confirmed and the
  focus back there; chosen by name, the first row a picture and the last taking it off; a texture's Use as your profile picture; a pick made, read, its words changed in place, deleted through Notices
  and back in the window; notes saved as the window closes, there on opening again, emptied through Notices; an interest set alone leaving the others; one too long refused in words.
- **chat logs**: nearby chat and an IM in their files, with the date's line; a conversation closed and opened again starting with its earlier lines; a spell of incognito in neither the files nor a reopened tab; conversations only, and off, written to no file but still remembered this session; Read-out > Chat logs reading one at its newest line, read-only; Delete through Notices; the assistant's rules naming them.
- **search's further pages, people further off, links in words**: Category and Day only where they apply and a Tab apart; a page of one (`SOJOURN_TEST_GROUPS_PAGE`) with its last row, Enter on it; a friend next door listed at 512 metres and not at 96; a parcel's link and a place's said and written as their kinds and names, and Enter on the line still teleporting.
- **small things from the gaps**: `//voice mute` with voice off said so; `:waves` as an emote, `:)` as itself, in nearby chat and an IM; `//find` saying every match; Objects' Sort A to Z and back; Stand up on what she's on; Show: Gestures; the status bar's parcel; Help's Newer build? both ways; World's Log out asked and Escape staying, then (the last step) going, a fresh process at the login window with the form filled in, the cache marked before it cleared as that process starts (`cache/render` kept, where the run has a renderer).
- **the session itself: its log, the cache, another window**: `//log` reading this session's log in a read-only window, as
  Send a log would send it (no records as JSON), Escape back; `//clearcache` marking the cache, said with its size, Help's
  item there, `//clearcache` again taking it back; `//newwindow` starting another process of the app at the login window
  (killed again).
- **the window held** (a few seconds): `//holdwindow 2` (the test's own command) logged when it ends and not said;
  `//holdwindow 7` said as the window not answering, then back, and logged (`WindowWatch`).
- **settings typed and in words**: a switch stepped (Group invitations turned away), a number typed (Hover height, its range in
  the question), the keywords typed and in the op, an auto response typed and confirmed by her own key. The settings step also
  checks no row says only the assistant can change it.
- **the quit question**: Alt+F4 asks, Escape stays.
- **a script menu**, **a text box**, **a permission question**: answered by keys; a menu's announcement said again
  when a key cuts it off (not when silenced by Control alone, nor once answered in Notices); a menu of twelve read top row first, minus and
  equals pressing the bottom row's Two and Three; a menu of five (`fmenu5`: Back, Main, More, Tea, Cake), its short top row first ("1 Tea, 2
  Cake, 3 Back"), its buttons, Applications menu and the agent API's `rows` the same, 1 pressing Tea, then with `access_menu_order` as
  listed "1 Back ... 4 Tea", 4 pressing Tea; the fixture's `fmenuchat` menu, whose words it also says to her in chat (a freight HUD's way), both cut by
  typing: its words said three times in all (the menu, the chat line, said again once), not four.
- **a dance machine's menu, ignored**: the fixture's `fdance` menu, sent again after each pick: answered by 1, the
  new one picked by itself; Delete Ignore in its keys, Ignore (Delete) on its Applications menu; Delete ignores it
  (the object hears nothing), said with what's left, the focus on the offer under it, then none.
- **inventory**: fixtures made through the agent API, then by keys only: the tree as an MSAA reader is told it (as
  first shown, after F5, inside a folder), search, a notecard edited and saved, marks, cut, copy and paste, wear and
  take off, Show: Worn (a worn body part's Delete refused at once), rez on the ground, unbox (a crate of two
  notecards, both in the new folder: "2 of 2", by `copyAllFromContents`), give through the picker
  and the confirmation, and the run's folders deleted through the confirmation (cancelled once first: only
  "Cancelled.", the focus back in the tree; a worn item in the folder taken off first, as its confirmation says).
- **notecards with things in them** (`ACCESS_STEPS=notecards`; about a minute, no renderer needed): the visitor's
  `embedcard` offers a card holding a landmark and a notecard, written as the official viewer writes them, each at its
  place in the text. By keys: markers in the text, what it holds said on opening, Tab to the list, Enter copying the
  landmark out and Enter again teleporting by it, the notecard copied and opened from its copy, Escape back; Control+S
  keeping both; a marker taken out coming back at the end, said. By the ops: a rewrite with no places in it keeping both
  (the new asset's embedded block byte for byte the old one's, read from the grid's `Asset.db`), `append`, a copy out
  after all that, and the same card in a box through `object.content.save`, which doesn't ask in her own box. The card in the box by keys
  (Objects, Contents, Enter): what it holds said and listed, Enter copying the landmark out of it there. Then by keys on the
  card in her inventory: a landmark copied (Control+C) and put in at the caret by Control+Shift+V, its marker numbered apart
  from the one of the same name, its line saying it goes in; the inner card marked by Delete, its line saying so; one save
  doing both, said; the grid's card holding the two landmarks, the kept one's block byte for byte as it came, the window and
  list read again, the new one copying out. Only the local grid: Second Life still has to show a save and a copy out on a
  real card, no-copy items with a shadow_id among them, and a card saved with something put in (OpenSim's copy out goes by
  the item's id in its owner's inventory, not by the card's block).
- **a no-modify notecard** (`ACCESS_STEPS=no-modify`; under a minute): the visitor's `nomodcard` offers a card whose next
  owner may copy and transfer it but not modify it. From the inventory it opens read only, said so, typing and Control+S
  changing nothing and Escape closing it without asking; put in her box, `object.content.get` says `can_modify` false
  and `object.content.save` is refused in words naming it.
- **every part**: the `treasure` chest's four parts listed and named, Enter on the lid heard by its script (not the
  root's), its faces (with the renderer "The top, face 0", Enter there heard as face 0; without, the list says it needs
  the view), the object's line saying touchable and the menu's Touch landing on the lid, `//touch` by name, by part and by face.
- **objects: details, the filter, past the nearest, what people wear** (`ACCESS_STEPS=objects:`, with the next; about 2 minutes, no
  renderer needed): the visitor's boxes (`boxes NAME N X Y Z`) until over 60 are in range and one further (`descr`, with a word
  only its description has). The More row, Enter on it reading the first thing added; Control+F's filter finding that one past the
  page, its count said, the list named for it; Alt+Enter's details; a thing not hers offering no Take, Delete or Return, and the
  Delete key saying so; no match said; Escape back in the whole list; the visitor's `pet` worn, listed by Show's third choice, whose
  and where, Touch heard by its script, Pay on its menu and nothing that moves it, its details and parts.
- **objects: a friend's thing, taken, deleted, returned**: a pal (`tp`, `rights ID on`, `rez`) leaves a box she may edit. Take,
  Delete and Return offered; Return with no letter, second from the end, reached by Up twice; its confirmation naming the owner
  and cancelled; Take's the same; Delete confirmed, OpenSim's refusal said. The About Land step returns the visitor's box from her parcel for real.
- **what a friend points at** (`ACCESS_STEPS=points at`; about 2 minutes, no renderer needed): the visitor's box and `treasure`
  chest; Hear what they point at on its menu, said with what to ask of them; the visitor's `point` (a PointAt and a LookAt of
  type select, as the official viewer's right click) said once, with where and the key, the focus staying in Say;
  Control+Shift+P on it in Objects, marked; the chest's lid pointed at said as part 2, a `beam` meanwhile not said,
  Control+Shift+P on the lid in Parts with the chest's line naming the part, Enter heard by the lid's script; a beam with
  nothing selected said; a filter hiding it cleared by Control+Shift+P; a pal's pointing claimed as the visitor's (printed:
  the local grid passes it on); Stop hearing on the menu, then nothing said; `//pointing NAME` saying the last minute's,
  `//pointing`, `//pointing off`.
- **media nearby: screens and web pages** (`ACCESS_STEPS=media nearby`; about a minute, no renderer needed): the visitor's
  screens (`media NAME X Y Z URL...`, `mediaurl ID URL...`): the log's sites without the address's key, Alt+Shift+8's lines, the
  menu leading with Play it here then Open, Open on O, a page changing and one coming on after a touch said, `//media` and
  `//media open`, Alt+7's mark, the assistant's list and confirmed open; with `python tools/media.py fixtures` on the grid,
  the parcel's media, its line's menu and the 100 m range. No browser comes up (`SOJOURN_NO_BROWSER`), and no page is
  loaded, so the sites are made up.
- **a screen played here** (`ACCESS_STEPS=screen played`; about a minute, no renderer needed; starts `tools/media.py`'s
  test site itself unless `serve` is up; ffmpeg makes its video once): the visitor's screen 5 m to her right showing the
  site's `screen.mp4` (H.264 and AAC, a 19 kHz tone at -50 dBFS, so nothing anyone could hear leaves the PC's speakers
  even if WebView2's own output weren't held quiet). Play it here on its menu, said with F8 and Shift+F8; the app's
  `SojournMedia status`: its sound captured, the page heard; the marker of WebView2's sound held while it plays; the
  tone in `heard.wav` from her right (19 kHz: the head model's shadow makes the sides far apart); the log naming it and
  its site, not the address's key, not the app's own navigations as her presses, no "didn't load" for a video whose
  player cuts its navigation off; ", playing here" on its line. The screen going on to `screen.html`: followed and said,
  its title said. F8: the focus in its page (a Pane named for its title), its Press me button found by UI Automation in
  the app's window, F8 posted into the page bringing her back to Say. `//media stop`: said, nothing plays, the marker gone,
  the tone gone. The assistant's play asking her first, playing once confirmed; Shift+F8 stopping it; `//media play
  NAME`; a teleport stopping it, said; the screen taken away stopping it, said. Not reached: a real screen reader in the
  page; the watcher putting WebView2's sound back after a kill (checked by hand, 2026-12-14: `--screen-restore` on a
  marker left by a dead process, then a new WebView2's session at full).
- **pointing at something herself** (`ACCESS_STEPS=pointing at something`; about 2 minutes, no renderer needed): the visitor's box behind her
  and a `treasure` chest; Point at on Objects' menu, a UI Automation invoke of it refused and nothing sent; Control+P turning her
  to face the box, said, the visitor's `effects` (its `camera on`, or the region holds back beams) getting a PointAt and a
  LookAt of type select at it from her and a beam each second; Stop pointing on the menu then, Control+P stopping it, the
  visitor getting both cleared and the beam ended, no beam after; the lid from Parts (its menu's Point at, the PointAt at the lid itself), then the box from Objects moving it there;
  `//point`, `//point NAME` again (another minute), `//go 4 left` ending it as she moved away, the box derezzed ending it,
  `//point off` with nothing pointed at.
- **one person's worn things and animations** (`ACCESS_STEPS=worn things and animations`; under a minute): the visitor's `pet`
  and `animate dance1`; What they wear on its menu going to Objects named "What Walk Visitor wears", the pet's line with
  where and touchable and no distance, Show saying whose, Touch heard by its script; Their animations naming dance1; Alt+7
  back to things nearby.
- **her own animations and what dances her** (`ACCESS_STEPS=her own animations`; about 2 minutes, no renderer needed): the
  visitor's `dancer` (a dance machine) and one worn as a HUD, and its `danceball`, each dancing her with the visitor's own
  looping dances (OpenSim's copies of Second Life's dances don't loop, so a viewer stops them after 3 s); Control+Shift+N
  standing and dancing; "Dancing, from ..." once, nothing for the playlist's next dance straight after or a second after the
  last, the HUD taking over in one line naming it and its owner (from its question: the grid keeps the HUD out of view),
  Stop all animations naming it and nothing said after, the HUD's try after it refused; `//animations off` and `on`; the
  dance ball sat on and stood up from; `//animations NAME`.
- **groups: a title, its notices** (`ACCESS_STEPS=groups:` runs both groups steps; under a minute, no renderer needed): a
  group of hers ("Access Titles", or the account set's first name: groups' names are the grid's), made once and kept on the
  grid; two titles listed by Choose your title, the worn one said so, another worn by Enter and the session's `titles`
  following; About saying it; Receive off and on; the visitor's group (also kept, as the local grid's power to send notices
  goes by the title worn), a notice sent to it read from the archive and Escape back to the list; the visitor invited from
  People nearby (Everyone, when a role is asked). OpenSim's own behaviour on titles and notices; only Second Life shows a tag
  changing over someone's head.
- **groups: running one**: on her group, her Owners title worn and a Greeters role kept there, the visitor invited and joined
  (the visitor's `group accept`) and speaking in its chat: Members... a window, her row "you", Find narrowing it; Enter on the
  visitor, Roles, Eject and Ban first; Greeters given and taken by Roles, each behind her confirmation, the grid following, the
  focus back in the window; Ban saying this grid has none; Escape closing it; Who's in its chat listing them both (the visitor as one who's spoken there: OpenSim's own list names only her); Eject behind
  her confirmation, the grid and the list following; a notecard copied and pasted into New notice, sent behind her
  confirmation, arriving with Keep as its first key and kept, then taken again from the archive (copies counted in
  Notecards); Invite someone into Greeters, its confirmation cancelled; New group up to its confirmation (L$100 said),
  cancelled, nothing made. Bans aren't on OpenSim, so only Second Life runs them.
- **groups: settings and roles** (`ACCESS_STEPS=groups: settings`; about 2 minutes, no renderer needed): her Owners title worn;
  the group menu's Settings and roles a window, its controls named, General's six rows; Show in search stepped by Right and
  Left, Anyone can join and Cost to join (typed) each behind her confirmation, the charter written in its box of several lines
  (Control+Enter), each said back and checked in the grid's `groups.db` (the profile op answers from what was last sent for 10 s
  on OpenSim); a role made by Alt+N, its tab shown and its rows; its title typed; Page Down to Membership; Invite people turned
  on by Right; Give members any role asking first with the viewer's warning, cancelled; Manage the ban list bringing Eject and
  Take members off roles, Eject then refused; the role renamed, its abilities kept; Delete this role behind her confirmation;
  Escape; the members' Save the list (Alt+S) writing its CSV into the run's files folder. Its role and settings put back after
  (and an interrupted run's role, Ushers or Hosts and a nonce, deleted first).
- **scripts: a new one, moving around in it, inside an object, its errors** (`ACCESS_STEPS=scripts:`; about 2 minutes, no renderer
  needed): New script on the Scripts folder and its starting text; Control+L, Control+F, F3 and Shift+F3 round the ends, Control+G,
  F8 with nothing; Control+H's Replace window (Find next by Enter, Replace, Match case finding nothing, Replace all saying how many and
  where, Escape, Control+Z undoing it); Control+Shift+S a copy to a file and Control+O a file's text in place of the changes, asked
  first, then saved (the run's `files` folder as `SOJOURN_TEST_FILES`, for Windows' Save and Open windows); put in a box of hers (the
  script is deleted from nothing: it stays in the test account's Scripts until the next run's sweep), Objects' Contents
  landing in the Content tab's list, Enter opening it from the object, a syntax error saved through the confirmation, back in the
  editor, the errors said and F8 on one; fixed, compiled; Mono ticked with its description, Alt+M turning it off (said, the focus left in
  the text) and a save, the `vm` the grid then reports printed (the local grid says Mono whatever was asked); Alt+R stopping and running it, the grid asked; Alt+E resetting it, its
  `state_entry` heard again by the visitor; Mono back on and Escape asking first; Space marking it (still running) and unmarking
  it, its menu's Stop running and Start running; `//touch` making it say a line on the debug channel,
  read out and in the history, not said again for the same words, nothing with the switch off, said with it on (its third touch on
  says other words, so the half minute the same words stay unsaid isn't sat out; that they're said again after it isn't checked); the visitor's `whoops`
  never read out. Second Life's compiler has its own wording and numbers its lines from nought, which the code allows for without
  the local grid showing it; a real run-time error there is still to be seen.
- **your HUDs**: a two-prim HUD made and worn (its script put in through the confirmation by keys); named by
  Ctrl+Shift+W and `//outfit`; `//touch Play` presses its button by name (SojournHud press), as the blind tester
  presses hers; Show: Your HUDs lists its parts; Enter on its button heard by its script; Delete takes it off. With
  `ACCESS_SOFTWARE=1` (on the processor, nothing drawn between pictures, as on her PC) the `//touch` comes before
  anything has drawn the region, the case that lost her HUD after borders (2026-11-11): before the fix it failed
  there with her words, "Nothing called Play within 10 metres or on your HUDs"; on the GPU the idle frames hide it.
- **a HUD that's one picture of buttons**: a painted driver panel (a title and four labelled buttons, uploaded) on one
  thin box worn at HUD Center, its script saying the face and llDetectedTouchST of each touch. SojournHud look draws it
  out of sight (red where the brake is painted); its parts end with the reading line; its faces are only "The front,
  face 4", Enter there heard in its middle; buttons saved as the assistant saves them (one off the panel dropped)
  listed by name, number and place; Enter on two of them and `//touch reverse` heard where they were meant (all four
  presses fit one way the face lies within 0.03 of ST: 0.001 measured); describing it gets its picture. With
  `ACCESS_RELAY`: Enter on the reading line, the assistant's reply, the four labels listed, its Brake landing inside
  the painted brake, and Control+D's description naming the buttons. Earlier runs' test HUDs still worn are taken off
  first (they'd cover its middle). 51 of 51 with the relay on the GPU, 49 of 49 on the processor (`ACCESS_NO_GPU=1`),
  2026-11-01.
- **gestures**: two made and activated through the agent API; a trigger typed in Say playing its gesture (the visitor
  hears its line from her, the clap on her avatar, the trigger never said, her line read back), a replacement said in
  its place, Ctrl+Shift+G's menu with triggers as keys playing one, World > Gestures, the inventory's words, Play and
  Deactivate (its trigger then said as typed) and Activate again.
- **placing by words**: a block rezzed "a metre to my left" (within 0.3 m, on the ground), then moved "by 50 cm up".
- **auto-sit** (about 2 minutes, no renderer needed): a box of hers made Atelier's seat by `//autosit NAME`, the first seat
  turning it on, said, and on the agent API with its region; a teleport to Atelier East neither sits her nor says anything;
  back into Atelier she's sat on it by itself, said; standing up stays stood; a teleport within Atelier doesn't sit her;
  Control+Shift+S off, said, and a teleport there and back leaves her standing; on again, said with its seat; Objects' menu
  on the box has Stop auto-sitting on it. Forgotten and off again after, the box deleted (later steps teleport about Atelier).
  Not run: a login (it would need the app started again) or a teleport home.
- **exporting and importing** (about 2 minutes, no renderer needed): a two-part build of hers exported by `//export NAME` as
  a backup, then `as xml` and `as dae`, each said and written to the run's `files` folder (`SOJOURN_TEST_FILES`); the XML
  LLSD with both prims; the model read back by the app's own upload (`uploadLook`: two parts, triangles); the backup and
  the XML imported by `//import PATH`, each a new two-part object named as hers, said and edited; the visitor's fixture,
  opened in the build editor, refused by `export`, saying why. What it made it deletes. Textures she made aren't in it
  (the build is plywood): a texture's way out is `docs/building.md`'s backup check.
- **building a linked object**, **building: copying settings**, **building: locked, repeats per metre, flip and the Features
  rows** (`ACCESS_STEPS=building` runs them with the first; each checks the region as well as what's said) and **going by name,
  and blocking by name** (`//go` by a number, xyz, person, object and a name alone; `//block`, `//blocks`, `//unblock`).
- **building what she wears** (about a minute, no renderer needed; with `building`): a two-prim HUD with a script worn at HUD
  Bottom Left and a box on her chest. Objects' menu in what she wears has Edit (build) and Contents; arriving says where it's
  worn; the Object tab's position from there and no physical, temporary or phantom; physical, take, delete, duplicate, link,
  move by words and turn without an axis said plainly, still worn; its description; position z 0.12 and turn 90 around x each
  said, read back from the region's `attach_offset` and `attach_rot`, and undone; its script opened from Content and saved
  through the confirmation (the visitor hears it start); a notecard pasted in from its Contents; Control+B on its button in
  its parts, `face front` as on the screen, colour red; on the chest box, faces by number, `position 0 0 0.1` from Chest, and
  the agent API's region `pos` 5 cm higher landing as the offset 5 cm higher.
- **building with her own hands** (about 2 minutes; the faces need no renderer, so it runs the same with
  `ACCESS_NO_RENDER=1`): Control+B's editor and its controls named; by typed commands, a box made 2 metres ahead with
  its underside on the ground, named, sized, hollowed and coloured, each said back once the region shows it; `face top`
  by direction and full bright on it, then all sides saying that face apart; `object` reading its tab; Right and Left on
  Phantom in the settings list; moved by 50 cm up (half a metre higher, said floating above the ground), turned 90 and
  undone; temporary cancelled at its confirmation (still not temporary); a cylinder made a metre to her left, linked to
  the box and unlinked; the faces list by direction; both deleted through the confirmation. Leftovers of an
  interrupted run (named Access Build or Access Leg) are taken into the inventory first and last.
- **uploads** (no renderer needed; the run sets `SOJOURN_TEST_UPLOAD_FEE` so pictures and models are confirmed at L$0,
  a sound's clips at L$10 each against a pretend balance of L$100, and animations cost L$500 on the free grid; its
  files made by `upload_fixtures`): a text file refused in words; a 40-second FLAC (made by ffmpeg where the PC has it)
  read by Windows and offered as 2 clips, then Escape; Build's Upload a file showing Control+U, Escape in Windows' Open window uploading nothing; a PNG
  by Control+U and the Open window (QuireUia sets its File name box and clicks Open), its size, resizing,
  see-through parts and fee said, renamed, confirmed in Notices, said and selected in the inventory; a stereo WAV by a
  folder's Upload a file here, said as stereo made mono, free, landing in that folder and selected in the tree where
  the focus is (from the inventory's tree: over a search left showing nothing new is selected, by design, so a step
  that searches clears it after, `clear_search`); a BVH refused for L$; a glTF cube by `//upload PATH`, its triangles and size, a scale of 2 said, Weigh
  it's land impact, its confirmation cancelled (nothing in Objects) and then confirmed; a 75-second WAV (a tone of its
  own in each 29.9-second part) by `//upload PATH`, offered as 3 clips at L$10 each, L$30 in all, a length of 20 saying
  4, renamed, with the notecard, one confirmation for the set, each clip said as it lands, the result with the new
  folder in Sounds, the three clips and the notecard (listing them in order) in it, and each clip's asset (read from the
  grid's `Asset.db`, decoded by ffmpeg where the PC has it) its part's tone and length. It deletes what it uploaded.
  Not reached: Second Life's real fees, its mesh upload rights, a 2048 picture, the quiet cuts (checked on synthetic
  notes outside the test: each fell just before an attack), a clip failing partway.
- **About Land, her own parcel** (`ACCESS_STEPS=About Land`; about 2 minutes, no renderer needed): Estate Keeper, the
  estate's owner, logs in as a second visitor bot (`land` commands in `tools/visitor`), divides `LAND_PLOT` (24 by 24
  m at Atelier's south-west, away from the other steps' spots) off Atelier and puts it up for sale to the tester for
  L$0; she teleports onto it. By keys: Control+L saying whose it is, that it's for sale to her and where she is on it,
  its controls named; `buy` confirmed in Notices, then hers in the region; its name said back once the region has it;
  `general` read; `where`; Options' Anyone can fly stepped by Right and Left in the settings list (the region checked
  each way); a category, a landing point and routing; the visitor banned for an hour by name, confirmed, the until
  said and in the region's list, the Access tab listing him, Delete on his row lifting it after the confirmation, the
  focus back in the list; an allow cancelled at the confirmation; a box of hers counted on the Objects tab, with who
  owns what; the visitor's box on her parcel, Return offered on Objects' menu, cancelled, confirmed and gone from the region; the covenant and the region read; for sale for L$100 confirmed and then not for sale; a divide cancelled;
  abandoned through the confirmation (the Keeper's again); passes sold by the Keeper and one bought; Escape back to
  Say; `//land where` from Say. After, and before it starts (an interrupted run's leftovers), the Keeper reclaims what
  isn't his and joins Atelier into one parcel again; the box is taken and she's back where she was. Skipped, said so,
  while Estate Keeper is on the grid (`tools/land.py` running).
- **the estate from the keys** (`ACCESS_STEPS=the estate`; about 3 minutes, no renderer needed): Estate Keeper as a second
  visitor bot (`estate manager add|remove`, `estate unban` in `tools/visitor`). Not a manager: the Estate tab says so, `kick
  NAME` says only its owner and managers may, the visitor's menu has no estate items. Made a manager (the region says so at its
  handshake: a teleport to Atelier East and back): the tab says it, its tools listed; the second pal brought beside her, Eject
  from estate and then Ban from estate from its menu, each behind her confirmation, the pal out of the region (logged in again
  after when the kick logged it out); Delete on its row lifting the ban; `estate ban NAME` and `estate unban NAME` on the other
  account set's visitor, offline; `restart` and `send everyone home` cancelled at their confirmations; `message WORDS` heard by
  the visitor; a message over 254 bytes refused in words. After: her manager's place and the bans taken back by the Keeper, the
  pal back at its spot, a teleport out and back so later steps meet her as no manager. Skipped while Estate Keeper is on the
  grid.
- **favorites in the inventory** (needs nothing of the view): against `AisStandIn`, a stand-in for Second Life's
  inventory service that the test serves on a free port and hands the app as `SOJOURN_TEST_AIS` (Core's InventoryMeta
  uses it only where the region offers no InventoryAPIv3, so never on Second Life). Checked: the app reads every
  favourite by itself after logging in; an item's words without and with "favorite"; Ctrl+Shift+F adding one, sent as
  the viewer sends it; a folder's Applications key adding it; Show: Favorites by keys, its count said, the item with its
  folder and no "favorite" on each, the folder as a folder; one marked "in another viewer" (put in the stand-in) absent
  until F5 reads them again; Right opening the favourite folder onto its contents; Enter opening a notecard from the
  list; Ctrl+Shift+F there removing it (sent as an undefined "favorite", as the viewer unmarks) and it leaving the list.
  `ACCESS_NO_AIS=1` runs without the stand-in, as on OpenSim: Ctrl+Shift+F and Show: Favorites say favourites aren't on
  this grid. The stand-in answers in the service's shape but flat (every flag under the top folder): the real
  service's nesting, its 403 on a big subtree, its timing and whether Second Life copies a mark with an item are only
  checked on Second Life (`docs/inventory.md` > Checks only Second Life can do).
- **a route kept from before the app closed** (with the last, as it logs out and in; 2026-12-05): `//record` and a note,
  `route-recording.txt` in the account's state dir starting "Starts in" with the note in it; the app closed and started
  again, Enter at the login form: said once after arriving that a route wasn't saved when it closed, with `//record
  save NAME` and `//record discard`; `//record` saying the route from before comes first instead of starting; `//record
  save NAME` saving it, the notecard holding the note, the file gone; then `//record` starting a new one (discarded).
- **favorite landmarks at login** (last, as it logs out and in): a landmark of where the tester stands made in the
  Favorites bar (`SojournPeople addFavorite`), `favorite-starts.json` written for the account with its region, Places
  naming the folder "Favorites bar"; then a `//tp` away, the app closed, started again without `--autologin`, Alt+S to
  Start at, Down past My last location and Home to "Access Start ..., favorites bar", Enter, and the tester arriving
  within 5 m of the landmark.
- **two inventory panes**: Alt+4 again reading the first, Alt+Shift+4 opening the second, a search there, Ctrl+M moving
  marked notecards across, Ctrl+W closing it.
- **inventory housekeeping and putting herself right**: F5 asking the grid; a card deleted and a folder (with a card in it) moved
  to the Trash in the grid's own inventory database behind the app (`inventory_db_change`, as another viewer leaves them): both
  still there before F5, then F5 saying something wasn't there any more, the card gone from the store and the tree's search, the
  folder in the Trash with its card; Search by: a card's description word found by nothing by name, "Nothing made by" by Creator,
  "1 found" by Description, and what she made by Creator with her own name, then back on Name; Sort by date on an item's menu
  (the setting following, the newest card first in its folder) and Sort by name back; Expand all by the number pad's star on the
  run's folder, said, and Collapse all from its menu; an object attached to Chest by the point list; Play on
  a sound and an animation from the Library where it has them (the animation seen on her, then `//stopanimations`); `//emptytrash`
  cancelled, then confirmed, a card sent to the Trash by Delete gone; a card in Lost and Found, Empty Lost and Found on its menu,
  `//emptylostandfound` cancelled then confirmed, the folder empty and still Lost and Found; `//rebake`, `//hover`, `//maturity`,
  `//status health` and `//displayname`'s words. It empties the test account's Trash and Lost and Found. Second Life alone shows a
  display name changed, a rating changed, real hover, health sent, and F5 against the real inventory service's replies.
- **folders given, deleted from the tree, links, outfits and landmarks**: a folder holding only two folders with a card
  each given to the visitor (the confirmation counting 2 items and 2 folders, the answer saying what went, the visitor
  offered it); a folder of 43 folders refused before any confirmation, saying 42; a folder deleted from the tree itself
  (not a search) gone from the tree at once, its move sent to `AisStandIn` and waited for; one the stand-in refuses
  (409) said plainly and left where it was, in the inventory and the tree; Paste as link making a link in another
  folder, the card staying; `//saveoutfit` making a folder in My Outfits with a link per thing worn; a calling card
  the visitor made and gave (`callingcard`): its menu's Their profile on Enter and Their actions..., Enter opening the
  visitor's profile, Their actions a person's (Send IM, Offer teleport); a landmark's About
  the place (its parcel's rating, owner and size, where it lands, her notes). With the stand-in serving, every move,
  rename and item change in the run goes to it first and then to OpenSim by UDP; the real service's answers to them are
  only seen on Second Life.
- **incognito**: on and said, the title without the region, SojournSettings refusing it off, a line read out but not
  logged, off.
- **voice keys**: without voice F4, Ctrl+Shift+V and Ctrl+F4 say so; with `ACCESS_VOICE=1`, F4 opening and closing the mic with
  its clicks, Shift+F4's modes, Ctrl+Shift+V.
- **people in voice, to act on**: without voice, `//voice people` says so; with `ACCESS_VOICE=1` (the mixer needn't be up:
  then nobody else is in voice and the connection retries; `SOJOURN_VOICE_MIC_FILE=none` keeps the PC's mic closed),
  Ctrl+F4's menu (its people or "Nobody else in voice", then Mute everyone else, Unmute everyone, Reconnect voice),
  Escape, `//voice mute all` and `unmute all` said and in `SojournVoice status`, `//voice reconnect` said with its
  outcome.
- **voice calls she starts**: without voice, a friend's Call in voice and Start a voice conference there and saying voice
  isn't running, `//voice call` too; with `ACCESS_VOICE=1`, Call in voice on a friend and Call the group in voice (V) said
  as they start and then why they didn't go through (OpenSim answers "call" with 400), `//voice call` alone saying how,
  a test call (`SojournVoice testCall`) with Control+Shift+V saying she's calling and Control+F4 ending with Leave the
  call; with the mixer up (`tools/grid.py voice up`), Voice Friend as a console session (`tools/probe.py`'s host, port
  9731) in her calls: its joining said as an answer and its leaving as hanging up, a group's call said with nobody in it
  yet, its joining and leaving, and the group's Leave the voice call (V); without the mixer, `//voice hangup` instead.
- **a voice call to her ringing** (under a minute, no renderer or mixer needed): Alt+0's Call sound row, medium by
  default, playing the ring at its new level; with `ACCESS_VOICE=1`, the visitor calling her (`SojournVoice testInvite`,
  through her call switches): said, the ring (`EarCall`) at once at its level and again 3 s on, not the viewer's own call
  sound (`SojournAudio sources`); declined by the agent API while a ring sounds, that ring gone from the sources within
  half a second (before it would have ended) and none after; called again, `//voice answer` with no ring after, then the
  local grid's refusal said. Without voice only the row.
- **a seat's script starting over at a border**: the visitor's Restart Kart (`kart ... restart 1`: it looks at its
  region every 0.2 s while sat on, OpenSim giving its script nothing usable at a crossing, and on a new one stops, lets
  go of her keys and asks for them again, as her train's re-run sit did on Second Life) driven by a held Up, let go short
  of Atelier's east border so it coasts over; once it stands still, "Restart Kart's script started over as you crossed
  into Atelier East, as if you'd just sat on it, so it's stopped. It has your keys." and nothing of the keys let go. On
  the local grid the karts' own crossings re-take nothing (seen 2026-11-28), so the other border steps don't hear it.
- **a worn copy of what she sits on**: seated on the visitor's Twin Kart, wearing a box also called Twin Kart whose
  script speaks on her word (`/7312 speak`): "Twin Kart, worn: Driver missing! stopping..."; the kart's own line not
  marked.
- **a worn script's keys over a teleport**: a box worn on her right hand whose script takes the mouse button, a `//tp`,
  and walk mode's Enter still clicks for it (a teleport's end had cleared every take, and on Second Life no region
  sends an attachment's again: the blind tester's tour HUDs, 2026-11-27); then the script takes it passed on, and Enter
  clicks for that too. The teleport stays in Atelier: into another region OpenSim has the old region let go of the take
  as she leaves and the new one never send it, though it holds it, so any viewer's counts read none there (seen
  2026-11-28); Second Life sends neither.
- **walking**, **a teleport**, **the assistant's walk**: a `//go`, Ctrl+Shift+H and a `//tp` checked against the
  region's positions; the session's autopilot stopping about its stop distance short (the step's name is older: since
  2026-12-04 the assistant here walks as `//go` does, checked in walking round dancers and people sitting, and the
  session's autopilot is the VR client's assistant's, keep in place's and an agent driving the app's). Walking also has a `//go` onto a
  plinth with no steps and a wall put across the way once she's walking, and checks the session log's lines for it
  (`docs/access-app.md` > Walk mode > Why a walk went as it did, in her log): the plan, the planner's reasons, the stuck
  line (the wall named from her shin up, the floor ahead, what's either side, the parcel by name and id), the line at
  her feet beside it (the walk log being on, at every stick: the wall by name, its triangles' nearest and its box), the
  plan made again from there counting the stuck spot, and the walk's end.
- **always running** (about a minute, no renderer needed): between TP_TO and PILOT_TO, a `//go` walked, then `//run` (said, the
  setting on) and a `//go` back seen running (the region's run animation on her) and faster than the walk; walk mode's held Up
  running without Shift; `//run` again walking, said, and held Up walking. OpenSim's autopilot turns running off as it starts,
  so the app sends it again after and half a second on (sent only at once, the walk kept its walk animation); 2026-11-08:
  3.2 m a second walking, 5.2 running. Second Life's autopilot is only seen there.
- **places and a route**: Go to region, a landmark made and teleported to from the tree, the history, regions around,
  and a route notecard played by `//route` to its last point. The history's second place has to be
  Go to region's: it missed that teleport one run in five until 2026-11-09 (`docs/access-app.md` > Local teleports
  reported failed), and the step then went on from her start, where the route's first walk goes into the visitor
  standing on the line and ended 7 m past the point (what that walk did: `docs/access-app.md`, at `//go`). The route
  now starts beside its first point whatever came before (teleported there if not, with a line saying so), so a miss
  fails its own check and not the route's.
- **a conference**: the visitor's `conferenceline` (a hand-made packet: dialog 0, a session that isn't the pair's, as Second
  Life sends one): said as a new conference, the focus staying, a tab not called a group, a reply recorded on that session
  with no "Not sent", Control+W; Friends' Start a conference asking who, Escape starting nothing, one alone refused, two
  marked saying why the local grid can't start one.
- **a person's actions, the same everywhere**: People nearby, Friends, an IM's Applications key, Search and the profile each
  offering the same items; a friend's edit right given and taken back by keys through the confirmation; Block and Unblock from
  Friends; `//block` on someone not nearby and `//unblock`, `//profile`, `//friend` by name.
- **search, profiles, pay**: people and places searched, a profile opened, Enter opening an IM, Pay asking the amount
  (the local grid has no money, so its refusal is what's said). Ctrl+G isn't tested (the clipboard is the person's
  desktop's).
- **more commands**: `//siminfo`, `//parcelinfo`, `//scriptinfo`, `//scriptinfo parcel` (the memory, or why not);
  `//thread //pause 60` named by `//threads`, stopped by `//kill`, then nothing running.
- **describing** (the test has no assistant, so the path without one): Ctrl+D and Ctrl+Shift+D saying it needs the
  assistant and what the lists know, `//describe more`; with the renderer, SojournDescribe's pictures of the visitor,
  the fixture box and here framed and named, the visitor's lit as at midday and here's in the place's own light;
  **describing a look as it loads** has the tester's moss-green worn box come out green lit as at midday, and again
  with a purple light 1.1 m from her front (0.6% green before the place's lights were left out, 2026-11-11). What
  the model makes of them is judged by hand (`docs/access.md` >
  M5), with a scratch driver like the test's that presses the keys with the assistant running and reads back
  what was announced.
- **review keys and arrivals**: Ctrl+[, Ctrl+], mark and copy, times in the history; Ctrl+Shift+A and the visitor
  walking out of chat range and back, both said.
- **sound as a map** (about 2 minutes, no renderer needed), by `SojournWalk status`' record of the cues sent: which
  earcon starts for what arrives and where it's placed, an Alt+0 change playing it, the mic's click, O's marks by clock
  face with each one's sound matched to its own item in the line (everything in range, not only the step's three),
  the beacon on the visitor and on a bench walked to until "Reached", a walk's destination on the beacon. It can't
  say whether they sound right.
- **someone's own IM sound** (under a minute, no renderer needed): People nearby's Applications key, IM sound for the
  visitor, the list on the usual sound with each sound played as Down reaches it, the ocean wave chosen and kept by
  the visitor's key; the visitor's IM then plays it at the IM's level and not the usual bells; `//imsound` says and
  changes it; the conversation's Applications key takes it back to the usual (which plays as Home reaches it), and the
  visitor's next IM rings the usual bells.
- **walk mode** (about 4 minutes; world audio to a file, `SOJOURN_VOICE_OUT_FILE`, never the speakers; walk log in
  `local/access-test/walk.log`): a seated border crossing on the visitor's `kart` (said, and a line in the history);
  a course the tester builds in
  Atelier East (a corridor with a stone floor, an opening in its west wall, its end a wall named Blue Door; a platform;
  a closed pen), where both collision models must agree within 2 cm on 33 rays, and then by keys: F3, F1, H, the
  sonar's words, a held Up past the opening and to Blocked at Blue Door, turns, A, T, Space, L, two held Downs back
  along the corridor and their stops (`walk_stop_told`: from the region's word that she's still, walk mode has her
  where it does, as fast as the status op answers for a second and a half, no footsteps after it, and V 0.2 s after
  it says "Standing still."; until 2026-11-24 walk mode carried her on for 0.8 s after it, at a speed taken from the
  region's last updates: 2.3 m in one run of this stop, nothing in the next, hence two), the drop off the
  platform; driving the visitor's `cart`; `//go` and the assistant's walk going round the wall, `//go` into the pen
  teleporting; a club on one floor slab over the ground there (walls, a door, tables, a bar, a stage up three steps, a
  plinth with none): `//go person` from a sofa stands up and walks up the steps to the visitor on the stage, no
  teleport, and to the visitor on the plinth as near as the way goes; following the visitor and losing it.
- **walk mode's warning, its name not in** (under a minute): Second Life sends no names with objects, and the tester's
  own new prims bring theirs, so the visitor puts a Green Gate (`rez NAME X Y Z size SX SY SZ`) on open ground in
  Atelier East and a held Up toward it must be warned of by name ("Green Gate, 4 metres."), not "Wall".
- **walking between floors** (under 2 minutes, no renderer needed): a two-storey house the tester builds in Atelier
  East's north-east, clear of the render scenes (a door with steps down to the ground, upstairs 3.2 m up over all but a
  stairwell along the north wall, 14 steps a metre wide between two walls, a balcony out over the ground): `//go person`
  to the visitor upstairs over her says "up 3 metres" and walks up, and back down to it under her; from outside,
  `//go xyz` onto the balcony, then to the ground under it; following the visitor upstairs ("With" it up there); a
  `//go xyz` to a point just under the upstairs slab, kept on the ground floor; outside, `//go` to a 9 m block by name
  (walked to its side), and following the visitor up on a pillar with no steps (at its foot, "... above you; no way up
  from here.", never "With"); the assistant's walk to a point upstairs; then where the house stood, a stage 13 m square
  with no steps, `//go person` to the visitor in its middle (walked to its foot on her side, level with it) and
  `//go Wide Stage` from off its south-west corner (to the bit of its foot nearest her), "as near as the way goes". Each
  ends on the right floor, said, with no teleport and no flying animation on her (OpenSim's autopilot flies to a point
  high over the ground: `Commands.AutoPilotTo`). Last, in the stage's place a deck 3 m up with no steps: `//go person`
  to the visitor in its middle is no way and teleports her up beside it (walking would leave her a storey under it).
- **walking and following up steps the model hasn't got** (`ACCESS_STEPS=follow`; about 2 minutes, no renderer
  needed): where the house stands in the step before, on a slab over the ground, a deck 2 m up and nine steps up to it
  between two walls, the steps and walls left out of the collision model by `SojournCollision unseen` (a test's op,
  there with `SOJOURN_TEST_UNSEEN=1`, which the run sets: the region has them, the model doesn't, as the blind
  tester's partner's steps on 2026-11-19). First, with the steps and walls still in the model, two rails over steps 2
  to 5 that only the model has (phantom, counted solid by `SojournCollision ghost`, the same switch's other op) leave
  a gap of half a metre, too tight for the planner; the east wall is cut to the steps below the rails, so above them
  the steps' east side is an edge over the slab; and the visitor is teleported onto the deck east of the steps' line,
  so straight at it from their foot runs up and off that side. `//go person` from the slab walks up through the rails
  by a way planned for a narrower body ("Walking ... up 2 metres: N stretches."; the plan line's "planned for a
  narrower body"), its why line still saying the planner's own way stops "too tight" beside the rails, and finishes
  beside it on the deck, never "out of reach", "Trying straight on" or coming down (her partner's steps on
  2026-11-22: in the model but cut off; on 1206 the walk went to the spot nearest across, a deck's edge, and off it; on
  1209 and 1212 to where the floors meet, the corner of their foot, and straight on from there, which ran along
  their side, up them once and off them once). The east wall is put back whole after. The visitor walks up onto the deck (`goto`); `//follow` from the slab goes
  its way ("Going the way ... went, up 2 metres.", then "With" it on the deck, never "no way up"), and goes up after it
  too when she's with it at the foot as it walks up (her log's own case); from the slab again,
  `//go person` to it, gone on along the deck: "Walking ... the way they went, up 2 metres.", finished beside it, no
  teleport. `//follow` it back down them from the deck: onto its trail by the plan from 2 m back from where it went
  down (that a step or two down them, past the deck's edge in the model), "Going the way ...", "With" it on the slab,
  never "no way down", and the log's trail from there. Until 2026-11-22 that trail was taken from where the visitor
  had come up and round the lap it had walked on the deck since, and each look at it joined it afresh by nearness, at
  times back at the lap's start: this case failed now and then with her still going round ("Going the way", then no
  "With"). And she was steered at the visitor's own spot at the trail's end, let go of
  only by a look's "With": once, the app stalled 2.5 s as she came down, she walked into it, and the visitor, flung
  across the region, failed the next case's set-up (the trail's last stretch now lets go 2.5 m short of it). Where
  she ends is walk mode's reckoning (`walk_pos`); until 2026-11-24 that carried her on at her last speed for up to
  0.8 s after the region said she'd stopped, so reads of a metre or less from the visitor at the foot of the steps
  were likely that (the walk mode step's stop, above). It takes off on the slab and hovers 5 m up,
  3 m on from where it left the ground: `//follow` says it's above her with no way up, never "Going the way", and
  doesn't hold her where it took off (until 2026-11-20 its trail ended there). Teleported up onto the deck, so with
  no way of its own to take, it stands there: `//go person` from the slab south of the steps is out of reach, as near
  as the way goes, then "Trying straight on to ...", up the steps by the region's autopilot, finished beside it on the
  deck, no teleport (her partner up his steps before she came). Then, on the fourth step in a pocket
  the model hasn't got (a third wall across the steps behind her), `//go xyz` to a point east past the wall, a post in
  the model on the way: stuck with nothing of the model's ahead, 0.9 m over its floor, so the region is trusted toward
  the stretch's end, no stuck spot and no way round, and she ends at the point, walked or by the no-way end's
  teleport. The session log's lines for each (`follow: by their trail`, up and down, the descent's trail starting by
  the steps' top and no longer than the straight way from there and 3 m, `go: by their trail`, no trail while it's
  flying, no trail of its to take on the deck and `go: trusting the region, as near as the way goes ...`, `lifted, so
  trusting the region`, `go: trusting the region, ...`) are checked. What's Second Life's alone (the autopilot sent
  her own height, `Commands.Level`) isn't run here: OpenSim's is sent no higher than 2 m over the ground.
- **distance walked**: three taps of Up said once as one stretch, close to how far the avatar went (the run prints the
  metres a tap), Down said "backward", M and Shift+M, nothing with `walk_distance` off.
- **rail switches** (about 2 minutes, no renderer needed): on a flat stretch of Atelier East found first (and a ray along
  it clear), two of the visitor's `switch` fixtures 30 m apart and its `kart` heading east toward them; seated, in walk
  mode, a held Up: the first said once ("Switch in N metres, set to the main line, North Station.", N 25-60) with the
  switch cue; W saying it ahead with both ways' names; Shift+W touching its stand, "Switch set to the branch, East
  Yard." and the visitor hearing the stand set, the throw's cue; `//switch`, `//switch main` (set back, heard),
  `//switch main` again ("already"); then on past both, the second said once and the first not again. Then along a
  track (`rail_track`, after clearing those off when Atelier East has no second flat stretch): the visitor's rails
  under the ground, straight east under a new kart, then curving left to north; a facing switch at the curve's first
  joint (its branch going on east as alternates, a stand set to Main), a trailing one where a line from the south
  meets the curve (the curve's last rail an alternate: against the kart), and a decoy stand with its rails on a line
  12 m south, in the old straight band and nearer. Stopped, W says the facing switch by its distance along the track
  with "it takes you left; the branch, East Yard, goes right", not the decoy; the status op has the track; a held Up
  holds back the trailing one from far off (set for the other line) and never says the decoy; the log has the
  `track from` and `lines part`/`lines join` lines. `RailTrack.Follow` itself can be run offline on a log's rails
  (with a slack for their rounding). Last on that track (`rails_follow_late`): the facing switch's stand scripted
  (`standscript`) and its own rails renamed 2.5 s after it, all phantom (`rails ... switch 139 2.5`), as the Linden
  railroad's follow theirs; from a throttle kart at 3 m/s, the stand set to the branch on its channel (`chan`):
  "The switch ahead now takes you right." within 2.5 s of the rails, the switch still ahead; Shift+W back: "Switch
  set to the main line, Hill Line.", then "now takes you left" the same; then, within 30 m of it, set to the branch
  again: said within 3 s (its stand asked each look when near), its side as its rails follow; and nothing of a stand
  out of order. In the first part, after passing both: backing west past the second (the last one
  said), Shift+W a few metres past it says the first instead of throwing it ("You've passed the switch you heard: not
  thrown. ... Again throws this one."), nothing heard by the visitor, and Shift+W again throws it. Then a seat that
  reads still between its steps, as her trains do (the visitor's `cart ... hop 6 2`: 6 m every 2 s by its script,
  moving by the app's estimate for 0.8 s after each hop and still for 1.2): past the second switch, none ahead,
  Shift+W three times 0.7 s apart, so one at least lands on a still read; each says "No switch ahead to throw" and the
  visitor hears nothing set (with the hold off, `RideHeld` false, the check fails: run so once, 2026-12-07). Last
  (`switch_across`), a stand out of order (`switch ... stuck`: it changes and says so, its rails never told): thrown,
  then "Its guide rails didn't change, though: the stand may be out of order.", the log saying every rail was read
  again since the throw; and across a border: the visitor's switch 10 m inside Atelier East, the tester on foot in
  Atelier 6 m short of the border; `//switch` says it, `//switch flip` throws it from there (the visitor hears the
  stand set; the log's `throwing ..., across the border` line names the part touched), `//switch main` sets it back.
- `package --check`'s three provider checks fail on a PC with a key in `%LOCALAPPDATA%\Sojourn\secretsssistant` (the
  main PC's since 2026-11-04, from the installed VR app): the saved "claude" gives way to it, while the check's sidecar has
  a LOCALAPPDATA of its own and finds none. Not the build's fault.
- **links** (under a minute, no renderer needed): a web link and a place in the visitor's chat; Control+Shift+K lists
  them, Enter on the web one says it's opening (`SOJOURN_NO_BROWSER`: no browser comes up), Enter on the history's line
  with the place teleports. Then Enter on lines with the map's link with a `?title=` on it (teleports), a parcel's link
  (the parcel id from a landmark's About; said with its region, then teleports), a link to her own landmark (teleports by
  it) and to someone else's (says why it doesn't open, and the session log has the link's shape without its id).
- **driving after someone** (about 2 minutes, no renderer needed): on the gentlest patch of Atelier East, the visitor's
  kart, `//follow` with a gap, the visitor ahead to the left: it steers there and stops short without touching them; the
  visitor walks round behind and it turns and goes after them; an arrow takes the wheel back. Then backed by hand
  (Down held 1.2 s) and Space: "It's going backward ..., so I haven't pressed it." and no "Stopping." (the way the kart
  goes forward learned by the drive). The run prints what the drive's first Down press took off and the way forward
  it learned.
- **driving after someone over a border** (about a minute, no renderer needed): the visitor just inside Atelier East, the
  tester's kart 35 m west in Atelier on the strip at its east edge as high as Atelier East's flat; `//follow` drives it
  over: the crossing said with the seat held, then "With" them; nothing said of the keys let go, them getting away or
  lost, or "Blocked."; the session log has the convoy's lines (its crossing too) and the `controls:` line of the kart's
  take; `//stand` ends it, said. OpenSim's word on a script's keys at a crossing needn't be Second Life's. With
  `//glitchconvoy 1.3` through the drive (the region's word on the velocity reversed for a tick, as single words read
  backward on her scooter; only while the kart's moves go on forward, what's tested): none taken for backing. Then, with them: seen 150 m off for 1 s
  (`//farconvoy`), not a jump, logged with where; for 2 s on end, "jumped away" said.
- **driving after someone, the seat not sent over a border** (about a minute, no renderer needed): as above, in a kart
  of its own name (what a Down press takes off is learned per seat name, and the Border Kart's from the steps before
  could decide whether it brakes), crossing at about 7-9 m/s, and `//doubtconvoy 6`: the seat counts as not sent for 6 s from the crossing, as into Rivula on
  her ride of 2026-11-11 (this kart coasts on at its speed with no key held, so with nothing decided it would run about
  50 m). The log has it going by where it was and Atelier East's map list, a Down among those lines, and the seat sent
  after about 6 s; the kart gets no further than the visitor; then "With" them. OpenSim sends the map list seconds apart,
  Second Life about once a second.
- **driving with the window held mid-turn** (about a minute, no renderer needed; Claude Opus 5.5, 2026-12-13): in a kart
  of its own name on the gentlest patch of Atelier East, `//holdwindow 3 turning` (the window's thread held 3 s once a
  drive holds a turn key at 4 m/s or more, its start logged by the PC's tick count), then a typed `//drive` east 25 m at
  7 m/s into a bend left. The kart's heading and speed are sampled meanwhile from the app's agent API (it doesn't wait on
  the window's thread), by the PC's tick count: turning as the hold begins, then from 1 s into it to its end no faster
  and turning under 40 degrees. That's the kart's own spin with no key held (17 to 22 degrees on 2026-12-13, about 10 a
  second as it comes to rest: OpenSim lets a turn run down slowly once the motor's push has faded), where a held key
  turns it 50-90 degrees a second, sent again every 0.5 s by LibreMetaverse. The log has the turn (and Up, if it was
  held: coming into the bend the drive has often just let go of it) let go 0.3-0.5 s after the last decision and deciding
  again after the hold; the drive goes on to its end; nothing said. Prints the degrees turned in each part, the speeds,
  and the heading and speed every 0.2 s through the hold.
- **turning a vehicle a step** (about 2 minutes, no renderer needed; Claude Opus 5.5, 2026-12-14): the "Turn Kart" on the
  gentlest patch of Atelier East, facing east. A short press of Up and the kart left to roll to a stop: "Stopped.", and
  where no speed was said while it coasted, by the rule for a vehicle she drives (the walk log; a speed said first is
  printed instead). Standing, a tap of Left from east aims at 22.5 (the log's `seat turn: Left: to ...`) and where it
  faces is said; two taps at once aim two points on, one line; Right, one and two, said. Where standing taps land is only
  printed: OpenSim's kart, standing, goes on turning 10-20 degrees a second for seconds after a let-go (26-34 past, said
  ", still turning.", 2026-12-14). The log has each settled and a coast learned. Then the kart's script told to turn
  only while it moves (`sayon 7134 turn moving`, as her motorbike): a tap standing still is let go of and said within
  2.5 s, H the same before and after, and the next said at once with nothing pressed (the log). Driving at 3 m/s or more,
  a tap of Left and one of Right each land within half a step of where they aimed (1-7 degrees off on 2026-12-14). Last,
  `//holdwindow 2 turning` (held once a step holds the turn at 4 m/s), Up let go at 6 m/s and Right tapped as it coasts:
  from 0.6 s into the hold to its end the kart turns under 40 degrees (its own run-down spin; held it would be 86 a
  second), the log has the turn let go by its own thread, and where it faces is said after.
- **recording a drive and driving it again** (about 4 minutes, no renderer needed; Claude Opus 5.5, 2026-12-04, for the blind tester's
  grid drive with jumps): seated in a kart on Atelier's east strip (`border_kart`, three rows south), `//record`, then in
  walk mode a held Up east with a turn left and back right 6 m on, let go 3 m past the border so the kart coasts to a stop
  on Atelier East's flat (its hill beyond rolled a kart back, and the stop said "Let go, but it's moving backward"),
  `//stand`, `//record save`: the notecard is `//sit Drive Kart` first (begun seated, no walk onto the seat's own place),
  one `//drive` line with points past 256, `//stand`. A fresh kart where it began, the tester beside it, `//route`: the
  drive said as its step, played to "Route finished", the kart's places while driven (sampled every 0.15 s) at most 5 m
  off the recorded track and stopped within 5 m of where the recording's stopped, nothing said of running wide, the
  keys, not moving, backing or a pause, the session log's drive start and end, and no `air:` jump in all that (its
  crossing once read as one, for 375 ms). Then the same route backwards from there (2026-12-16, Walk/RouteReverse.cs):
  `//route back NAME` with her standing beside the kart, "Playing NAME backwards: 2 steps.", sitting on the kart by name,
  the kart turned round and driven back over the border, its places at most 5 m off the track, stopped within 5 m of
  where the drive began and still seated (the route began seated), nothing said of running wide, the keys, not moving or
  a pause, and the session log's `route: played backwards`. Then from a fresh kart a drive paused where it came to a stop, 8 s, and gone
  on from there (2026-12-05): "the drive carries on" said at both, the route kept on disk meanwhile with the drive under
  way in it, and the notecard one `//drive` line, no `//pause`, no stop on the way as long as the pause. Then drives typed as a route
  writes them (2026-12-06): one 15 m up refused, one with a jump marked on the flat driven on to its end, one through a wall
  (a pocket, a side wall either side of the way in, as the kart got round the end of a lone wall: pressed against it on
  the strip's slope it slides along it, 6 and 10 m before a route's drive counted that as stuck, and turned by its
  back-offs it once glanced off and drove 12 m along one 20 m wide, 2026-12-17) backed off from it
  twice and let go of. Then a route whose drive stops 30 s on the way (2026-12-17, the blind tester's catch-up stops): "Waiting
  30 seconds, as recorded.", Page Up in walk mode while it waits going to the kart with the drive going on, `//route
  resume` saying it's waiting at one of the drive's stops, `//route skip` "Skipped the wait; driving on." and the route
  finished well inside the 30 s, the log's `route: the stop at 18 m along left out (//route skip)`. A kart left at the
  strip's east end is cleared by the visitor from beside it (from where it waits, "derezzed 0", and the next kart along
  the strip met it: the ramp's stopped 8 m short of the border). Then a ramp in Atelier 11-17 m on (a
  box tilted 15 degrees, its top 1.5 m up, 10 m wide and more of it south, as the strip falls that way and a held Up
  drifted the kart 4 m past a ramp 3 m wide; its low end's top under the ground, as 15 cm proud it stopped the kart
  dead), driven straight over and recorded the same: points marked in the air in its line, and driven again over it, in
  the air by the session log's `air:` lines, to near its end. The run prints each drive's points, how far off the
  track it went and how near the end it stopped. A fresh kart is rezzed with the tester in Atelier already (rezzed while
  she was in Atelier East, its name never reached her session and the route's `//sit` found nothing).
- **recording a ride someone else drives** (about 1.5 minutes, no renderer needed; Claude Opus 5.5, 2026-12-17, for the blind tester riding
  behind her partner on his bike to record a route she'd drive herself): on Atelier's east strip (five rows south) the
  visitor's Pillion Kart facing west, a linked seat behind its root (`kart ... pillion 1`), the visitor sat on the root
  (`sit ID`) and the tester's `//sit Pillion Kart` put on the pillion (OpenSim's next free sit target). `//record`, then
  the kart driven 4 s by its script for the visitor (`chan 7134 go 4`): "Walk Visitor is driving, so this ride is recorded
  as a drive, ... //record ride keeps it as a ride instead."; `//record ride` and `//record drive` each said; `//record`
  says "the last the ride you're on, recorded as a drive"; `//stand`, `//record save`: the notecard's note "Recorded riding
  on Pillion Kart, Walk Visitor driving: ...", `//sit Pillion Kart`, one `//drive` going west as far as the kart went,
  `//stand`, no `//pause`. Played from a Drive Kart of hers where it began, seated: the note read, "as you're seated
  already: driving ...", "Route finished" within 6 m of where the ride stopped, nothing of running wide, the keys, a pause
  or the visitor's kart. Then a Ride Kart told to let go of her keys (`release`) and driven by its script with nobody
  else aboard: "This ride is recorded as a ride: ... //record drive keeps it as a drive instead"; stood up, `//record
  drive`: "The last ride, on Ride Kart, is recorded as a drive now"; saved, the note without a name, `//sit`, `//drive`,
  `//stand`.
- **recording a drive behind someone who stops** (about 1.5 minutes, no renderer needed; Claude Opus 5.5, 2026-12-17, after her drive behind
  her partner kept every stop he made for her): on the gentlest patch of Atelier East in the Behind Kart, `//record`, a held
  Up and the kart left standing 5 s (her own stop: the control), then `//follow` the visitor 6 m behind, standing 35 m on;
  the kart drives up behind them and waits 5 s; they walk 15 m on, it follows and waits, and again; `//stand`, `//record
  save`: said with "leaves out ... where you waited behind Walk Visitor" (5 stops on 2026-12-17: the kart creeps up
  behind someone standing), and the `//drive` line's only stop on the way hers, 5-14 s (9 that day: the 5 s, kart_still's
  1.5 to call it still, and `//follow` typed and setting off), where she stopped; the run prints the line's paces. Then
  in the inventory, the route's Applications key has Copy the route without its
  stops, and S saves "NAME without stops" beside it, said ("1 stop taken out of its drive"), its drive with no `,w` and
  as many points.
- **road lines in the log while driving** (under a minute, no renderer needed; Claude Opus 5.5, 2026-12-13, for driving
  along roads): seated in a kart of its own name on Atelier's east strip (`border_kart`, two rows north), a flat box the
  visitor rezzes beside the way (24 by 3 m, its top at the ground, 5 m north; the visitor's, named before her session
  asks: one she makes herself is asked about while still "Object", and that answer is kept 5 minutes), and a typed
  `//drive` east at 7 m/s over the border. The session log's `road:` lines (`Walk/RoadLog.cs`; `docs/access-app.md` >
  Walk mode > The road in the log): on (driving), region with its grid place, at (under the seat, the parcel), prim (the
  box by name, a resident's, its size and top texture), across (one meeting the box), parcel (its cells decoding to 64
  by 64, as many set as it says), Atelier's overlay (decoding to 4096 cells) and off; none saying a pass failed. Region,
  parcel and overlay lines come once a session, so those are looked for in the whole session's log: in a run of several
  steps an earlier step's drive writes them first (the step failed that way the first time it ran with others,
  2026-12-13). Prints every road line, and whether Atelier East answered a parcel asked of it and sent its overlay: on
  the local grid both (2026-12-13), what her Second Life log will show for its own. The visitor takes the box away from
  Atelier after (it lies across the next row's way). The box runs east to the border (232 to 256), and the first
  cross-section is taken at the first look (`Walk/RoadLog.cs`): it had waited for a look that knew the floor, a second or
  two into the drive, and with the box ending at 250 met it only now and then (2026-12-13).
- **the road model on a test road** (no renderer needed; Claude Opus 5.5, 2026-12-13, for driving along roads,
  `docs/access-roads.md`): the test road (`test_road`): Route Nine's pieces, the visitor's, from Atelier's edge (on a 2 m
  deck over its lower ground, south of the border steps' rows) east over the border into Atelier East's flat west band, a
  bend right onto a stretch running south-east, a bend right onto a short stretch south, and a T with ways west and east
  (north of the flat-stretch steps' rows), every top 2 cm over Atelier East's ground; road by name ("Route Nine ..."), one piece by texture alone (Atelier's
  "Object"), the T's east arm by land alone ("Object" in a texture of its own); its land in Atelier East divided off by
  Estate Keeper (a third bot: another account's parcels) as rows of 4 m cells (the stretch south-east a stepped strip),
  each named Route Nine, waiting for the region to describe each before naming it (a busy grid answers late); a house
  beside it (floor, walls, roof) and a parcel only its list may enter (ban lines) by the T's west arm. Atelier East's land
  is cleared back to one parcel by the grid console's `land clear` before and after; the visitor's `rez ... exact` makes
  each piece in free air and moves it into place (the region sets a box made into another on top of it); the T's stem
  and middle are one piece (a kart stuck on a seam between two). The kart, driven over the border, is taken away by the
  console's `delete object name` before and after (the visitor's derez knows only the local id it had where it was made,
  and one left on the road stopped the next step's kart). Seated in the
  visitor's kart at the west end: a model before it moves, the banned parcel said shut once the land's known; a typed
  `//drive` along the middle to just short of the T, SojournRoad `model` asked for every 0.4 s. Checks: the middle traced
  within a metre of the road's away from its bends, the T and its ends (90% of points, none over 2 m), its width about 8 m, her
  place on the first stretch, a bend right ahead from there, the T with ways left and right and none straight on, and
  stopped short of it (SojournRoad `classify`) the house's floor and wall and the ground beside not road, the banned
  parcel shut, each piece road (the one by texture and the one by land among them); `road: model` lines, one naming the
  junction; no build failed.
- **road warnings while driving on a test road** (no renderer needed; Claude Opus 5.5, 2026-12-13): the same test road;
  E in walk mode says road warnings are off by default; walk_road on both, a typed `//drive` keeping to the first
  stretch's middle, then 3.2 m right of the middle of the stretch south-east, through the T and off its far side onto the
  ground, round and back onto the east arm. Checks: a bend right called ahead with its sound from the right, the T called
  with its ways left and right, the edge's rumble from the right with its words once, off the road and back on with
  sounds and words, E stopped saying she's on the road and how wide; walk_road off again after. Cues by SojournWalk
  status' record of those sent, words by what the reader was told.
- **steering along a test road** (about 2.5 minutes, no renderer needed; Claude Opus 5.5, 2026-12-15, for driving along
  roads, `docs/access-roads.md` > Mode 1, `Walk/WalkMode.RoadDrive.cs`): the same test road and kart. Shift+E in walk mode
  says steering is off by default; walk_road_steer on for the step (off again after). Shift+E from standing, Up three
  times ("6 metres a second."), Space a few metres on (stopped, no longer steering); Shift+E and Up three times again,
  along Route Nine over the border, both bends and the short stretch south to the T, nothing picked: the T said ahead
  with its ways and that it'll stop, stopped in the stem short of the T's top, said; Right then Left (round its two ways
  to left), east along the T's east arm to the visitor's low box there (`Road Test Box`, 1.6 by 1 by 0.4 m at x 40.5 on
  the lane, rezzed before: its top a step up from the road, which the model counts as floor): said ahead and stopped
  clear of it (the kart's middle 1.5 to 8 m short), still steering; the box taken away, on again, to the arm's end: said
  ahead, stopped on the arm within 7 m of its end, the wheel handed back. Then a fresh kart at the west end (`road_kart`,
  she's taken to Atelier first): Left at once (the T is known from the start, 50 m on: "Left at the junction."), the pace
  on the first stretch and slower through each bend, the T taken left without stopping (over 1.5 m/s within 7 m of its
  middle), and once out of it `//roadtest lane 14` (the test's, with
  SOJOURN_TEST_CONVOY_BLIND=1: the lane moved 14 m right) runs it off the arm's south side: said, stopped and let go,
  over 3 m past the edge. Where the kart was, every 0.15 s or so (LLAgent getPosition), against the road's middle (the
  T taken left): how far from the lane (2 m right of the middle on the 8 m road) away from the bends and the T (within
  0.75 m nine times in ten, 1.5 at most), never over 4 m from the middle on the way, within 1.5 m of the lane along the
  east arm, speeds over a second; the log's start, 2 s lines, the junction, the held lane, the road's end and running
  off. The run prints the places, the speeds and the drive's log lines. The step
  ends with the kart off the road, which `test_road`'s end takes away. A stray kart of another step's left on the east arm
  (2026-12-15, a "Walk Kart" driven over the border, whose derez by the visitor can't reach it there) stopped two
  drives dead: `show object pos` in the grid console finds such a thing, `delete object name` takes it.
- **driving after someone lost at a border** (about 2 minutes, no renderer needed): the same kart and strip a row over,
  the visitor walking east from 8 m inside Atelier East as the kart sets off, and `//blindconvoy 0.5 6` (the test's own
  command: the convoy doesn't see them from half a second on, for 6 s, since nothing on the local grid hides someone):
  "Lost sight of ... at the border; going where they went.", the kart crossing into Atelier East while they're unseen
  (by the convoy's lines) and on to about where they were last seen, "Found ... again", "With" them; nothing of jumping
  away, the keys, giving up or "Blocked."; the session log has the loss, with what each region had of them, and the
  finding. Then unseen for good while it stands with them: "...; going to where they were." and "Couldn't find ... again"
  within about 10 s.
- **stopping a vehicle** (about 3.5 minutes, no renderer needed): on a flat stretch of Atelier East, the visitor's `kart`
  as a car, a held Up, then Space with Up still held: "Stopping.", "Stopped.", nothing said of moving backward, and it
  never moves back (`ACCESS_STOP_CARS=N` runs the car N times, a flake check, and `ACCESS_STOP_TRAIN=0` skips the rest;
  the app's `SOJOURN_TEST_STOP_STALL=MS` holds the window's thread up to that long a tick in three while stopping, and
  `SOJOURN_TEST_STOP_LAG=MS` shows the stop the seat's velocity that much late); then its kart as
  a throttle train (`throttle 5`, on past 0 into reverse, each change said), opened 8 taps of Up (walk mode counting
  8) and stopped by Space, again by `//stop` from Say, then opened 12 and run past the end of its track (`endx`): "Track
  ends: stopping." with the TrackEnd cue, "Stopped.", the throttle's lines ending at 0 and never below, still, never
  moving back, and its later "No Guide found" lines not starting another stop. Then the trials, a fresh train of each
  kind stopped once, its throttle as the train tells the visitor (`llOwnerSay`): "text" (`hover 1 quiet 1 lose 3`:
  every third press lost on the way, the throttle shown only as floating text, as the blind tester's train) at the
  track's end, and by Space "lines" (`lose 3`, said aloud), "none" (`quiet 1 lose 3`, said nowhere the app hears: the
  count and the taps' effect) and "start" (`quiet 1 start 20`: opened to 20% before the arrows, the count short). Each
  must say "Stopped.", end at 0, never go below it and never move back; `ACCESS_STOP_TRIALS=N` (1) runs each kind N
  times and `ACCESS_STOP_KINDS=text,none` picks kinds, and the line after them tallies failures and reversals. Until
  2026-11-10 every kind was stopped both ways, eight trials and 322 s of the step's 428: a kind is a way of knowing the
  throttle, with code of its own, where Space and the track's end are two ways into the one stop, both run earlier in
  the step, and differ in a trial only in how far the throttle is open. `ACCESS_STOP_HOWS=space,end` runs every kind
  both ways: that, with `ACCESS_STOP_TRIALS`, is the check for a change to `WalkMode.Stop.cs` or `WalkMode.Throttle.cs`
  (the stop goes by timing; 80 of 80 on 2026-11-02, and one failure in the 88 trials of eleven full runs since, a train
  not sat on).
- **walking round people** (about 3 minutes, no renderer needed; `docs/access-app.md` at `//go` > People on the way): in
  Atelier East between the walk course and the route's wall, a closed pen 4 m square with one doorway a metre wide.
  The visitor standing on the line of a 16 m `//go`: gone round, arriving on the point, never nearer it than 0.7 m,
  the visitor where it stood, and said as the plain walk it is to her (under a metre longer: no "around", no
  stretches); `//go person` to the visitor is a plain walk to it, nobody said to
  be in the way, ending beside it, 1 to 2.2 m off, "Finished walking: Access Visitor is ...";
  the visitor in the middle of a passage 2.25 m wide between the pen and a block south of it, too narrow to pass it
  in: the way round the block, a couple of metres longer, said with its name and stretches, each stretch said; a wall
  across the south lane with a doorway, the visitor landing in the doorway once she has set out: round the wall's
  end, said with how far it is now ("... going round, 14 metres from here: 3 stretches.");
  a 20 m walk with nobody near says what it always did, and the visitor landing on its line once she has set out,
  15 m along, is gone round, said in one short line with no stretches, at a walk and with Always run on; the visitor
  in the pen's doorway, the point
  inside: told at the start it's only as far as them, the end saying who's in the way and where, she outside
  and it unmoved, nothing said of a teleport (the fallback on), the same again when asked again, and short of it and
  it unmoved again when she runs up; walking round people turned off by World's menu (said, the setting off): the same
  walk says nothing of the visitor, and `//walkround` turns it on again; from further off, the visitor leaving the
  doorway as she walks up: "The way is
  clear now" and she goes on in; and the visitor and her two friends within 0.8 m round her on open ground (the
  friends come over from Atelier Northeast and go back): she sets out, not "Not walking". The walks into the visitor
  that the planning replaced are what the setting off brings back. What the planner does with a way round of a given
  length (the 10 to 12 m it'll go, the under a metre it doesn't say) was asked of it directly, not on the grid:
  `PathPlanner.Solve` called by reflection with slabs for walls, from a scratch program; the figures are in
  `docs/access-app.md` at `//go` > People on the way.
- **walking round dancers and people sitting** (about a minute and a half, no renderer needed; Claude Opus 5.5, 2026-12-04,
  after a tester's friend went visibly through dancers at clubs and ballrooms): in Atelier East's south lane. The
  visitor dancing (`animate DANCE1`) 0.9 m off the line of a 16 m `//go`: the plan's log line counts one dancing and
  the way keeps more than 1.15 m from it (someone standing still gets a metre), arriving; the visitor sitting on a
  phantom dance ball on the line (the visitor's `ball` and `sit`): counted as seated and gone round, never nearer than
  0.7 m; `//go person` to it sitting there: ends 1 to 2.2 m off, said with where it is; the assistant's walk
  (`SojournGo go`) to a point past the visitor standing on the line: answered at once, said as her own walks are,
  round it; and to the visitor: ends beside it the same way; the assistant's teleport to the visitor (`how:
  teleport`) with a friend standing 2 m off on her side, where it would have landed: lands beside the visitor and
  clear of the friend.
- **at a show, among the audience** (about a minute and a half, no renderer needed; Claude Opus 5.5, 2026-12-04, after a
  tester's friend landed up on the stage beside performers whose teleport offers she took): in Atelier East north of
  the people course, a stage 10 m by 5 and 0.9 m high, the visitor up on it 2.5 m back from its front, her two friends
  and Estate Keeper (logged in as a third bot) on the ground in front. `//go tp person` to the visitor: said "Teleported
  to Access Visitor, among the audience: Access Visitor is up on the stage, ...", landing 3.3 to 5 m from it, on the
  ground, facing it, a metre or more from the three, the session log's `audience:` line reading a stage; `//audience
  off` (said, the setting off): the same teleport lands beside it on the stage, and `//audience` turns it on again; the
  visitor's teleport offer (`tplure`) taken from Atelier by the agent API's respond: she lands beside it up there and is
  moved down, "You landed up on the stage beside Access Visitor, so you're moved down among the audience: ...", the same
  checks of where; Estate Keeper logged out, two below: the teleport lands beside it on the stage; nobody below (a
  friend alone on a platform): the teleport lands beside it on the stage, and its offer, taken from across the region,
  leaves her there, the log reading "not before an audience". A move walked where the parcel has a landing point isn't
  run (the grid's parcels have none).
- **recording a route** (about 2 minutes, no renderer needed): in Atelier East, north of the walk course, a wall with a
  doorway; in walk mode R starts recording, held Up walks through the doorway, taps of Right turn east, held Up walks on,
  then waits: P and P again on the spot a wait as long, said, Backspace taking it back, again and kept, R counting it,
  a pause gone on 4 m off a walk with no wait, Shift+P's box for 2 seconds, `//record wait 12 minutes` two steps and
  one `//record undo` taking both; then a `//tp` into Atelier Northeast; R's state, N's note (Backspace taking it
  back, N again), Shift+R's name and the save said; the ticks counted (with `walk_route` both, their lines name the
  doorway and the turn); the notecard read: its start line, a few `//go xyz` lines, one in the doorway and one at the
  turn, the kept wait right after the point where it paused and Shift+P's after it, the teleport's SLurl, the note
  last; then from the start `//route` plays it, as many steps as saved, reading its notes, saying the wait as its step
  starts ("Step 6 of 9: waiting 4 seconds.") and standing still as long, and ends within 3 m of where the recording
  did. Then a notecard route from the start: two `//pause` lines said once as their total, a note, a wait of its own,
  and a point on a 6 m plinth with no steps, which the walk ends at the plinth's foot as near as the way goes: the
  route pauses there, saying how far short and that `//route skip` goes on without it, and its next step isn't
  played; `//route skip` then says the step it left out and the one it goes on with, a wait of 30 s, during which
  `//route resume` says it's still playing and `//route skip` cuts the wait short (the next step under 8 s after it
  began, no stop said), and the last step walks back to the start from the plinth's foot, within 2.5 m; with the
  route done, `//route skip` says there's none. The notecards are deleted after; the Routes folder stays.
- **recording a ride** (about 2 minutes; pictures and the telling need `ACCESS_RELAY` and the renderer: the app takes
  pictures only for an assistant to tell, so without the relay the step checks it says so and takes none): on a flat stretch of
  Atelier East, three named markers 4 m north of the way east and the visitor's throttle train (`kart ... throttle 10
  hover 1`, its floating text "Throttle N%" and "Speed N km/h"); seated, V and Shift+V say what it shows, `//text` too;
  C starts recording, three taps of Up open it to 3 m/s, V adds "It shows: Throttle 30%", H answers within a second
  four times while pictures are taken; Space stops it and the recording ends by itself 8 s later, said; SojournRide's
  moments every ~3 s, pictures taken (none skipped), the markers among the names passed in order, the floating text
  and the train's lines kept, the pictures JPEG at 640x360 with what's seen in each (`ride-0.jpg` in the run's folder).
  With the relay Shift+C tells it, the markers named in order, and Shift+C again tells more (the telling's tokens
  printed); without, Shift+C says what the recording knows, the markers in order.
- **a roof under the water** (about a minute): on Atelier's seabed (the first ground under 14 m, the water at 20),
  SojournAudio status's `water` is "under" (rolloff 5); a 6 by 6 m slab the visitor rezzes 3.5 m above the seabed
  makes it "under a roof" (rolloff 1, the roof 0.5-3 m up); taken away, "under" again.

**Tab items.** QuireUia's `find` uses the managed UI Automation client (System.Windows.Automation), which leaves out a
WinForms tab control's first and last tab items; the COM client (UIAutomationCore, what screen readers use) lists them
all, as MSAA does. So the test reads tab items by QuireUia's `tabs`, which walks them with the COM client in a process
of its own: in QuireUia's server the managed client has registered its client-side proxies with UIAutomationCore for
the whole process (its WindowsTab proxy takes WinForms' tab controls by class name), and the COM client there saw one
pane per tab control and nothing else. A screen reader's process has no such proxies. (Checked 2026-10-30.)

**Lessons from the Radegast tools** hold: no console windows (Windows 11 puts them in the visible Terminal), one stable
binary path (dotnet.exe), UIA doesn't cross desktops, Git Bash turns a leading `//` into `/` (`MSYS_NO_PATHCONV=1`).

## Input checks

`dotnet run --project tools/inputcheck` checks the real-input guard (`docs/access-app.md` > How it fits): `InputJudge`
with simulated sequences, and `RealInput` itself in a window of its own (posted keys judged as the hand's, a UI
Automation client on another thread reading it as a screen reader does: Ctrl+N then a number, a confirmation our code
focused then Escape and Enter, and moves by a callback or another thread's message still refusing), and that a posted
WM_SYSCHAR or WM_CHAR can't press a mnemonic button. `-raw` after the separator shows a swallowed key never reaching
raw input.

## Checking a package

`python tools/access.py package --check [ZIP]` (default the newest zip; about two minutes). Last results, 2026-10-30:
0.1.0.589 with the assistant, 41 of 41, `--bare` 41 of 41, `--relay` 43 of 43.

The zip is unpacked in a fresh folder under %TEMP% and run on a hidden desktop of its own through QuireUia as Package
Tester (`--local --autologin --reader on --no-voice`, world audio to a file, no mic, the data folder `--base` in the
check's folder: .NET's GetFolderPath ignores %LOCALAPPDATA%, so the default folder itself isn't exercised), with no
dotnet on PATH and %TEMP%, %LOCALAPPDATA% and %APPDATA% pointed into the check's folder. It refuses to run beside the
VR client or dev mode. It checks:
- no .NET loaded from outside the exe; logged in to the local grid; the main window and the focus in Say; arriving;
  F1's keys window; `//about` read out as UIA notifications (naming github.com/studio-quire/sojourn and the data
  folder); the window held 3 s (`//holdwindow`) and its stack logged, read with the package's own `mscordaccore.dll`
  (2026-11-11);
- with the assistant: its sidecar on the package's own Python, its provider checked (a saved Claude account read as
  none chosen), Alt+9's box named for it and Alt+0's provider row offering no Claude account; Control+D's absence said
  once in two presses (with the assistant: why it's off and how to choose);
- chat sent (the grid's echo); the renderer out of sight up and the GPU working for it; `nvdaControllerClient.dll`,
  `sojourn_voice.dll`, `openjp2.dll`, `shaderc_shared.dll` loaded from the package's folder and nothing from the repo;
- no TCP listener at all (a lean build; with the assistant, only the agent API on loopback, at port 9735 there) and
  every socket on loopback (Windows' "Bound" rows of outgoing sockets aside);
- no failures in the log, a clean exit and logout, the package's folder byte-for-byte unchanged, nothing written
  through the redirected folders nor anything named as ours new in the profile's real ones (the GPU driver's own cache
  aside); then it removes everything it made.

`--bare` runs it as on a PC unlike ours: Vulkan's drivers hidden (`VK_LOADER_DRIVERS_DISABLE=*`) and
`sojourn_voice.dll` removed (as on Windows' N editions). It still logs in, reads out, chats and quits clean; the
view draws on the processor from the package's `lavapipe` folder (the log's switch and "up on llvmpipe", the driver's
threads below normal priority, with the assistant what's around drawn once, no renderer failures, `vulkan_lvp.dll`
loaded from there, and the idle CPU and memory printed), and nothing is written outside the data folder (this Mesa
build keeps no shader cache). A try build with it, 2026-10-31: 42 of 42, idle 4% of a core and 937 MB.
`--bare --no-software` removes the `lavapipe` folder too, as packages before it were: the renderer gives up
after three tries, and the words for faces, pictures and sounds are as `docs/access-app.md` > Packaging says.

**Through the relay, end to end**: `python tools/relay.py token new e2e --cap 2`, then `package --check ZIP --relay
e2e`: the token kept as the app keeps it, the provider set to the relay, then a typed Alt+9 request answered (the
region named) and counted by the relay, a Control+D description, and the cap set to a millionth of a dollar for a
moment so the next request hears the allowance is used up in a plain sentence (the cap put back after). Revoke the
token after (`relay.py token revoke e2e`).

Not reached by it: Second Life itself from a packaged build, voice, spoken requests, Windows Hello, SmartScreen and the
firewall's question (the first SL login asks for a new exe: UDP binds every interface), and the privacy and TPV
disclosures beyond the README (`docs/tpv-policy.md` > Data and privacy). Those are the guided test of a release, below.

## A real NVDA run

Needs the visible desktop: the portable, silent NVDA in `projects/radegast/local/nvda-portable` (speaks nothing, logs
speech at IO level), only while nobody's at the PC, quit after (`nvda -q`).

## Guided test (with Companion, sighted, NVDA running)

The user (sighted, new to screen readers) ran it first on 2026-10-29; what was found is in `docs/access.md` > What a
blind tester tells us, and a second run checks those (the reply box above all).

For a session walking the user through it with Companion (`projects/companion/docs/guiding.md`). Before: the grid up
(`python tools/grid.py status`), `python tools/access.py build`, the visitor bot started (`python tools/access.py
visitor`, Access Visitor at Atelier 68,38), NVDA running with speech on (the user's choice; this is about what NVDA
says). Tell the user Companion's push-to-talk is Right Ctrl; Sojourn Access's own keys use the left Ctrl.

1. Start it: `python tools/access.py run`. The login form: Tab through it. Ask: did NVDA say each field's name once
   (Grid, Username, Password, Show password, Start at, Log in), each list as one combo box with its choice?
2. Log in as Access Tester (`sojourn-local`). Ask: did NVDA say "Logging in as Access Tester.", then "Logged in, in
   Atelier. F1 for keys." (F1 said once)? Is the cursor in the Say box?
3. Type `hello` and Enter. Have the visitor answer (`python tools/access.py visitor say hi back`). Ask: did NVDA read
   "Access Visitor: hi back" by itself, while the focus stayed in Say?
4. Shift+Tab once to the history and arrow up and down. Ask: does it read line by line, and does a new line
   (visitor says something) leave your place alone?
5. The visitor IMs you (`visitor im hello`). Ask: did NVDA say "Access Visitor, new IM: hello" and did the focus stay
   put? Then Ctrl+Tab: "Message to Access Visitor"? Type a reply and Enter. Shift+Tab: straight to the conversation's
   history (the tab strips aren't Tab stops)? Ctrl+Tab back to Say.
6. Alt+3. Ask: does the list say "Access Visitor, 4 metres, two o'clock" or similar? Is the clock direction right
   (the visitor stands where the bot was put)? Applications key: the menu reads? Choose Face; then Alt+3, F5: is
   the visitor at twelve o'clock now? Alt+0: settings; Enter on one changes it (put it back).
7. Have the visitor's box send a menu (`visitor fmenu`). Ask: did NVDA say "Access Fixture: Access Menu: pick one.
   Control N to answer."? (Pressing a key while it speaks cuts it off; it's said again when you pause.) Ctrl+N (the
   item reads its keys: 1 Red, 2 Green, 3 Blue, 4 Block), then 2. "Green, done." and "No notices waiting." once? Did
   the box say "picked Green"?
8. `visitor ftext`: Ctrl+N, Enter (to the reply box), type a word, Enter. Heard "Reply, done." and the box's "typed
   ..."? No Windows ding?
9. Type `//go xyz 66,40` and Enter. Ask: "Walking 4 m to 66, 40." then "Finished walking, under a metre from the
   destination."?
10. Type `//find access` and `//status`. Ask: are the words clear? Too long?
11. F6, have the visitor talk: silence? F6 again. Ctrl+[ a few times (Ctrl and the left bracket key, right of P; not
    the equals key by Backspace): does it go back through what was read?
12. Ctrl+G with `secondlife://Atelier/80/40/24` copied (Companion can't copy for them; type it in Notepad and copy):
    "Teleporting to ..." and "Arrived in Atelier, at 80, 40, ..."?
13. Alt+4, the inventory: arrow through it, Right opens a folder. Ctrl+F, type `shirt`, Enter. Ask: did NVDA say how
    many were found, then read the item as "..., shirt, worn, in Clothing" or similar? Enter takes it off ("Took off
    ..."), Enter again puts it back on: arrow off and back, does the item say "worn" again? The Applications key:
    does the menu read? Escape. Space on two items: "2 marked", and each item's words end "marked" (no "check box")?
    Space again to unmark.

Walk mode (its sounds play on the PC's speakers: say so first; a quiet room helps):

14. F3. Ask: did NVDA say "Walk mode. Arrows walk, F1 for its keys."? F1: the keys in a window, line by line, Escape
    back to walk mode? H: "Facing ..."?
15. S, the sonar. Ask: did the words come at once and the twelve pings go round from ahead to the right, higher
    where something's near? Could you tell from the sound alone where it's open? Too long, too loud?
16. Hold Up a few seconds toward a building (Atelier's are around 70-100, 40-70; A says what's ahead first). Ask: are
    the footsteps there and steady, and do they stop when you let go? Did the warning ("Wall, 2 m.") come early enough,
    and "Blocked." when you reached it? Any "Opening on the left/right." passing a gap? Too chatty?
17. Taps of Left and Right: a step each, "north-northwest." and so on? Hold Left: a smooth turn, where you face said
    when you let go? Space: "Stopped."? Escape: "Walk mode off." and the focus back where it was?
18. Type `//go xyz` to a spot on the far side of a building (A tells you one is ahead). Ask: "around something in the
    way", each stretch said, and "Finished walking ..." at the end?

Parts and the rest of M2 (before step 19; `python tools/access.py visitor treasure 66 40 23` puts the chest out):

- Alt+7, arrow to Treasure Chest, Tab. Ask: are the parts clear ("Part 2 of 4, a box above the root, touchable")? Enter
  on part 2: did the box say "chest lid touched"? Tab: the faces read by direction? Enter on "The top": face 0?
- Alt+4, then Alt+Shift+4: "Second pane"? Alt+4 and Alt+Shift+4 between them, Ctrl+W closes it. Ctrl+Shift+W: what
  you're wearing, clear?
- Ctrl+Shift+I: "Incognito on."; Ctrl+Shift+I again: "Incognito off."? F4: what does it say (voice on or off)?

The menu bar (what the hidden desktop can't press):

- Alt alone, then Right and Down: did NVDA say "World" and each item with its key ("Region info, Control+Shift+1")?
  Escape twice back to Say. F10 the same. On an inventory item, the Applications key: "Cut, Control+X"?
- NVDA+End: does it read the location?

19. Alt+F4: "Log out and quit?"; Escape stays ("Still here."), Alt+F4 and Enter quit. `python tools/access.py visitor
    stop`. Ask what felt wrong, slow or chatty; record it in `docs/access.md` > What a blind tester tells us (sighted,
    with NVDA: say so), and take the check off the board.

## Guided test of a release (Second Life, as a tester gets it)

What `package --check` can't reach: the release as downloaded, Windows' own warnings, and the packaged build on Second
Life. First run 2026-10-30 on a lean 0.1.0.510 (`docs/access.md` > The release as a tester gets it). Use the newest
release on studio-quire/sojourn-access; the user's own SL account; NVDA speaking. Their password and any MFA code are
theirs to type: before that step, NVDA's log at its default level (no input logging) and our own input logs off.

1. From github.com/studio-quire/sojourn-access, follow the README as written to Releases and the win-x64 zip. Ask:
   did the README's directions match the page (Assets heading, the file's name)?
2. Alt+Enter on the zip, Unblock, unzip (Downloads is fine). Enter on SojournAccess.exe. Ask: any "Windows protected
   your PC"? (Unblocked, there shouldn't be; NVDA reads its Run anyway button as just "R".) Did the login window's focus
   land in Username with Second Life chosen?
3. Log in (their typing). Ask: did Windows Firewall ask, and what was chosen? An MFA code or the Terms, if asked, in
   their small window? "Logged in, in ..." and the cursor in Say?
4. `//about`: the release's version and github.com/studio-quire/sojourn? F1: the keys in a window, Escape back to Say?
5. A short round where people are: Alt+3 (a person read with distance and clock direction), Alt+7 (the first object
   read without arrowing), Ctrl+D (a lean build: says once that it has no assistant, then what the lists know; with
   the assistant and no provider chosen: says once that it's off and how to choose; with one, a description), F3 and
   S (the sonar), Escape. Music, if the parcel has any: under NVDA at its start level? Somewhere busy (a few minutes
   in), read its cost yourself, nothing for the user to do: working set and private bytes (psutil on its pid) and
   video memory (`gpu_of` in `tools/access.py`), against 965 MB and 312 MB unseen at Firestorm Social Island
   (2026-10-30); and the session log's `render[0] view:` lines (textures 0 resident, unseen).
6. Alt+F4, Enter. Windows+R `%LOCALAPPDATA%\Sojourn Access`: the logs there, nothing new beside the program.
7. Removing it as the README says (the folder and the data folder). Record findings in `docs/access.md`, take the item
   off the board.

## Walking round people on Second Life

Not run yet (written 2026-11-09 by Claude Fable 5.2, with the change). Everything in `docs/access-app.md` at `//go` >
People on the way was built and checked on OpenSim, whose avatars slide when touched; nobody here knows what Second
Life's do, so this is the first real evidence either way. It needs the user's account in Sojourn Access from the repo
(its agent API on; each plan is a `go: plan from A (feet F) to B (height H), N standing: ...` line in the session log, and with `SOJOURN_WALK_LOG=path` in that file too), a session
driving it, and a second avatar whose person has agreed to be stood in the way and, for step 1, walked into (one of
ours if they're willing, or a friend's), on open ground where building is allowed or a doorway is at hand. Where the
other avatar is before and after comes from the agent API (`TesselAgent people`, their `pos`), the tester's own from
`LLAgent getPosition`; ask the other person what they saw too. Eight things, the first three the ones that matter
(the review of 2026-11-09, also Claude Fable 5.2, added to 1, 3, 5, 6 and 7 and wrote 8):

1. **What does Second Life do when she walks into someone?** Once, with walking round people off (`//walkround off`,
   or `SOJOURN_WALK_PEOPLE=0`: walks take no notice of people, as before): the other avatar standing 4 m along a 20 m `//go xyz`. Do they get moved, and how far? Does
   she slide past the point, stop at them, or go round by the region's own doing? Does the other person's viewer show
   a bump notice? How long until "Finished walking", and what does it say? This decides how much the rest matters.
   And how near two avatars come before they touch: walked at the other slowly by hand (walk mode's Up, tapped) until
   one of them is moved or she gets no nearer, how far apart are their positions? On OpenSim that's 0.6 to 0.75 m,
   and the 0.75 m a way keeps (`PathPlanner.PersonR` plus the body's 0.3) is set from it.
2. **Round someone standing** (`//walkround on`, so walks heed people again): the same walk. Wanted: the plain
   "Walking 20 metres to ..." (a step aside for one person isn't said; the walk log's `round 1 of them` shows it was
   planned), an arrival under a metre from the point, the other avatar where they stood to within
   0.1 m, no bump notice for them. From positions sampled a few times a second, the nearest she came to them: the
   way's line keeps 0.75 m, a metre where there's room (1.05 and 1.3 m from someone dancing). If Second Life's avatars touch further out than that,
   `PathPlanner.PersonR` grows; if nearer, it can come down, which is what narrow places want (8).
3. **Does it count the right people?** The walk log's "N people (S seated, D dancing)" against who is really
   nearby, somewhere with a dozen people: are people behind the camera or far off missing (Second Life sends avatars
   by its own rules), are people sitting counted where they sit (their seat in view), and is someone on a club's dance
   machine, or on a couples' dance ball named for dancing, counted as dancing? Someone dancing from a HUD of their own
   isn't (it can't be told from an AO): how many at a club are that?
   And someone who has just left: the other avatar teleporting away from the line, then the same walk at once and
   again ten seconds on. Is "around NAME" still said for someone who isn't there (a copy an avatar leaves behind is
   dropped some seconds after the region's list stops naming them), and for how long?
4. **Sitting and dancing people**: someone seated on a pose ball or dance ball on her line is gone round since
   2026-12-04 (a tester's friend went visibly through dancers; a seated avatar has no body to bump, but walking
   through one is still seen). Seen from the other person's viewer, does the way keep clear of them, and of someone
   dancing (1.05 m from their middle, 1.3 m where there's room)? Does a walk to someone end beside them, 1 to 2 m
   off ("Finished walking: NAME is ..."), and not up against them as it did (0.5 to 0.8 m in her logs)? Does the
   assistant's walk to someone do the same?
5. **A doorway**: the other avatar standing in one, the walk's point inside. Wanted: "... is in the way and there's no
   short way round, so only as far as them.", then "Finished walking, N metres from the destination: NAME is in the
   way, ...", her standing about 1.5 m from them, no teleport. Then the same walk from 15 m off, the other stepping
   out of the doorway once she has set out: "The way is clear now; going on" and she arrives inside. And the first
   with Always run on: how far from them does she stop? On OpenSim, let go a metre before the way's end, she ran
   into the visitor; it's now let go sooner at a run, by a guess at how far Second Life carries her on.
6. **Stepping in**: a 20 m walk over open ground, the other avatar walking onto its line 8 to 10 m ahead of her and
   stopping there. Wanted: "NAME is in the way; going round." and an arrival, nobody touched. Then the
   other avatar walking across the line without stopping: nothing said, or one such line and a small detour. The
   first again with Always run on (it looks two seconds of her going ahead, so further at a run). And the other
   avatar walking to the same point a few metres ahead of her, as someone she's going somewhere with would: nothing
   should be said of them while they keep ahead.
7. **Somewhere busy** (a club's landing point, with people standing about and dancing): `//go` from among them to a
   spot across the room and back, a few times. Does it set out at all, or say "Not walking ..." where a sighted person
   would simply walk off (that would mean the room it keeps is too wide for crowds)? How many "going round" lines in
   one walk, and is that too much to listen to? Does any walk end in a teleport or in silence? Her own account of
   it, when a blind tester has had it for an evening, counts for more than ours here. Two things to listen for there.
   Standing with two or more people within a metre of her, a walk with no step that keeps off them sets out through
   them, as walks did before: does that get her out, or leave her pushing against someone until "Finished walking
   ...: NAME is in the way"? And what she isn't told: a way round people that's under a metre longer is said as the
   plain walk, so she never hears who she passed (it was "around NAME: 2 stretches." and "2 of 2: ...", for a first
   stretch a step long). Does she miss knowing, or is it the noise it looked like?
8. **A narrow place**: the other avatar standing in the middle of a shop's aisle or a corridor 2 to 2.5 m wide, the
   walk's point beyond them. The way needs 2.6 m to pass someone standing mid-corridor (`docs/access-app.md` > How
   much room it needs), so here she's told "only as far as them", unless there's a way round no more than 10 to 12 m
   longer, which it takes: where it does, was that worth the walk, or would she rather have been stopped (or sent
   further)? Would a sighted person simply have walked past? With
   walking round people off, does the same walk get past, and is the other avatar moved or their person bothered? If
   passing is fine there, a way should be let squeeze by someone (as near as bodies allow, from 1) before it's cut
   short of them.

## At a show on Second Life

Not run yet (written 2026-12-04 by Claude Opus 5.5, with the change). `docs/access-app.md` at `//go` > At a show was
built and checked on OpenSim with bots standing still on a plain box; real venues are meshes, dancers, seats and
crowds, and how they read is only known from a log. Each look is an `audience:` line in the session log, so a tester's
log from a live show answers most of this without anyone else there. What to read in it, or ask:
1. **Was it read as a stage?** At a live show or a DJ set where she took the performer's offer or teleported to them:
   the `audience:` lines, how many below who can see them, how many up there with them, the stage's height. A show
   read as "not before an audience" says which part fell short: too few seen below (people out of view, sitting on
   benches or linked rows, which aren't counted), a glass booth front or an invisible wall hiding the performer, a
   stage over 2.4 m, a band bigger than its audience.
2. **Where it set her down**: among the audience, facing them, and not in a wall, a speaker or a table, nor on a
   balcony or another floor. Did anyone around react?
3. **Landing points**: clubs mostly have one. Did her offer still land her up beside the performer (Second Life lets
   an offer past a landing point, as far as we know), and was the move walked ("walking you down") rather than a
   teleport that went to the landing point? A walk off a stage with steps, or off one under 1.2 m without, should
   work; a higher stage with none has no way, and says so.
4. **The wrong way round**: a friend on their deck, roof or balcony with a few people below, read as a stage? Their
   offer would then move her off it.

## Walk-in portals on Second Life

Not run yet (written 2026-12-04 by Claude Opus 5.5, with the change). `docs/access-app.md` at `//go` > Into a portal
was checked on OpenSim with a box whose script teleports by llTeleportAgent; Second Life's walk-in portals teleport
by an experience, and how they answer the region's autopilot pushing her in is only known from a log. Each walk into
one is a `go: into NAME, a portal by ...` line in the session log and, unless a teleport or a question ended it, a
`go: into NAME: not sent; ...` line. What to read, or ask:
1. **Did stepping in send her?** The tester's Planet Z portal (Wild Pack's Christmas Wonderland, Grandmas Tales
   Portal: solid, left click touch) is the first: a walk to it should be "Walking ... into Grandmas Tales Portal." and
   then an arrival. "Walked into ..., but it didn't send you anywhere" there means the push didn't count as walking
   into it (the `not sent` line says whether she was held against it or reached its middle, and how far off).
2. **An experience she hasn't joined**: its question should end the walk quietly and be read; answering yes should
   send her.
3. **What counted**: portals named otherwise (an arch, a "gate", a "door to ..."), missed; things named for portals
   that aren't (a sign, a sales board, a building), walked into. Whether any `a portal by volume detect` line comes at
   all says whether Second Life sends that flag.
4. **Someone stepping out of a hub's portal** in front of her: "Stopped short of ...", not pushed through.
