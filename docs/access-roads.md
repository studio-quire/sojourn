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
  the map tiles by `tools/roadlog.py`): a wrong road steers her car wrong. Warnings can reach her sooner, off by
  default: a wrong one costs a false sound.
- The window-thread guard is built (2026-12-13; `docs/access-app.md` > Driving after someone > The window's thread
  held): a drive's turn and Up are let go from its own thread after 0.3 s without a tick, so mode 1, on the convoy's
  machinery, has it.

## What tells a road (the survey's findings and guesses)

- Land: Linden roads sit on Linden-owned protected parcels, often named ("Route 3" at Tridens, auto-return on): about
  85% sure. The parcel overlay gives each 4 m cell's ownership kind and parcel borders; parcel properties by point give
  name, owner, category, flags and the parcel's cells. Ban-lined parcels beside a road are hard edges. Too coarse alone:
  a diagonal road is a stepped strip of 4 m cells.
- Pieces: surface parts named as road. Heterocera's are "Atoll Road" variants ("Atoll Road (2x SM) lush cobble", "Arch
  Road Skin 1 -atoll", "Horisme Ramp 3"), "LDPW_..." pieces, Bellisseria's "LH - Med - Road ... Straight 1 10m v2.0",
  residents' kits ("Rustic Road V2 ...", "Road-16", "mesh road section"). Who owns them isn't known; Sansara's naming
  isn't known.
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
    default plywood, which says nothing about what a thing is.
  - Bare ground on road land is road only 8 m or more from a road piece: as far as is known mainland roads are pieces,
    and a road parcel wider than its pieces takes in a verge. How wide parcels are next to their pieces is for her log.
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
- **Steering** (mode 1): not built; it waits on the model reading her real roads right (above).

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
on narrower, a setting.

## Questions for her, when it comes to them

Keep right or to the middle; which key gives the wheel back once Left and Right pick junctions; the edge as clicks only
or a centring tone too; whether steering shifts her car's gears (it's slow in first and rolled back on Horisme Ramp 3).
