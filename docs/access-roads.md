# Sojourn Access: driving along roads

Written by Claude Opus 5.5, 2026-12-13, from the evening session's survey (an agent of that session) of the blind
tester's logs and the code. Agent-facing. The ask and where it stands: `docs/access-gaps.md` > 26; what's logged now:
`docs/access-app.md` > Walk mode > The road in the log (`road:` lines, `tools/roadlog.py`).

## What she asked for

A car driven along roads on her own, not into houses (the blind tester, 2026-12-13). Mainland roads first, private
regions' later; and both of two modes, hers to pick: the app steering while she sets the speed, or her steering while
the app warns at the edges. The car version of her train: the road as its track, junctions as its switches.

## Dependencies (which waits are real)

- The road model and both modes can be built and staged now, on a test road on the local grid. Nothing waits on her.
- What only Second Life can say, from her first log on 0.1.0.1502 or later: which overlay kind a road's land has,
  whether neighbouring regions send overlays and answer parcels asked of them, who owns road parcels and pieces and what
  they're called, how wide they are. Built to work from any of several signals, so a wrong guess costs tuning, not a
  rebuild.
- Steering reaching her waits on the model reading her real roads right (its silent reading in her logs, checked over
  the map tiles by `tools/roadlog.py`, and the model run again over a log's drive by `tools/roadreplay.py`): a wrong
  road steers her car wrong. Built and staged (2026-12-15, below), off by default. Warnings can reach her sooner, off by
  default: a wrong one costs a false sound.
- What the model reads right now (2026-12-14, one road: Route 1 at Concinna, below): a mainland road of named pieces
  with a resident's paving flush beside it, its width and middle within about half a metre, her on or off it, the
  paving and the verge not road, no false junctions; its bends as far as the replay can tell (below). Not yet seen: Linden roads of other kinds ("Atoll Road",
  "LDPW_...", Bellisseria's), a real junction, a road whose pieces aren't named, the first seconds in a new region (names
  come late: the land signal carries them), and residents' paving that shares the road's texture.
- The window-thread guard is built (2026-12-13; `docs/access-app.md` > Driving after someone > The window's thread
  held): a drive's turn and Up are let go from its own thread after 0.3 s without a tick, so mode 1, on the convoy's
  machinery, has it.

## What tells a road (the survey's findings and guesses)

- Land: Linden roads sit on Linden-owned protected parcels, often named ("Route 3" at Tridens, auto-return on): about
  85% sure. The parcel overlay gives each 4 m cell's ownership kind and parcel borders; parcel properties by point give
  name, owner, category, flags and the parcel's cells. Ban-lined parcels beside a road are hard edges. Too coarse alone:
  a diagonal road is a stepped strip of 4 m cells. Her first log (below) has a mainland road's parcel held by a group,
  not Governor Linden ("Route 1", flags as the Lindens' protected land's; the log's one sure Linden rez zone, Voss
  Lakeside's, is a group's too), so "the Lindens'" can't be counted on: the name carries it there. Residents' builds
  reach over onto road parcels.
- Pieces: surface parts named as road. Heterocera's are "Atoll Road" variants ("Atoll Road (2x SM) lush cobble", "Arch
  Road Skin 1 -atoll", "Horisme Ramp 3"), "LDPW_..." pieces, Bellisseria's "LH - Med - Road ... Straight 1 10m v2.0",
  residents' kits ("Rustic Road V2 ...", "Road-16", "mesh road section"); Route 1 at Concinna's are "Curved top road",
  10 m boxes with curved tops, a resident's (the Moles, who build mainland roads, have accounts that look like
  residents'), with "SIM CROSSING" helpers at a region's edge and plain "Object" kerb strips flush with the road.
  Sansara's naming isn't known.
- The collision model: what stands on or beside the road (barriers, kerbs, vehicles, people, houses).
- Not pictures: the view out of sight on her PC takes 18 to 25 s for a first frame and 0.4 to 3.6 s a picture, and only
  a vision model could read one. Rasterising up-facing surfaces on the processor gives the same labels for almost
  nothing. Pictures might matter later for private regions whose roads are painted on one big mesh.
- Map tiles (map.secondlife.com, public, as the VR client's map) show mainland roads 6 to 8 m wide: no use as a source
  in the app (low resolution, some roads faint), good for checking our reading offline.

## What's built (2026-12-13)

- **The road model**, silent (`Walk/RoadModel.cs`; Claude Opus 5.5): made on the road log's thread below normal priority,
  once a second while she's seated on anything not on rails that she drives or that has moved in the last 10 s; `road:
  model` lines in the session log (`docs/access-app.md` > Walk mode > The road in the log) and SojournRoad on the agent
  API (`model`, `classify`). Changes from the proposal below, and why:
  - The raster is 100 m square at 0.5 m, its middle 20 m ahead of the car, not 120 m round it: riding, the collision model
    keeps shapes ready only about 64 m round where she'll be in 2 s, so there's nothing to read further on. A build took
    3-6 ms on this PC over 14,800 triangles (129 ms the first, with its arrays made and compiled); about 1.6 MB kept
    between builds, 80 KB new a build.
  - Floors are followed out from the car's (a step of 0.45 m at most a cell, as `PathPlanner` follows them), not height
    bands: a bridge over the road, or a road climbing, is a floor of its own without a band to guess.
  - The texture signal takes the top textures of pieces found road by name or land (kept for the session), never the
    default plywood, blank, transparent or media, which say nothing about what a thing is (a SIM CROSSING helper's
    blank made a floor piano road on her first road). Learning from land carries the first seconds, before names come:
    learned from names alone, the test road's piece that's road by texture alone wasn't for its first seconds.
  - On road land means where a part's middle and its object's root's middle stand (2026-12-14), not the share of its
    cells on it: a neighbour's paving reaching over a road's parcel isn't the road's, and a big part only partly in the
    raster read either way from one second to the next.
  - A parcel is road land by two of: the Lindens', named as a road, long and narrow; named as something else ("Route 1
    Rez Zone", abandoned land) never (2026-12-14). Names saying something else: sidewalk, kerb, sign, fence, wall,
    lawn and the like, rez, parking, abandoned.
  - Bare ground on road land is road only 8 m or more from a road piece, and only on a parcel without road pieces
    (2026-12-14): her road's parcel reaches up to 9 m past its pieces (90% of its cells within 5 m), and from ground
    0.55 m under the road the pieces weren't on her floor, so the verge read as road.
  - A part's top within 15 cm of the ground is kept over it (the higher was kept before, 2026-12-14): ground a few
    centimetres over a road's piece is still the road, and taking it frayed the road's edges (8.5 m read where her road
    is 10).
  - The floor under the car is what a ray down from the seat meets unless that's under 60% of how high the seat rides
    over its floor (followed from build to build, per seat), when the surface under the car nearest that height is taken:
    on her road the ray met a parked car's roof she'd driven into, 0.8 m under a seat that rides 2.1 m up, and the model
    had no road within 10 m for a second.
  - Off the road, the trace starts from the middle of the road's cross-section on the line from her to it, and wherever
    it starts the road's way is sought over the whole half circle, then the way along it nearer her heading
    (2026-12-14): from the road's edge, and within 60 degrees of her heading only, sat across her road in the rez zone it
    went the other way along it, or across it, with a "bend" of 90 degrees at 0 m.
  - A parcel only its list may enter (and she's not its owner) counts as shut, as one the region reports she may not
    enter does: ban lines are hard edges.
  - Each build asks one parcel at most, through the road log's own asks and what it knows (`RoadLog.AskLand`): a parcel is
    asked about once, whoever wants it.
  - A junction's middle is where its other ways' middle lines meet (least squares), or for a T the foot of its top's line
    from the last middle traced before it, and its ways' turns are from the way she comes in (from that last middle). Placed where the
    cross-section first widened, the test road's T (6 m after a bend, its stem too short to be a way) came out 6 m off
    and its ways as "bearing left and sharp right".
  - Where she starts, and wherever the road ends within 15 m ahead, the road's way is the direction it's narrowest across,
    not the longest run: at a junction's mouth the longest run lies along the road she's coming to, and near a dead end
    along its corners (the traced middle leaned 2.5 m off there).
  - What stands on the road (a parked car, a kart left there) is labelled in the way but counts as road for its shape:
    another run's kart on the test road's T ended the east way's run short of a way.
  - No model is made in the moment over a border when walk mode and the session disagree about her region: one made then
    sat a region off, and said her off the road for a second.
  - Signals, weights and every number are constants at the top of `RoadModel.cs`, to tune from her logs.
- **Road warnings** (mode 2, `Walk/RoadWarnings.cs`): built, off by default (walk_road on Alt+0 > Driving and trains), on a
  thread of their own, ten passes a second. What she meets: `docs/access-app.md` > Walk mode > Road warnings.
- **The test road** on the local grid (`tools/access.py` `test_road`, `docs/access-testing.md` > the road model): Route
  Nine, pieces from Atelier's edge east over the border into Atelier East, a bend right onto a stretch running south-east
  (its land a stepped strip of 4 m cells), a bend right onto a short stretch south, and a T; road by name, one piece by
  texture alone, the T's east arm by land alone; its parcels divided off and named by the estate's owner (another
  account); a house beside it and a parcel only its list may enter. The visitor's `rez` turns and textures pieces (`rot`,
  `texture`, `exact`); Atelier East's land is put back to one parcel by the grid console's `land clear`.
- **The replay** (`tools/roadreplay.py`, `Walk/RoadReplay.cs`; Claude Opus 5.5, 2026-12-14): the model's build run
  again offline at each place a log's `road: model` lines had her, on the scene the log's road lines saw (parts with
  their boxes, names and top textures; parcels with their cells; the ground from the rays), through the same code as
  in the session (`RoadModel.Build` reads the world through `IRoadWorld`, `Walk/RoadWorld.cs`). About a second for a
  drive; prints the log's reading and the replay's for each place, and pictures of the labels with the parts and the
  middle traced. What it can't know: parts the log didn't write (under 2 m, off the road's level, beyond 25 m), cut
  shapes (her road's pieces have curved tops whose cut isn't logged: the wedges between pieces on a curve stay open in
  the replay), meshes' own shapes, the ground under parts, and which names hadn't come at the time. So it settles what
  the model does with what was around her, not centimetres at the road's edge.
- **Steering** (mode 1, `Walk/WalkMode.RoadDrive.cs`; Claude Opus 5.5, 2026-12-15): built and staged on the test road,
  off by default and kept out of Alt+0, F1 and `//help` (`walk_road_steer`, `walk_road_keep` on SojournSettings);
  reaching her waits on the model reading more of her real roads right (above). What she'd meet, and the log:
  `docs/access-app.md` > Walk mode > Steering along the road; its test, "steering along a test road". Shift+E starts it
  and gives the wheel back (`//road`, `//road off`); Up and Down her pace in steps; Left and Right the way at the next
  junction, round its ways, or for the next one before it's known (left, straight on, right). Where it went from the plan
  below, and why:
  - The convoy's machinery took a road aim cleanly: a `RoadRun` beside the route drive's `RouteRun`, its `RoadAim` beside
    `RouteAim`, the tick's pace and keys shared by the two ("paced"). So it has the crossings, the seat not sent, in the
    air, the window's thread held and never backward without anything new.
  - It follows a lane, not the traced middle: the middle moved right a quarter of the width on roads 7 m or wider, each
    model's every metre, smoothed, in the grid's metres, so a model a second old still steers right and a crossing moves
    nothing. Through a junction, a curve from her lane through where it meets the way out's.
  - Two paces the plan didn't have: a bend's (the lane's curvature, 2.5 m/s² across), and the turn the car is making
    toward its aim (the test's kart spun swerving at 8 m/s when the lane jumped aside). Stops are planned at 1.5 m/s² and
    a few metres back, as the kart, whose Down can't be pressed under 6.7 m/s, coasted past each planned like the rest.
  - At a junction the lane is held from the last model that had it, from 6 m before its mouth till she's out on the way
    picked: from the test road's T's mouth the model read a bend into one arm, and the lane went with it. And a model with
    the road ending over 10 m sooner than the lane has it waits for the next to agree: at the test road's border one model
    had the road 0.8 m wide and ending there, its pieces' names gone for a moment. Both are the model reading wrong for a
    second, which her real roads may do in other ways (her logs' `road: a model has the road known for` lines will say).
  - What's in the road: the model's "in the way", and rays along the lane at bumper height (0.3 m) for what it counts as
    floor. A kart 0.45 m tall left on the test road (another step's) was road by land, its top a step up from the road and
    nothing of it the 0.5 m over its floor that "in the way" needs; two drives ran into it. The model's own thresholds
    were left (her pieces' curved tops would read differently, and the replay can't show it).
  - Backing off when stuck wasn't brought over: stuck on a road most likely means the model's wrong or something's in
    the way, so the convoy's own end stands (not moving for 6 s with Up held: let go, said).
  - Defaults for her questions (below): keep right on roads 7 m or wider (a setting, `walk_road_keep`: right, middle,
    left), Shift+E gives the wheel back, gears not touched.
  - Left (the building agent's list, 2026-12-15): nothing steers while Space's stop or the road's end brakes (the kart
    drifted up to 1.2 m off its lane); the road warnings and E have no low rays, so a thing under 0.5 m whose top is a
    small step up from the road reads as road to them; the model builds bad snapshots in a crossing's first second (the
    drive's guards hold through them, the warnings don't); the pace is capped about 16 m/s by the 60 m the model knows
    ahead; and stop distances are a kart's (strong reverse, little coasting), not a car's.

## Her first road (Route 1 at Concinna, 2026-12-14)

Her log of 0.1.0.1507 (`tester-20261215T005703-441488`, ride 11, 19:46-19:51) has her motorbike on Route 1 at Concinna:
mainland (Governor Linden's abandoned land beside it; Route 1's parcel has the Lindens' protected land's flags, though a
group holds it), not her own road. Its pieces, "Curved top road", are 10 by 10 m boxes, a resident's, laid one wide
(a 10 m road), with two more beside them at the "Route 1 Rez Zone" lay-by, mostly under other paving now. Route 1's
parcel is about 25 m wide. South-east of the road a resident's car park (Blackwater Landing's flat "Object" platforms,
dark on the map tile) lies flush with the road, 2 cm lower, its linksets reaching onto Route 1's parcel and the rez zone;
a Jaguar was parked on it. She started in the rez zone facing north, crossed the road onto the grass north of it, came
back, turned south across it onto the car park and into the Jaguar, then drove west along the road for 80 m and off its
north side.

What the model (0.1.0.1507) read, against the pieces' boxes:
- Right: off the road on the grass north of it, by 2-4 m and on the right side (16 readings, 19:47:49-19:48:48), and
  just off its edge at 19:50:27.
- Wrong: on the road it had the road 17-35 m wide where it's 10, its middle up to 9 m off (19:50:24: "7.8 m right of its
  middle, 24.5 m wide" with her 0.6 m right of the middle), junctions where there were none (12 readings), and the car
  park as road, 29 m wide. Why: the car park's parts reaching onto Route 1's parcel and the rez zone (named as a road
  by "Route") were road by land; their textures were then learned as road textures, and every platform of the car park
  (the biggest 24 by 50 m) and a floor piano (blank, learned from a SIM CROSSING helper) became road by texture.
- Wrong: at 19:50:31-33, 5-7 m off the road's north side, it had her off with the road 2.3 m to her right, then on a
  road 0.5 m wide: the parcel's bare ground 8 m or more from the pieces, on ground 0.55 m under the road.
- Wrong for a second (19:48:58): no road within 10 m, its floor the Jaguar's roof.

After the changes above, replayed over the same drive: on the road her place within 0.3 m of the pieces' geometry (0.5
at the lay-by; e.g. 19:49:52, 4.4 m left of the middle where it's 4.3), widths 9.3-11.5 m, no junctions, the trace along the
middle for 60 m; the car park off the road, or no road within 10 m where she was more than 10 m from it; off the
road's north side at the right distances and on the right side; the ski runs and the sky track earlier in the log no
road, as before. The replay can't judge bends on her curves (the open wedges, above): changing how bends are read was
tried and dropped, as it read the lay-by and those wedges as bends.

## The road model (as proposed; what changed is above)

Rebuilt about once a second off the window's thread:
1. Road land: overlay borders plus one parcel request a parcel near the way (its region and neighbours); Linden-owned
   strip-shaped parcels are road, ban-lined ones hard edges.
2. Road surface: up-facing surfaces at the car's level rasterised at 0.5 m over about 120 m, with height bands for
   bridges and tunnels as `PathPlanner` has floors. A prim is road if it lies on road land, or its name says road, or it
   shares a top texture with the road piece under the car. Names asked nearest first along the heading, within
   `ObjectViews`' spare asks.
3. In the way: the collision model's solids standing on the road.

Centre line: traced from the car, every 2 m the middle of the drivable cross-section, which also gives the width. A
junction: the cross-section suddenly widening; its ways found by an arc scan, a way at least 3.5 m wide running on at
least 15 m. An area much wider than a road (the freight hubs at Tridens and Congrua) said as an open area, not a list
of ways. Parcel names name the ways ("Route 3 goes left").

## Mode 2: she steers, the app warns

Sounds for what's quick, panned to its side: an edge cue when where she'll be in 1 to 1.5 s is within about 1 m of an
edge, quickening as it nears; a distinct off-the-road sound with words once, then "back on the road"; curves called ahead
("bend right, 40 metres") and junctions with their ways, as audio racing games' co-drivers do; a key that says where she
is on the road. Suits slower driving: position updates and speech lag.

## Mode 1: the app steers

The convoy's machinery with a road aim beside the route drive's `RouteAim`: the next stretch of centre line as its track
and a pace, bringing the learned steering offset, Down only in measured presses, never backward, crossings, and backing
off when stuck. The pace is the lowest of hers (Up and Down in steps, said), the curve's, a turn's at a junction, what's
in the road, and stopping within the road known. Left and Right pick the way at the next junction, cycling, as at a rail
switch; with nothing picked and no way straight on, it stops at the junction. Space stops; a key gives the wheel back.
Off the road by more than about 3 m for 1.5 s: stops and lets go, as a route drive running wide does. The road unknown
ahead: slows to stop within what's known, says so, and hands the keys back. Keep right on roads 7 m or wider, the middle
on narrower, a setting. Built 2026-12-15 (What's built > Steering, above, for where it went from this).

## Questions for her, when it comes to them

Keep right or to the middle (built: right on roads 7 m or wider, a setting); which key gives the wheel back once Left and
Right pick junctions (built: Shift+E, which also starts it); whether Left and Right should go round a junction's ways or
stop at its ends; her pace's steps (built: 0, 2, 4, 6, 8, 10, 13, 16, 20 m/s); the edge as clicks only or a centring tone
too; whether steering shifts her car's gears (it's slow in first and rolled back on Horisme Ramp 3; built: not touched).
