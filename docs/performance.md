# Frame time and the VR budget

Written by Claude Opus 5.5, 2026-10-20 to 10-29; reorganised around how things are now on 2026-10-31. Agent-facing.
Measured on the RTX 5070 (12 GB) and Ryzen 5 9600X, Release builds, vsync off. Every number carries the date it was
measured; later work may have moved it. Where another session's work shared the GPU during a run, it says so.

## Where the frame goes

- **The budget.** The Quest 3 over Link at 90 Hz: 11.1 ms a frame, of which the GPU gets ~9 ms (Link's compositor and
  encoder take 1-2). Link recommends 2448x2672 an eye; the eyes are full size by default (`resolution` 1, the user's
  call 2026-10-26; auto, following the GPU, is the option: `docs/vr.md` > Dynamic resolution) and the user's settings
  have shadows at 3072. A Quest 3 eye is about 2064x2208 at 1.0x. Link's rate (72/80/90/120) is the person's to set;
  at 72 Hz there are 13.9 ms.
- **In busy places it's the GPU.** Calm regions ran 8-9 ms of GPU a frame (2026-10-27); busy SL places 18-40 ms
  (Mirromere, Calas Galadhon, Envision, Tempura; 2026-10-27/28), steadily, not only while arriving. In the headset at
  Tempura the render thread's CPU was 5-8 ms a frame (2026-10-28, once the frame-end thread took over the wait before
  releasing images: `docs/vr.md` > The rig > Overlap), so the GPU is what runs over. What costs there, roughly in
  order: blended faces (the alpha pass, and the pool of them drawn before the water), local lights and projectors in
  rooms full of them, shadows (4-16M triangles in the maps), the lighting chain (ssao blur ~0.85 ms an eye everywhere),
  probe captures while a place fills in. The GPU in busy places, below, has what was done about each and what's left.
- **Where a calm frame goes** (the local grid's dense scene, 2026-10-20: two eyes of 2064x2208, 98 degrees, shadow cap
  1536, the plaza view; before light tiles, the lenses' hidden area and the alpha paths):

  | pass | ms an eye | ms a frame |
  |---|---|---|
  | shadows (4 sun cascades, 2 projector maps; drawn once for both eyes) | | 1.14 |
  | G-buffer | 0.68 | 1.36 |
  | sky (after geometry, only uncovered pixels) | 0.01 | 0.03 |
  | sun shadow + SSAO into the light map (`sunlight`) | 0.49 | 0.97 |
  | the light map's two blur passes (`ssao blur`) | 0.55 | 1.10 |
  | sun, ambient and reflection probes (`light.frag`) | 0.59 | 1.19 |
  | local lights | 0.56 | 1.11 |
  | projectors | 0.25 | 0.50 |
  | fullbright, avatar alpha, water, haze, alpha | 0.49 | 0.97 |
  | post: tonemap, CAS, glow, combine, SMAA, present blit | 0.45 | 0.90 |
  | skinning | | 0.17 |
  | total | | 9.5 |

  The deferred lighting chain (six fullscreen passes, each reading the G-buffer again) was half the frame; then
  shadows, fitted to the centre view and shared by both eyes. The viewer sizes shadow maps to the screen, which at a
  headset eye's size made them the costliest pass (2-3.5 ms) until the cap: the dense scene at headset size took
  9.3-11.4 ms a frame uncapped, 7.8-10.0 at 1536.

## How to measure

- **The bench**: `python tools/client.py run --bench [--stereo] --eye WxH [--fov 98] [--quest-eyes] [--shadow-cap N]
  --sky noon --bench-out FILE` holds a set of views (Multitude's comparison views of Atelier by default, or
  `--bench-views FILE`: a view a line, name, eye, focus) and a moving orbit, each for `--bench-seconds` after a warm pass
  that waits until everything in view and its reflection probes have loaded. Per view: frame time (mean, p95), GPU ms
  (timestamps), render-thread CPU (scene and draw list, avatars, probe planning, recording), draws and instances, then
  GPU ms per pass group. Every pass reads as ms a frame, both eyes (tables from before 2026-10-27 give per-eye passes an
  eye). Screenshots of each view go to `local/client/shots/`. The bench always renders on the main thread.
- **Comparing two ways on a shared GPU**: `SOJOURN_AB=NAME` flips a switch every frame and tags each pass `|on`/`|off`
  (`docs/rendering.md` > Measuring on a shared GPU, which lists the switches and their traps); an A/A run differs by under
  0.05 ms. Run-to-run noise otherwise is ~5-10%.
- **Per frame**: `SOJOURN_FRAME_LOG=FILE` (frames.csv: time, frame ms or the headset's display-time step, CPU ms, fence
  wait, probe captures, assets pending, the scene phase's parts, GC collections and pause since the last frame, the
  loop's own CPU before and after the render, the main thread's wait for the world and the wake lead), summarised by
  `tools/vrlog.py` (late frames, those with a GC) and per 15 s window by `tools/perfrun.py`. `SOJOURN_GPU_LOG=FILE`:
  every frame's GPU ms and loading's parts of it (uploads and their bytes, probe captures and faces, impostor captures,
  a few big passes), summarised per window by `tools/gpuarrival.py`. `SOJOURN_PROFILE_MEDIAN=1` reports a window's
  median frame per pass; `SOJOURN_PROFILE_CASCADES=1` times each sun cascade.
- **A session's log** (every 10 s, `logs/session-*.log` in the base dir): `view:` (objects drawn and culled, draws, the
  scene phase's parts: sync, shadow fit, avatars, objects, particles; worn meshes and palettes; the scene budget's
  step), `content:` (lights, projectors, blended faces, particles, triangles an eye and in the shadow maps), the pacing
  line (the costliest passes; water in three parts: `water haze`, `pre-water alpha`, `water`), `assets:` (fetches,
  decodes, mesh queue, `N MB decoded waiting`, memory), `governor:` (below), `gpu:` from `perfrun.py` runs. These are
  what a main-grid session leaves to read afterwards.
- **CPU and memory**: `tools/cputrace.py` profiles the render thread; `SOJOURN_ALLOC_PROFILE=1` logs allocation by type
  every 10 s; `tools/alloctrace.py` says where allocations come from (the runtime's allocation ticks with stacks, read
  by `tools/alloctrace/`, a small TraceEvent program); `tools/heapwho.py` takes a gcdump of the running client and says
  what holds the heap.
- **The performance grid**: the local grid never had content like SL's, so `tools/forest.py` builds one (our own
  content): four regions of 27.8k objects (~420 mesh trees and ~2500 mesh ferns a region with alpha-masked leaf cards,
  grass cards, rocks, prim ruins, ~2000 clutter prims each with its own texture) and 8.9k textures encoded as SL's are
  (J2C, 5 levels, LRCP layers, the same bytes per size). It lives on a second grid copy so performance work never
  disturbs the usual one: `SOJOURN_GRID=perf-grid python tools/grid.py start` (ports 9740-9743, account Sojourn Perf).
  Scenes: `forest`; `places` (`tools/forest.py places --load`: four far regions with their own meshes and bump-mapped
  clutter, for `tools/teleports.py`, which teleports round them and times each stop); `crowd` and `forestcrowdfull`
  (`tools/crowd.py`, Crowds below). `python tools/perfrun.py LABEL [--cold] [--headset-size | --vr-sim] [--dll DIR]
  [--look X/Y/Z] [--set name=value] [--say "..."]` runs a timed session there. Close-ups of particular costs are
  `tools/render_scenes.py` scenes on the usual grid (flowers, club, shore, mist, particles, statue, flexi: `docs/rendering.md`
  > Test scenes).
- **Making the local grid behave like a busy SL place**: `SOJOURN_FETCH_LATENCY_MS` / `SOJOURN_FETCH_KBPS` give asset
  fetches a far grid's latency and bandwidth; `SOJOURN_TEX_FULL=1` makes every texture want full size (as if inside every
  object), which fills video memory the way busy places do; `SOJOURN_GOVERNOR_PERIOD_MS=N` judges frames against N ms
  (small to make the governor act on the desktop, 1000 to keep it out of a bench); `SOJOURN_VRAM_BUDGET_MB=N` caps the
  video memory budget.
- **How representative the forest is**: in the headset path it reproduced the first main-grid session's shape closely
  (2026-10-25). It lacks scripts and moving objects, PBR materials, SL's network (latency is simulated for fetches only)
  and SL's object counts in the biggest builds; the real busy places cost 3-4 times our rebuilds of them at the same
  size, for reasons not pinned down (The GPU in busy places). `--vr-sim` runs in Meta's XR Simulator, whose synchronous
  compositing adds ~8-11 ms of "rest" a frame that Link doesn't (Link: 0.3-0.5 ms). Crowds: the system avatar of the
  dense scene and `SOJOURN_AVATAR_CLONES=N` are far lighter than SL's mesh bodies; use `tools/crowd.py`.

## The load governor

`Realtime/LoadGovernor.cs`, `World/TextureStore.cs`. Built 2026-10-27 after a session died at a busy place: textures
had climbed to 5.3 GB with no ceiling, the GPU paged (the sunlight pass 54-79 ms) and Windows reset the driver. The
user's rules (2026-10-27): **nothing already loaded changes how it looks** (no lowering shadows, SSAO, reflections,
lights, LOD or resolution), and **loading may slow down but never stops**. Two exceptions the user approved, both far
away and gradual: the shadow and impostor trims below. Setting `load_governor` (menu > view, on) turns off the frame
side; video memory is governed regardless.

### The frame

Half-second windows of each frame's dearer of GPU time (which includes its uploads and their mip chains, pass
`uploads`; the draw list's own copies are `frame data`) and render-thread CPU, against the display's period (the
headset's, else 60 Hz). A level rises after a second over its threshold (at once only past 3 periods: the GPU paging)
and falls after 4 s under 0.8 of it. Levels change only how fast things load, never what's drawn:

| | level 0 | 1 (over 1.0 periods) | 2 (over 1.4) | 3 (over 1.8) |
|---|---|---|---|---|
| textures uploaded a frame | 12 MB / 1.5 ms | 6 MB / 0.75 ms | 3 MB / 0.4 ms | 1.5 MB / 0.25 ms |
| meshes uploaded a frame | 8 MB / 1 ms | 4 MB / 0.5 ms | 2 MB / 0.3 ms | 1 MB / 0.2 ms |
| face resolving a frame | 2 ms | 1.5 ms | 1 ms | 0.5 ms |
| decode threads, fetches | 4, 8 | 3, 8 | 2, 6 | 1, 4 |
| a texture or mesh over the budget goes | every frame | every frame | every 8th | every 90th |
| impostor captures a frame, their refresh | 4, full | 4, full | 2, half | 1, a quarter |
| stale reflection probes refreshed | as usual | as usual | a tenth as often | a tenth, a face a frame |
| new objects beyond 16 m | | | | held, let in at a rate |

- **Held objects come in at a rate** (the user's rule after MagnetiS, 2026-10-27, where busy places ran 20-30 ms a
  frame steadily and nothing far ever came): 32 a second when the hold starts, doubling every 4 s it lasts (a thousand
  a second after 20 s): a hold that doesn't bring the frame down means the place is heavy, not its loading. Each frame's
  allowance goes to the largest size classes on screen among what the last frame held (`RenderWorld.Admit`); once let
  in, an object is never held again. Only objects never drawn are held, so nothing drawn is taken away.
- **The draw distance doesn't come in for slow frames**: with far new objects held, a cut only took away what was drawn
  past it and kept anything beyond from ever loading (at MagnetiS it sat at 64 of 128 m for a whole session). It comes
  in only for video memory (below).
- **Trims: what's drawn far away, under lag** (the user's approval, 2026-10-27). After 1.5 s of windows over 1.05
  periods, a step every window while still over: full-detail shadows reach less far (the last sun cascade's far end,
  4% a step, down to half and never nearer than just past the third cascade, `ShadowSettings.FarReach`; map sizes and
  the person's settings don't change, and the coarse far cascade carries shadows on beyond, so the trim moves where
  shadows turn softer rather than where they end: `docs/rendering.md` > Where shadows end), and avatars beyond a
  distance become impostors (from 48 m in, 2 m a step, never nearer than 20 m; each avatar with the crowd's 15% band, so
  nobody flips at the boundary; not those set "always", nor with `full_avatars` 0). They come back after 5 s under 0.85
  periods at half that speed, and for a minute after the last cut no further than a step past where it stopped
  lagging. `SOJOURN_SHADOW_REACH=F` holds the shadow trim at F. What the shadow trim buys: nothing in the forest
  (cascade 3 0.54-0.81 ms a drawing at x1 and x0.5 alike, 2026-10-29); SL's busy places, with far casters by the
  million, are unmeasured, as is what the impostor trim buys with a real crowd.
- **No oscillation** (the user's headset test, 2026-10-27: jitter was worse at medium lag than heavy, frames on time and
  late by turns): hence the levels' hysteresis above, the held objects' smoothly rising rate, the trims' slow return,
  and the shadow cascades fitting the person's draw distance whatever the memory cap does.
- **Approved but not built**: slowing far particles' and far texture animations' updates (particles are generated from
  their history each frame, so a slower rate would show as stepping and save little), far objects' scene updates.

### Loading in the GPU's spare time

Since 2026-10-28 (`BeginLoading`, `UploadBudget`, `MayForce`, `ProbeFaces`): each frame's timestamps say what the scene
costs without loading (passes `uploads`, `probes`, `impostor captures`; `PassProfiler` hands each frame's parts to the
governor as a `GpuFrame`), the estimate rising at once and falling slowly. Loading may spend what 90% of the period
leaves after it, never less than 2% of the period (0.22 ms at 90 Hz: loading slows but never stops), at most 2 ms, with
up to 1 ms saved up. Uploads take it first (their byte budgets the lesser of the level's and that); a texture or mesh
over the budget goes on the level's turn only once 0.75 ms is saved up; probe faces get what's left (a capture in
progress waits a frame when no face fits, never more than seven in a row). The costs (bytes per GPU ms, a probe face's
ms) are learnt from the timestamps. The levels still cap everything, and streaming's first-look sizes still plan by the
level's budget. `SOJOURN_GPU_PACING=0` for a before. The 10 s line says `loading on the GPU X ms a frame (scene S, spare
P; uploads N MB a ms, a probe face F ms)`.

Why: at a heavy place it can't help, near the budget it's the difference. At Mirromere (2026-10-28: 18-40 ms a frame
for 12 minutes) loading's GPU work was a few percent of the frame (uploads under ~0.7 ms, probe captures 0.7-1.0 ms now
and then), so holding it back can't bring such a place near its budget: the scene is what costs. In the forest arriving
cold (scene ~10.5 of the 11.1 ms, full Link size, shadows 3072, `SOJOURN_GOVERNOR_PERIOD_MS=11.1`), probe captures took
0.5-0.8 ms a frame for 30-40 s and put 60% of arrival frames over (uploads: ~15 MB per GPU ms with their mips, 0.01 ms a
frame on average there). Same build, pacing off / on (`local/perf/f3-*`, `h1-*`):

| | off | on |
|---|---|---|
| frames over 11.1 ms while probes were captured | 1641 of 2684 (61%) | 512 of 5611 (9%) |
| GPU frame median / p95 then | 11.0-11.2 / 11.5-11.7 ms | 10.4-10.8 / 11.1-11.3 ms |
| textures and meshes in view loaded (pending under 20) | 9.7 s | 9.9 s |
| reflection probes all captured | 36 s | 71 s |
| as if twice over budget (period 5.5 ms): loading's GPU a frame, frame median, probes done | 0.35-0.54 ms, 10.6-11.1 ms, 49 s | 0.22 ms, 10.6-10.9 ms, 73 s |

Floors of 1.4% and 4% of the period bracketed the choice (probes not done after 90 s; 866 frames over).

**Single submissions stay bounded**: every frame's loading work is in its own command buffer under these budgets; the
biggest single item is one texture or mesh over the budget (a 2048 bake, 16 MB with mips, ~1 ms of GPU); texture
shrinks are 48 GPU-side copies a frame; probe captures a slice of faces (whole captures only for the default probe);
the 64 MB staging ring submits and waits when full rather than growing a frame. Nothing comes near Windows' 2 s
timeout.

### Video memory

Always on: it's what keeps the driver from paging. Four times a second, VK_EXT_memory_budget: the process's
device-local use against what Windows budgets it, less the free space inside our own allocator's blocks. The budget
moves with other processes' use of the card (before a reset on 2026-10-28 it dipped 10.9 -> 8.7-9.0 GB for minutes),
so the target follows it: the budget less 1 GB or 10% (the headset's compositor and Link's encoder are other
processes; a new set of render targets lands between two looks).
- **Within 512 MB of the target** textures stop growing: no sharper copies, first looks a level down, and what's been
  out of view 10 s comes down three levels (2 s once over the target).
- **Over the target** a pressure 1-13 rises a step every 250 ms (two past the budget itself), and textures on screen
  come down by ceil((p - s) / 2) levels, at most 3, where s = log4(screen area / 256 px): the smallest on screen first,
  the largest (nearer than their radius) last; what's been unseen 5 s is evicted, 512 MB a pass. Shrinking is a GPU copy
  of the image's own smaller mips into a smaller image (no decode, memory back in three frames, 48 a frame). Geometry idle
  10-30 s and idle render targets go sooner while memory is short.
- **Easing**: a step only 20 s after the pressure last rose and once a GB under the target, then every 4 s; sharper
  copies come back through the scheduler from disk. So textures don't go sharp, soft and sharp.
- **The draw distance, as a last resort**: if the pressure is at its top and still over for 1.5 s, the draw distance
  comes in from its far end, 4 m every half second, to no less than half the person's (48 m at least), and goes back out
  after 5 s with textures free to grow (768 MB under the target), 2 m a half second, for a minute after its last cut no
  further than 4 m past where it stopped. Objects already in reach stay out to 6 m past the cap, in view or not; new
  ones come in only within it (`ViewSetup.NewDistance`, `SceneObject.InReach`).
- Measured (2026-10-27, `places` and `tools/teleports.py`, 6 stops of 40 s, two eyes of 2448x2672, shadows 3072,
  `SOJOURN_TEX_FULL=1`; process memory from Windows' GPU Process Memory counter): ungoverned (`SOJOURN_VRAM_GOVERNOR=0`),
  1.2 GB at login and 5.06 GB 100 s in, still climbing; governed against a 3 GB test budget (target 2.6), at most 2.86 GB
  over the whole route, pressure at most 3; against 2 GB, at most 1.95.

### Texture slots

Since 2026-10-27, after a headset session crashed four teleports in on `bindless texture table full` (17k textures
known, nothing ever evicted, since memory was within budget). The bindless table is as big as the device allows up to
65535 (slots reach shaders as 16 bits of a push constant, 0xFFFF meaning none), said at start (`video memory: ...; 65535
texture slots`). World textures ask with `Bindless.TryAllocTexture`, leaving 1024 for the renderer's own images; with
none free an upload or shrink goes back in its queue and waits, never throws. The cube table can't throw either: a
probe that can't get two cube slots reuses the longest-unused resident probe's maps, or waits.

Every texture has two times: last drawn (`LastUsed`) and last near (`NearAt`: part of something within a view's draw
distance that wasn't drawn: culled by direction only, avatars behind you with their bakes and attachments, impostors
out of view, worn things between captures, your own HUDs and head attachments, projectors and Linden plants out of
view; touched every 10 s at most). `TextureStore.Reclaim`, under the face resolvers' write lock: every 2 s, textures
neither drawn nor near for 3 minutes are let go (left behind by a teleport, beyond draw distance), 256 a pass, so a
place left behind drains over a minute; every frame, if fewer than a sixteenth of the world textures' share is free,
the longest unseen not drawn in the last 2 s go until an eighth is, far and left behind first, what's only behind you
last. Eviction for memory goes in the same order. A let-go texture's image and slot are retired like a replaced one
(freed three frames on) and it comes back through the scheduler from disk (bakes from their source) when next wanted.
For tests: `SOJOURN_TEXTURE_SLOTS=N` (at least 2048), `SOJOURN_TEXTURE_IDLE_MS=N` (at least 10 s).

### The 10 s line

`governor:` the frame's cost against the period (and the worst window), the level and what it does, the draw distance
against the person's (and the least), new objects held and let in with the rate, the trims (`full-detail shadows reach
x0.72 (90 m of 125; least x0.60), coarse beyond`, `avatars past 30 m as impostors (nearest 24 m)`), video memory in use /
budget / target with textures, geometry, render targets, probes and our allocator's use, whether textures are held,
the pressure, textures shrunk (MB), evicted and sharper copies dropped, `texture slots U of M (most N), K unseen 180 s
let go (MB), J let go for slots, uploads waited for a slot W times`, and loading on the GPU (above). A low slot table
also logs `texture slots low: ...` (at most every 5 s). At start: `video memory: ... MB, this process budgeted ... MB`.

## Memory over a long session

A sitting on 2026-10-28 grew until the PC had 2 GB free (the managed heap 2.9 -> 10.4 GB, doubling in 22 minutes at one
place, 131k texture decodes for 17k textures, the governor at level 2-3 throughout). Causes and what's there now, mostly
`World/TextureStore.cs`:
- **Decoded pixels waiting for upload are capped.** Under lag every texture of a busy place sat in memory as RGBA behind
  the throttled uploads, fragmenting the large object heap. Streamed decodes now stop at 256 MB waiting
  (`SOJOURN_DECODED_CAP_MB`) for anything bigger than a frame's upload budget, and at twice that for everything; at most
  16 fetched textures wait for a decode thread. Small ones a frame's budget takes still go past the cap (a cap full of
  big ones had left every small one waiting). A texture with nothing on screen whose wanted size doesn't fit a frame's
  budget comes in first at a level a quarter of it takes (256x256 at level 3), from its own queue after the bakes and
  ahead of sharper copies, without the forced turn, then sharpens as usual (`TextureStore.StreamLevel`): otherwise a big
  texture new to a place stayed grey for minutes (rain walls at Missing Melody, 2026-10-28).
- **No second decode while one waits for its upload**, unless video memory wants it smaller than what's waiting (the
  scheduler had decoded such textures again every pass: 5699 decodes for 1949 textures in the reproduction, 1736 for
  1985 after).
- **Let go with the image**: an evicted texture's CPU-side data (a bake's morph mask, a sculpt map's pixels, a waiting
  decode) and its dictionary entry. Avatars' morph-mask cache lets go a minute after the wearer was last drawn; a bake's
  morph-mask channel is sampled once for the seven masked morphs and dropped.
- **Pools don't hold left regions**: DrawPlan's pooled parts and Avatars' pooled entries let go of their scenes after
  each frame (a gcdump had 9 RegionScenes for 5 regions: left regions, 27k objects, held only by pools).
- Also let go now: geometry built under lag but not yet uploaded, when idle (~250 MB uploaded for nobody after a
  teleport); the particle tracker's entries with their region; animations after 10 minutes unplayed, or past a minute
  while over 64 MB. Deliberate caches: mesh bytes (256 MB, oldest out), decoded pixels waiting (the caps above).
- The console's memory part tells live from fragmented: `memory WS MB, private P MB (heap H MB, F fragmented, C
  committed; last full collection left gen2 G (g free), large L (l free))`: the working set, private bytes (what's
  committed, paged out or not: on a PC short of memory the working set falls below the heap), and each part's free
  space after the last full collection (the large object heap is never compacted, so its free space stays committed);
  the assets part says `N MB decoded waiting`. `tools/heapwho.py exact` reads the running process itself and says
  what each part holds: live, dead and free bytes, by type and by holders.

The reproduction: `places` with `SOJOURN_TEX_FULL=1 SOJOURN_GOVERNOR_PERIOD_MS=2 SOJOURN_VRAM_BUDGET_MB=4000
SOJOURN_FETCH_LATENCY_MS=120`, two Quest-sized eyes, `tools/teleports.py` (before: the user's build of 2026-10-28):

| | before | now |
|---|---|---|
| managed heap, by minute 4 | 0.3 -> 3.0 GB, still climbing (stopped for the PC's memory) | 0.3 -> 0.8 GB, then 0.8-0.9 to minute 22 |
| live in gcdumps | 0.95-1.67 GB at 2-4 min, 1.36 of it decoded pixels | 0.45-0.46 GB at 4-22 min, 0.27 decoded pixels |
| large object heap, fragmented | 2.9 GB, 1.2 fragmented, at 4 min | 0.6-0.7 GB, 0.1-0.3 fragmented |
| process private bytes | 1.7 -> 6.6 GB at 4 min | 4.6-5.0 GB from minute 4 to 22 |

At ordinary settings the caps never bind (0 MB decoded waiting at every line) and teleport loading times matched the
old build's within noise. On the main grid: the memory line should stay level at a busy place under lag; if it
doesn't, `tools/heapwho.py` some minutes into the growth says what holds it.

### Sojourn Access on a small PC

The blind tester's log of 2026-11-01 (0.1.0.718, 3.5 hours, most of it seated on a train across Bellisseria's regions,
the view on the processor; an 8 GB PC beside NVDA): the process 617 MB at login, 2.0-2.4 GB from the first ten minutes
on; the managed heap ~2 GB, of which a full collection left ~0.7 GB in gen2 and 1.1-1.4 GB in the large object heap, up
to 1.2 GB of it fragmented; 184 GB allocated (~15 MB/s; ~5 MB/s seated and still near ~16,600 objects, 10-30 while
moving), 107 s of collection pauses in all. The view drew only 13 frames all session, so this was nearly all the app
between pictures. What it was (Claude Opus 5.5; `tools/accesssoak.py` reproduces the pattern on the perf grid's places,
`tools/alloctrace.py` and `tools/heapwho.py --path` found the holders):
- **Whole-region scans as garbage, mostly large-object**: walk mode's `Me()`, several times a 50 ms tick, copied the
  region's whole prim dictionary (`ConcurrentDictionary.Values` is a copy) to find the seat's linkset whenever the
  person was seated, walk mode on or off; the collision model listed every prim within the draw distance once a second
  (a tuple each) to keep shapes ready; the view's effect tracker rescanned, five times a second, every region no frame
  had indexed yet, a copy of its prims each pass; the physics types' loop copied the region's prims each second; the
  inventory's worn marks the same once a second on that page. Each grows with the objects around: on a busy SL place,
  arrays past 85 KB many times a second, which is what fills and fragments the large object heap and brings gen2
  collections. Now the seat's linkset is found once a second (`WalkMode.SeatLinkset`), the own avatar by its id, the
  collision loop lists only shapes still to come and keeps its list, the scans walk the dictionaries in place, and a
  region the view hasn't drawn isn't followed at all until it is.
- **A change queue without bound**: a region indexed once (drawn in a picture) queued every update it sent until the
  next frame, and on the processor that's the next picture, sometimes an hour; a frame applied at most 6,000 of them.
  The view's ticks now apply them as frames do (`FrameRenderer.Tick`), and a region never drawn lets them go.
- **Left regions kept alive**: the last frame's lists (the avatars' look-at scenes, a body's foot ground, a finished
  face resolve, the probe queue) held the scenes of regions left since, each with its objects, their shapes' pick
  copies and the region's prims, until the next frame. A scene let go now drops what it indexed (`RegionScene.Release`),
  so what still points at it holds a shell.
- **Caches sized for the headset**: mesh bytes held to 64 MB in the view out of sight (the client's 256: her log ended
  at 203 MB); collision shapes left behind let go after three idle minutes, not ten (a train passes a lot of track in
  ten); physics types answered over 20 minutes ago let go (75,000 kept by the end); each region's sky fetched and parsed
  once a minute, not every 10 s.
- The collision model now logs what it holds every five minutes (`collision: ... shapes (N MB)`), so the next long log
  says how big it gets on SL.

Her next long log (0.1.0.811, 2026-11-02, 108 minutes, most of it seated on a train through about 180 regions): the
process 1.1-1.9 GB, the heap 1.2-1.7 GB (a full collection leaving 0.5-0.8 GB in gen2 and 0.6-0.9 GB large, up to 0.7
fragmented), 77 s of collection pauses (about 0.7 s a minute); 118 GB allocated, 25-31 MB/s while riding and 3-5 MB/s
still. The collision model held 43-379 MB. So the footprint came down but the allocation didn't (about 5 MB/s still and
10-30 moving on 718): moving through regions allocates as much as ever, SL's update traffic and what reacts to it (new regions' objects, shapes
built and let go), not reproduced on the perf grid yet. The next lever, not started. Since 2026-11-03 Access logs
what it allocates by type every five minutes in every session (`allocations N MB/s: TYPE n%, ...`, the runtime's own
samples, `AllocProfile.Every`; `SOJOURN_ALLOC_PROFILE=0` turns it off), so a tester's next long ride says what it is.

It said (0.1.0.903, 2026-11-04, 50 minutes on her train, the first profiled ride): 16-32 MB/s riding, 6-9 at rest; byte
arrays 22-32%, float arrays 14-30%, Vector3 arrays 8-17%, the mesher's vertices 5-8%, strings 2-7%. Between pictures on
her PC the view builds nothing, so that's the collision model making shapes for all it passes (2,300-7,800 held, up to
275 MB) with mesh assets fetched for them, not SL's update traffic as guessed above; that attribution is reasoned from
the types, not measured. So riding, shapes are kept ready 64 m around where the vehicle will be in two seconds rather
than the whole draw distance (`LocalCollision.Riding`; a quarter of the area at her 128 m, and rays look at most 60 m
ahead). Her next ride's `allocations` and `collision:` lines say whether it worked.

Measured on the perf grid's eight places (`tools/accesssoak.py`, the view on the processor, LP_NUM_THREADS=8, a
description's four pictures every 5 minutes so it's drawn whole; before = the code just after 0.1.0.737):

| | roaming 40 min, before | after | seated 25 min, before | after |
|---|---|---|---|---|
| allocated while idle between stops (`alloctrace`, 20 s) | 0.9-1.05 MB/s | 0.15-0.35 MB/s | 1.65 MB/s (`Me()` 31%, `Around` 24%, effects 14%) | 0.2 MB/s |
| allocated over the whole run (pictures and arrivals included) | 2.0 MB/s | 2.3 MB/s | 3.2 MB/s | 2.5 MB/s |
| live heap in a gcdump near the end | 197 MB (left regions' scenes 55 MB, shapes 43) | 101 MB (29, 13) | 125 MB | 117 MB |
| managed heap, end (most) | 330 (436) MB | 254 (312) MB | 333 (346) MB | 234 (296) MB |
| private bytes, end (most) | 1299 (1370) MB | 1202 (1301) MB | 1282 (1379) MB | 1145 (1279) MB |
| collection pauses | 35 ms a minute | 27 | 34 | 28 |

Our places are lighter than Bellisseria (~5,000-9,000 prims a region, no scripts moving things), so the absolute
numbers are small; what scales with the objects around is the garbage that's gone. Over a whole roaming run the
allocation rose a little: the route comes back to each place every nine minutes, after its shapes were let go, so they're
built again (a train doesn't come back). Not reproduced here: SL's own update traffic (LibreMetaverse decoding each
update, the world model's reactions), the next thing to look at if a tester's log still shows several MB/s while still.

The view's own share, the open question of starting it only when needed: on the processor, unseen, it is ~700 MB of
committed memory (private bytes 0.82 GB with it, 0.13 GB with `--no-render`, ten minutes of the same route; working set
~0.25-0.3 GB more), most of it the Vulkan allocator's 64 MB blocks and the software driver. Starting it at the first
picture, face list or touch would save that until then, at the cost of the first one's wait (the device, the region read
whole, what's in view loaded, and on a processor the shaders compiled: minutes on the tester's 2400G, by her log) and
of touches landing on a face's surface until it's up. Undecided; her sessions describe from the start. Its idle rate
isn't the lever on the processor: it draws no frames between pictures (`idle_hz` 0 there whatever
`access_view_rate` says); what runs between them is the tick above and, once a session, the warm-up.

#### What holds it, and the big arrays

Her log of 2026-11-14 (0.1.0.1132, three hours riding vehicles across 10-15 regions, ~50,000 prims around, some of it
among many avatars): the process 2.1 GB private at login, 3.1-3.4 GB later; the managed heap up to 2.3 GB committed, a
full collection leaving 0.6-1.0 GB in gen2 and 0.4-1.5 GB in the large object heap, the free space between live
objects up to 1.2 GB. So 1.1-1.7 GB of the process isn't the managed heap (the view's Vulkan memory, 0.6-0.7 GB by the
governor line, then the runtime and native libraries; by subtraction, not measured). The large object heap is where it
grows and stays: after one of her logins 1.4 GB was allocated in 22 s, and a minute in the large object heap stood at
775 MB, about 500 MB of it free space, which it kept for the next hour. Nothing compacts that heap (workstation
collections, mostly background ones, don't), so the free space a burst of big arrays leaves stays committed; her freeze
of 13 s just after a login came with 0.5 GB of her 6.3 GB free. (Claude Opus 5.5, 2026-11-14.)

Measured on the perf grid's places, roaming 40 minutes, the process read exactly (`tools/heapwho.py exact`):
- After full collections the large object heap is 60-75% free space (65-152 MB free of 110-209, 40-92 MB live).
- Gen2 holds 51-57 MB live with ~16,000 prims around, about 3 KB a prim across everything that keeps prims (the world
  model, the view's scenes, the collision index). At her 50,000-66,000 prims that's 150-200 MB: the per-prim holders
  explain a quarter of her gen2 at most (scaled, not measured; SL's prims carry more than ours).
- What an arrival allocates (`alloctrace`, 40 s over a walk, a teleport and its loading): three quarters of it the
  collision model decoding meshes through LibreMetaverse (its vertex lists, every part of each asset inflated, the
  triangle list growing), the byte, Vector3 and vertex arrays her rides allocate most.

Measured over a Second Life cache (4,765 meshes from the user's VR sessions there: SL's content, not her route;
`tools/decodecheck`):
- 28% of the meshes have no hull of their own, so the collision model keeps their drawn triangles: 131 KB each on
  average as a flat list, 147 of the 170 MB in arrays big enough for the large object heap. (A mesh's physics, which
  the collision line counts as 4 KB, decodes to 4 KB on average.)
- Decoding one for the collision model allocated 0.93 MB on average (LibreMetaverse's decode at the highest LOD); the
  renderer's decode of any mesh at its highest LOD 1.4 MB, 61% of it inflating parts it doesn't read (the other LODs,
  the physics).
- Its 324 sounds (7.6 s on average): a sound heard is decoded twice, for the mixer (Session's `SoundBank`) and for its
  loudness and length (Core's `SoundCatalog`, the session's hearing of sounds), 10 MB allocated a sound between them,
  eight times its samples, by type float arrays 75%, NVorbis's Huffman nodes 10%, int arrays 4.5%, byte arrays 3.6%.
  Her log standing still among many avatars with no pictures has the same mix (float arrays 61% of 4 MB/s, the
  Huffman nodes 5%, int and byte arrays 3% each; in proportion to the floats within a few points of the decodes'), and
  NVorbis's nodes are in every allocation line of hers (1-5%): those floats are most likely heard sounds being decoded,
  some 0.3 new sounds a second. That's read from the types alone (no stacks from her PC), against SL's sounds decoded
  here.

Changed, with the same answers (`tools/decodecheck`: bit for bit over those meshes and the perf and local grids', 6,144 in
all, each plain, mirrored, inverted and both; the renderer's field by field at all four LODs; 3,000 random prims; 330
sounds):
- The collision model reads a mesh's triangles itself (`Collision/MeshTriangles.cs`): only the high LOD's block
  inflated, into a pooled buffer, positions only. 89% less allocated for the SL meshes it reads (731 to 83 MB). A skin,
  no high LOD or anything malformed goes to LibreMetaverse's decode as before.
- Its shapes keep their triangles as vertices and indices, 16-bit where they fit (`Collision/DrawnTriangles.cs`): SL
  meshes' 55% smaller (70 to 32 MB), prims' 58%; rays read them about as fast (4.8-8.1 against 4.9-8.6 ms for every
  triangle of them once).
- The renderer decodes a mesh from a copy of the asset holding only the LOD it wants and the skin (`World/MeshParts.cs`;
  the VR client's too): 54% less allocated over the four LODs (19.5 to 9.0 GB for the SL meshes).
- Sounds: the mixer's decode reads into one array (`SoundBank.Decode`), the catalog sums the same samples as it decodes
  (`SoundConvert.VorbisLevels`) instead of keeping them: 40% less allocated a sound (3.3 to 2.0 GB over 330 sounds),
  one sound-sized float array instead of four; what's left is NVorbis's own, about 2.3 MB a decode. The samples and
  the numbers are the same, bit for bit.
- One difference is possible: an asset whose other parts are corrupt or too big, which LibreMetaverse refuses whole
  and these read, the part they need being sound.

The soak before and after (`tools/accesssoak.py`, 40 minutes roaming, the view on the processor, LP_NUM_THREADS=4, a
description every 5 minutes; mean after the first 5 minutes, most in brackets; before = main at 345872a with the new
memory line; "collision decode" has only the first change; "all of it" without the sounds' change, there being no
sounds on the perf grid; one run each):

| | before | collision decode | all of it |
|---|---|---|---|
| private bytes, MB | 1157 (1247) | 1159 (1214) | 1195 (1264) |
| heap committed, MB | 277 (354) | 270 (321) | 307 (352) |
| large object heap after full collections, MB | 141 (209) | 143 (210) | 165 (236) |
|   of it free | 89 (152) | 86 (119) | 114 (156) |
|   of it live | 53 (92) | 56 (91) | 51 (80) |
| gen2 after full collections, MB | 83 (110) | 86 (115) | 92 (129) |
| allocated, MB/s | 2.3 | 1.4 | 1.3 |
| gen2 collections | 34 | 22 | 25 |
| collection pauses, ms a minute | 28 | 26 | 23 |

So on our places the garbage fell by 43% and the collection pauses with it, but what's held didn't come down. The
large object heap's free space there is set by the first minutes' high-water mark (before: 199 MB at minute 6, 141 of
it free; all of it: 236, 156 free) and then falls slowly as regions are let go, and one run of each can't tell a change
of 25 MB in it from how one run differs from the next. Our places' shapes are small (18-22 MB, and their meshes share
few vertices, so indexing saves 18% of them here against 55% for SL's).

At her scale (scaled from her own lines, not measured): her collision model held 248-422 MB in the busiest stretch,
most of it in large arrays if it's like the cache above, and should hold about half that; a login's ~700 meshes asked
for allocated about 1 GB through the renderer's decode, now about half that; a sound heard 10 MB, now 6. Less of that
churn should leave less free space in the large object heap, but that's the reasoning to check, not a measurement. Her
next long log says: the memory line has private bytes and each part's free space after the last full collection, the
collision line splits its megabytes by kind (prims, sculpts, meshes' drawn triangles and physics, and how much is in
large arrays), and the allocation line says for its top types the size half their bytes come in at or above and the
large share.

Open:
- Her float arrays while a ride was recorded (65-79% of 11-19 MB/s, a picture every few seconds from a moving seat):
  on our places a description every 10 s while roaming allocates 6 MB/s, and the new allocation line says what: float
  arrays half of them 256 KB or more (93-97% large: a region's height grid's size), terrain vertices in 2 MB arrays,
  indices in 375 KB ones, mesh vertices, all on the large object heap. By their types and sizes those are the
  terrain's (no stacks: the traces missed them): a picture from a new spot builds the terrain's mesh for that camera (`Terrain.MeshFor`), a region whose patches changed builds its surface and
  one for each of up to eight neighbours afresh (about 1.3 MB of arrays each, `TerrainSurface`, every 1.5 s while
  patches arrive), and a pick that reaches the ground copies the height grid every 2 s (`RegionScene.Ground`). Her ride
  windows have the same types beside the floats (terrain vertices 7%, indices 5%, mesh vertices 3%), so that's most
  likely hers too, with sounds (above) (read from the types and sizes, not stacks). Keeping those arrays (a neighbour's
  surface between rebuilds, the meshes' arrays pooled, the heights by terrain version) is the next lever, not started.
- Not looked at for want of SL here: what many avatars hold (a party's 60), and the view's pick copies of what it has
  drawn (positions, UVs and indices of every shape, kept for touches).

#### Giving the free space back

On a PC short of memory, Access compacts its managed heap at a quiet moment and gives the free space to Windows
(`HeapReturn`, `HeapPages`, `MainForm.Quiet.cs`; Claude Opus 5.5, 2026-12-06). Why: in the tester's log of 2026-12-06
the heap stood at 1.28 GB committed for the hour she mostly sat still after an hour's train rides, gen2 912 MB with
456-544 free and the large object heap 356 with about 230 free, her PC at about 1.25 GB free. Background collections
don't compact, and the runtime's own compacting ones leave the large object heap as it is.

- **When**: every 5 s it looks. Worth it: 400 MB or more free in gen2 and the large object heap, and under 2 GB free on
  the PC. Quiet: no key or mouse anywhere on the PC for 20 s; within a metre of the same spot for 30 s (so no walk, ride,
  teleport or border); no follow, walk, drive, route or recording under way; the assistant not
  working (a description's pictures are its work or a ride recording's); no music playing with under 2 s buffered; the
  window's thread not held in the last 30 s, and no stack of such a hold being read (below). At least 10 minutes apart,
  doubling up to 80 while it gives back under 200 MB or is left for later.
- **What's paged out comes back first**: a collection that meets a paged-out page waits for the disk with every thread,
  thousands of times over if the free space it moves objects into is out. So the heap's pages are looked up first
  (VirtualQuery over the collector's reservation, QueryWorkingSetEx; 20-30 ms for 1.3 GB), and those in the page file
  read back on `HeapReturn`'s own thread while the app runs on, for up to 15 s or until a key. With more than 1 MB still
  out it's left for later, and so it is at once when what's out comes to more than half the free space: then there's
  little RAM to win. Pages out of the working set but still in RAM cost little (1.3 GB of them made 280 ms 484). Memory
  Windows has compressed most likely counts as the page file too; it reads back without the disk.
- **What it costs, measured here** (a bench at her heap's size: 450-500 MB live in gen2, 5.7-9.4 million objects, as
  much again free, the large object heap 350 MB with 200-240 free; other programs using a third to half of the
  processor): every thread held 280-605 ms, committed 1.32-1.35 GB to 0.59-0.64 at once. `GCCollectionMode.Forced` took
  218 ms and gave back only 100 MB of it. At 2.5 times slower a core that's 0.7-1.5 s on her PC. Her own logs say
  about the same: each compaction the runtime does by itself there (ten on 2026-12-06, most while riding) comes with
  0.3-0.65 s of pauses in its 10 s with 185-330 MB live, and 0.9-1.2 s with 480-500 (2026-11-26); two came with 2.4 and
  3.4 s at about 200 MB live, which looks like paging (2026-11-29, 12-03).
- **A PC that's stalling makes it longer, hard faults or not**: in a test here while the whole PC hitched (threads of any
  program waking 50-250 ms late for a minute, other jobs taking its memory), a heap of only 83 MB held every thread 3.0 s
  with 9 hard faults, where 10-17 ms is usual. The window's thread had been held 5 s by then and its stack was being read,
  which alone makes a compaction 2.5-4.5 times as long (the copy of the process: 235 ms became 606-636): hence that rule.
- **It doesn't last through a ride**: in that log gen2's free space was back to about 200 MB one to six minutes after
  two of the runtime's compactions, while she rode. Parked, it should mostly stay given back.
- **The log**: "heap: Windows' page file is on C:, a spinning disk" (or solid-state) once a session. Each time: "heap:
  free space given back at a quiet moment, every thread held N ms ...", with the hard faults meanwhile, the app's, the
  PC's and the heap's memory before and after, and where the heap's pages were. "not given back: ..." when it was left
  for later, and after 10 minutes of being worth it without a quiet moment (then 30, then 90) a line with what was in
  the way. `WindowWatch` doesn't take these holds for the window's: the stack it reads at a second's hold is a copy of the process,
  which would take the memory just given back.
- Nothing is said and there's no setting. `SOJOURN_COMPACT_HEAP=0` turns it off; `=test` does it every quiet minute
  whatever the memory, keys not counted. Voice and world sounds play from native threads, so a hold shouldn't be heard
  (read from the code, not listened to).

Unknown until her next long log: how long it holds her PC, which disk she has, how much of the heap is paged out when
it's worth doing, and whether reading it back (untried here on pages really on disk) is quick enough.

#### The first picture after login

What the tester's logs of 2026-11-01 showed (0.1.0.718 and .737, the view on the processor): the first frame drawn in a
session took 57-189 s, the dearest passes fullbright (74-76 s), alpha (55 s) and the reflection probe (28-41 s), then
~1 s a frame (shadows half of it); the warm-up, 199-244 s; a description asked 20 s after the view came up got no
pictures within its 26 s and answered from the lists ("I can't make out your look just now"), twice; one evening frame
had 21,700 draws, 718 particles and 58 lights in view. It's compiling: lavapipe compiles each shader and each texture's
sampling as it's first drawn and keeps nothing between sessions, and no cache can be added from outside (the pipeline
cache it offers stores nothing; Mesa's own disk cache isn't built on Windows): `docs/access-app.md` > How it fits > On
the processor > compiling, which has what was changed (Claude Opus 5.5).

Measured with `tools/firstpicture.py` (the perf grid's Place One, Access held to four cores and their twins of this
PC's Ryzen 5 9600X, `LP_NUM_THREADS=8`, no assistant; "before" is the code at 0.1.0.737 plus the bench's stand-in for
an assistant being up):

| | before | after |
|---|---|---|
| compiling in the session's first frames (drawn ms of the warm-up and any picture before it) | 7.1-7.6 s | 3.0-3.3 s (1.0-1.6 s at once, 1.7-2.0 s at 20 s) |
| a description of yourself asked 20 s after the view came up (as the tester did), its pictures | 12.9 s | 3.9 s |
| the same asked once the warm-up was done | 2.2 s (warm-up done 32 s after the view came up) | 2.4 s (27 s) |
| a warm picture, 768x432 / 640x960 | 0.19-0.31 / 0.40-0.53 s | 0.09-0.15 / 0.27-0.49 s |

Each change alone (the after's warm-up, compiling in its two steps): with LLVM's optimiser on, 6.8 s (so `nopt` halves
it); with shadows, 4.3 s and 0.1 s more a warm frame. Fewer texture sizes made no difference on our grids, whose
textures come in a few sizes (stretching each to a size of its own, `SOJOURN_TEST_TEXTURE_SIZES=1`, cost little more
either), so its share on Second Life is reasoned, not measured: each new size compiles its sampling once per kind of
sample a shader takes, one at a time under the driver's lock; pictures with and without it look the same to the eye.
A new place's first picture costs a few hundred ms more here.

For the tester's 2400G (Zen 1 at 3.6-3.9 GHz against Zen 5 at 5.4: about 2.5 times slower a core for LLVM, more for
the drawing's wide vector code), going by her first frame being 27 times our Place One's: compiling about 75 s instead
of 189, ~20 s of it in the first frame 2 s after the view is up, the rest in the warm-up from 20 s, which should end
1.5-2 minutes after login rather than 3.5-4; a description asked in that time waits for its pictures, saying so,
rather than answering without them; warm pictures about 0.5 s (no shadows). Not explained by our numbers: her first
frame cost 27 times ours where her processor is about 2.5 times slower, so most of it is her places' content (and
perhaps the processor's other users at login: the assistant's start, decoding hundreds of textures, the screen reader;
the view's threads run below normal priority). Each picture's and warm-up step's log line now says how busy the
processor was meanwhile and this app's share. Her log of 2026-11-02 (0.1.0.811): the first frame 25.4 s (the processor
20% busy meanwhile, this app 10% of it), the warm-up 47.9 s (29%, 22%), done 99 s after login, as predicted; the
processor was mostly idle, so it's the compiling going one thread at a time, not other programs.

#### What the memory is, and paging

Twice her train's script started over at a border while her PC was short of memory (2026-11-29, 1.1 s in the thread pool
as she unpacked a build; 2026-12-03 at Concinna: the pool's longest wait 972 ms with 21 threads busy and 3 items
waiting, the window's thread held 6.3 s with 0.1 s of processor time, her PC at 0.9 GB free of 6.3, the app 1.8 GB
private with 1.1 GB in RAM). Read from her logs (Claude Opus 5.5, 2026-12-04):
- Over that hold nothing points at the app being busy: the PC's processors 4-9% busy, 137 ms of collection pauses in the
  10 s around it (as in any 10 s of that ride: no collection held it), and the app allocated 46 MB in those 10 s against
  its usual 110-150, so the whole app was waiting, not one thread. Of the 69 holds of the window's thread after login in
  her logs from 2026-11-14 to 12-03, 61 came with under 1 GB free, 57 with under a fifth of the hold as its own
  processor time, and all 15 of 2 s or more with almost none; the stacks read in holds land anywhere (a method's first
  call, painting, a file write, the clipboard) and some took 5-21 s to read where 0.1-2 s is usual. That's how threads
  waiting on hard faults look; none of it counts them, so it was likely, not measured. One more way the window's thread
  waits with no time of its own: UI Automation calls that wait on the screen reader (`UiaRaiseAutomationEvent`,
  `UiaDisconnectProvider` in her stacks), which waits if NVDA is paging too. She keeps a LibreOffice sheet of the
  switches open while riding and moves between it and Access (#507).
- Since 2026-12-04 the logs count it (Core's `Paging`, Windows' list of processes read once a second): Access's memory
  line a minute (`docs/access-app.md` > How it fits > Memory, a line a minute: committed and in RAM, split into the
  heap, the view's drawing memory and the rest; hard faults; the assistant's programs; the PC's free memory, commit and
  every program's hard faults), and the hard faults over each hold of the window and each crossing. Hard faults by the
  thousand over a start-over would settle it; few would point elsewhere (the region, a lock).
- Her ride of 2026-12-04 afternoon brought the first such line: at Deltote the pool waited 1.6 s (21 threads, 136 items
  waiting), 419 hard faults in the crossing's 4.7 s, 0.71 GB free and the processor 17% busy, as a description woke the
  view and its loading filled the pool. That loading now has threads of its own (Threads > Loading on threads of its
  own), and the crossing line says what it held.

Measured here (the perf grid's forest, 8,500 prims, the view on the processor with `LP_NUM_THREADS=8`, no assistant; a
VMMap-like read of committed and resident memory by region, VirtualQueryEx and QueryWorkingSetEx):
- Logged in, before any picture: 0.81 GB private, the managed heap 0.11. The view's start was most of it: lavapipe's
  device 50 MB, the renderer's shared resources (bindless tables, geometry arenas, LUTs) 140 MB, and its 64 pipelines
  (51 of them its passes', the rest the overlay's, the probes' and two compute) 464 MB, in the process heap: lavapipe
  keeps each pipeline's shaders (as NIR) in memory of its own, a copy per pipeline, so the five avatar alpha pipelines
  on the whole of `alpha.frag` took 25-38 MB each (161 MB), the alpha family about 205 MB, lighting 9.5, the G-buffer's
  6.
- After two descriptions: 1.19 GB private: the heap's segments 0.41 GB, our device memory in lavapipe's 64 MB blocks
  0.32 (committed whole, in RAM as used), the managed heap 0.23; the DLLs' images 0.44 GB mapped, 0.09 of it in RAM.
- What it touches (its working set emptied, then read): standing, 40 MB of its own in 10 s, 60 in a minute, 73 in three
  (and 20-45 MB of DLLs and mapped sections); roaming (a teleport or a walk over a border every 30 s, no pictures), 79
  MB in a minute and 107 in three, three quarters of it the managed heap. The view's memory none of it: 25 of the heap
  segments' 400 MB, none of the device blocks. A description touches most of it again (376 of 418 MB of the heap
  segments in RAM just after one).

So her 0.8 GB or so of private memory out of RAM is most likely the view's, committed and cold between pictures, which
Windows had paged out; what the app keeps touching while she rides is the managed heap and code. Letting the view go
when unused would take its 0.7-0.8 GB off the commit, not out of RAM, and her next description would wait for the
device, the pipelines and the compiling again (after login her first frame took 18-25 s and the warm-up 38-48 s more).
Not built: what it would buy isn't what stalls her. What a description needs it needs either way, as it's drawn.

Changed: on the processor the renderer makes each pipeline the first time it's bound (`Renderer.Make`, `Real`), not at
start: the driver compiles a pipeline only when it first draws anyway, so one made for a pass this PC never draws was
only held. On the perf grid, after the warm-up and a description of the place and one of herself, 21 of the passes' 51
were made: the driver's heap 0.32 GB against 0.48 with all made up front (0.24 GB in RAM against 0.41 just after the
pictures), the process 1.14 GB private against 1.26; until the first picture 0.46 GB against 0.81. The pictures came out
the same side by side, every pass drawn; the warm-up took 4.3 s against 3.7 (one run each), making its pipelines as it
drew rather than at start, and 30 were never made. Her own sessions will differ (Second Life's mesh avatars and places;
the memory line says how many are made). `SOJOURN_DEFER_PIPELINES=0` makes them up front, for comparing. On a GPU
nothing changed (its driver compiles at creation, so a pipeline made late would be a hitch in the headset).

#### An integrated GPU

(Claude Opus 5.5, 2026-12-12.) A sighted-assisted blind tester's PC, 34 GB and an Intel UHD with the view on it, at a
crowded event region (0.1.0.1468, her log of 2026-12-12 evening):
- **Memory**: "video memory: 16256 MB, this process budgeted 15488 MB": the driver budgets the PC's RAM as a card's, so
  nothing held the view. The app's native memory (the memory line's "the rest") went 0.9 GB at 15:37 to 8 GB by 16:37,
  the governor's line then "vram 6.8 GB in use of 15.1 (textures 4.4, geometry 0.8)".
- **Frames**: 300-400 ms for most of an hour at the idle rate, back to back and faster while the assistant worked; at
  16:37:24 42,710 draws, 63.2 million triangles into shadows against 1.2 million in the picture.
- **Lost devices**: about 25 in her logs of 2026-12-04 to 12-12 ("vkQueueSubmit failed: ErrorDeviceLost", three in ten
  minutes sending the view to the processor twice). Not where frames were heaviest: most came with light ones (22-90 ms,
  0.6 GB) within a second or two of a teleport's arrival, a login, a description's pictures, or the view starting again
  after a loss (lost again within a second of starting, six times), always at a submit after a frame whose own wait had
  returned. That reads as a fault more than a timeout.

What it was (found on the local grid with this PC's RTX 5070, not on an Intel GPU): Khronos' validation layer with its
GPU-assisted checks (`local/vulkan-validation/layer` through the loader: `VK_ADD_LAYER_PATH`, `VK_INSTANCE_LAYERS=
VK_LAYER_KHRONOS_validation`, `VK_KHRONOS_VALIDATION_GPUAV_ENABLE=1`, `VK_KHRONOS_VALIDATION_LOG_FILENAME`), over a
session that lost its GPU (`SOJOURN_OFFSCREEN_LOSE_AFTER`), described the person and teleported three times, reported
draws sampling a texture slot whose image had been destroyed, in both of two runs. `SOJOURN_CHECK_SLOTS=1` (Render's
`Renderer.CheckStale`: every draw's material checked against the slots let go, with where each was given up) named them:
a sliced reflection probe capture's draws, built as the capture began and drawn over its next frames, while a texture's
sharper copy, uploaded in a tick between drawn frames, retired its old slot, which goes back to the table five world
frames on; out of sight the ticks count as frames (`FrameRenderer.Tick`), so the capture's draws outlived the slots they
named. A card reads what was left in that memory; an Intel GPU faults and Windows takes the device. It fits her losses:
captures run whenever a place is new to the view (an arrival, a login, the view started again) or a picture's midday sky
wants probes of its own, just when textures are sharpening most. Fixed: a slice's draws are built again before faces are
drawn from ones over two world frames old (the VR client's slices are unchanged unless a face waits for the GPU's spare
time, which had the same hole). With the view at 0.3 frames a second (`access_view_rate`, many ticks between frames), a
loss, a description and three teleports: 16 draws on freed slots before, none after. And a slot let go now points at the
grey fallback first (`Bindless.FreeTexture`), so a draw anywhere still naming one samples grey, not freed memory. Her
next logs say whether that was all of it.

Changed for an integrated GPU (`docs/access-app.md` > How it fits > On an integrated GPU): textures held to a sixteenth
of the PC's memory beyond the rest (512 MB to 1 GB), none past 1024 a side; no shadows; and on any GPU, frames between
pictures at most a quarter of its time (`FrameRest`). `SOJOURN_TEST_INTEGRATED=1` takes this PC's card for one: the
governor's budget and target came out as the rest plus 2 GB and 1 GB, shadows at 0. Left as it was: the draw distance,
the person's (hers 128 m: 2,435 objects drawn of 24,217), the next lever if her frames stay long without shadows; and
reflection probes (a few percent of a frame on a card). Her next log should say "an integrated GPU" in the video memory
line, textures about 1 GB and "the rest" near 3 GB at a crowded place rather than 8, "0.0M in shadows", how long her
frames run now, and whether the device is still lost.

## Threads

Since 2026-10-27 (the user: no good reason for work to be on the render thread). How the frame is laid out:
`docs/client.md` > How it fits together, `docs/vr.md` > How it fits together.

### A render thread of its own

`Sojourn.Client/FramePipe.cs`: the main thread simulates frame N+1 (input, the rig, panels, picks, xrWaitFrame) while
the render thread records, submits and presents N (in the headset xrBeginFrame/xrEndFrame with the poses N was located
with). The world is handed over in order (a frame owns it until its scene is built), so nothing sees it half-updated;
outside readers check it's their owner's turn and log offenders. `SOJOURN_RENDER_THREAD=0` for comparing,
`SOJOURN_RENDER_STRESS=1` jitters the hand-overs. The render thread runs above normal priority.

### Persistent instances and materials

`Frame/PersistentTable.cs`: world objects drawn in their own region's frame keep their faces' instances and materials
on the GPU, written when first drawn, moved or changed; a frame adds only their draws. `SOJOURN_PERSISTENT=0` for
comparing.

### Parallel draw lists

`World/DrawPlan.cs`, `RegionScene.Parallel.cs`, `Realtime/SceneWorkers.cs`: three scene workers and the render thread
draw each region's lights, runs of 16 m columns and wearers' attachments into segments, appended in order with indices
moved along (the same draws in the same order); probe captures' lists too. Per-build scratch is a context
(`World/DrawCtx.cs`); Avatars' palettes are per draw list. `SOJOURN_SCENE_THREADS=N`.

### Streaming off the render thread

Objects' faces are resolved by two face resolvers (`World/FaceResolver.cs`, nearest first; texture slot changes
write-locked against them) while the old faces are drawn for at most two frames after they were last current (retired
textures live two frames longer to match); region changes are applied in a 1.5 ms batch a frame. Texture and mesh
uploads stay on the render thread under their budgets: the frame's "rest" (uploads, acquiring) measured p99 0.3-0.5 ms,
so a transfer queue wasn't worth its complexity, and GPU-driven culling isn't needed at these numbers either.

Numbers (2026-10-27, perf grid, two Quest-sized eyes on the desktop, render-thread CPU a frame; the GPU was shared, so
frame times aren't comparable; `local/perf/cpu-*`):

| | before | after |
|---|---|---|
| crowd (`forestcrowdfull`, 40 dancing NPCs, all whole), median (p95, p99) | 4.1 / 3.6 (5.6 / 5.2, 6.9 / 6.7) | 3.3 / 2.8 (4.3 / 3.8, 5.4 / 5.1) |
| its scene / objects | 2.9 / 2.5, 1.9 / 1.7 | 2.0 / 1.7, 0.9 / 1.4 |
| forest arriving cold (120 ms, 30 Mbit/s), first minute: p95, p99 / scene p99 | 2.8, 5.3 / 3.0 | 2.0, 3.2 / 1.4 |
| the same once loaded: p95, p99 | 1.9, 2.5 | 1.3, 1.6 |

The main thread's own ~0.5 ms now overlaps the render thread's. Pictures match the old build's (0.7/255 on average,
leaves and water moving). Checked for races with the world-owner checks, stress mode and a fresh review of the
threading (its findings fixed). On SL in the headset at Tempura (2026-10-28) the render thread's CPU was 5-8 ms a frame
(Where the frame goes).

### Loading on threads of its own, not the shared pool

Since 2026-12-04 (Claude Opus 5.5). The view's loading and building went to .NET's shared thread pool (`Task.Run`),
which also runs everything LibreMetaverse hands it (each event-queue message, a crossing's CrossedRegion among them),
the session's network continuations and the agent API. So a crossing could queue behind a picture: on the blind
tester's PC, short of memory, a description woke the view out of sight as her train crossed into Deltote, and the
pool's longest wait was 1.6 s with 21 threads busy and 136 items waiting (0 ms at her other 32 crossings; her train's
script started over; `docs/access.md`, 2026-12-04 afternoon). Raising the pool's floor further (16 since 1304) would
only have shortened that queue.

Now that work waits in queues of its own (Core's `WorkerSet`: a few threads, first in first out, its timers kept with
it; one set a process by name, kept when the view out of sight is made again after a lost GPU):
- **The view's loading** (`RenderWorld.Work`, threads "view 1..N"): twice the renderer's worker threads, 6 in the VR
  client and 4 in Access's view, so decodes and builds each keep the concurrency their gates had; below normal
  priority in both. The VR client's frame threads (main, render, scene workers, frame end) are all above normal, so the
  frame doesn't feel the difference; what loading now gives way to is normal-priority work, the session's own and other
  programs'. On it: `TextureStore`'s scheduler, its streams from the disk cache's read to the decode and the write of
  what's fetched, and whole loads; `GeometryCache`'s mesh queue, the header and physics read from a fetched mesh, and
  every build (prims, flexible prims' rest shapes, sculpts and their polls for the map, meshes and skins, trees and
  grass); `Terrain`'s surfaces and meshes. A network fetch holds no thread while it waits; its answer comes on the pool
  and the method goes straight back (`await set.Yield()`). A lost GPU's old mesh queue now stops (it had run on
  forever, 50 ticks a second).
- **The collision model** (`CollisionWorld.Work`, "collision 1..N", Access's): its decodes' count plus one, for
  `LocalCollision`'s loop, whose pass builds the shapes of every prim new around her (most of them at a crossing);
  normal priority, since walks wait on it.
- Also off the pool: the disk cache's pruning (a thread of its own, below normal), a downloaded mesh's write to the
  disk cache (asynchronous), the assistant's recorder's writer (a thread for the recording: it waited on each frame and
  on ffmpeg's pipe).
- Left on the pool, short or the session's own: a picture's handover once read back (the description's JPEG), flexible
  prims' steps (frame work in the VR client, bounded), materials', animations' and region environments' small decodes
  after their fetches, the LUTs' `Parallel.For` at the renderer's start, the collision model's rays (the walks' own
  queries), snapshots' encodes and panoramas (asked for by the person), uploads' conversions, local bakes, the sound
  catalog's decodes for loudness (a few a minute in her logs), and every LibreMetaverse handler.

The crossing line (`CrossingGuard.TimingsAsync`) now says what each set held over the pool's window ("the view's loading
on 4 threads of its own: at most 4 busy and 120 waiting, the longest wait 900 ms", or idle), and with a pool wait of
100 ms or more how many items the pool got through a second meanwhile (`PoolLag.DoneASecond`): few, its threads held
(blocked, or waiting on the disk); many, a backlog of quick work. A pool wait beside a busy view set is no longer the
view's; one with few items a second is the session's own threads paging.

Measured on the perf grid's forest, Access with the view on the processor and unseen, a cold cache, a description
asked and a walk over the border a second later, then the same back (a staged script, one run each; `dotnet-counters`):
the pool ran 179 items a second over those 40 s (at most 536) with the sets, 500 (at most 1305) with
`SOJOURN_OWN_THREADS=0`, so about two thirds of the pool's work then was the view's and the collision model's. The
crossings' pool waits were 0 ms either way here (no paging, twelve threads); the description took about the same (10.1
and 10.3 s, 8.8 on the pool, its pictures no later by the log's whole seconds). With each of the sets' items held
(`SOJOURN_TEST_SLOW_WORK_MS`, standing in for threads waiting on the disk) the pool still never waited here: at 300 ms
and the work on the pool, 37 of the pool's threads were the view's at the crossing and the pool grew to keep up (new
threads come quickly on a PC that isn't paging); on its own threads the view had 4 busy and 18 waiting, the longest
868 ms, and the pool 0 ms, the description 24 s against 26. So this PC can't show the wait itself; it shows where the
view's backlog sits now. The VR client arriving cold in the forest (`perfrun.py --cold`, desktop size, one run each):
everything loaded 12.4 s after login against 12.1 on the pool, the first 10 s' frames 16.6 ms median and 25.3 at the
99th percentile against 25.6, the render thread's CPU 5.3 ms at the 95th against 4.8, the same afterwards. The forest's
80 textures are light; at a busy Second Life place a loading backlog now waits for six threads rather than the pool's
sixteen or more, unmeasured.

For comparing: `SOJOURN_OWN_THREADS=0` sends both sets' work to the shared pool as before (the crossing line then says
what they had there); `SOJOURN_TEST_SLOW_WORK_MS=N` holds each item of theirs N ms before it runs.

### The pool's threads when work waits

Since 2026-12-10 (Claude Opus 5.5). One crossing of 118 on the blind tester's ride that day had the pool waiting 1012 ms
(22 threads, 57 items waiting, 217 run a second, no hard faults) as her train's script started over, and nothing said
what held the threads. Now work still waiting in the pool after half a second (`PoolLag.Stalled`) has Access read every
thread from a snapshot of the process (`PoolWatch`, on the snapshot code it shares with the window watch,
`ThreadStacks`: one read at a time, none without room for the copy), at most once every two minutes and 15 times a
session (and besides those, stalls during crossings: below), and log one `pool:` line, once the work has run ("it ran
1012 ms after it was queued" at its end). A staged stall (`SOJOURN_TEST_HOLD_POOL=8,100,1500`: 8 s after start, 100 items more
than the pool has threads, the first holding a lock 1.5 s and the rest waiting for it):

```
pool: work waited 548 ms so far (44 threads, 79 items waiting as it was queued); 0 items run a second since; collections
paused every thread 0 ms of it; from a second before, this app 9,066 page faults (118 hard), in RAM 0.27 -> 0.28 GB, over
2.5 s; the pool's threads read 550 ms in (in 128 ms; the processors 9% busy by its count): 44 workers, 0 idle, 44 busy:
43 in Monitor.Enter_Slowpath < Monitor.Enter < PoolWatch.PassTheGate < PoolWatch+<>.<Stage>b__2 (waiting UserRequest);
1 in Thread.SleepInternal < Thread.Sleep < PoolWatch.HoldTheGate < PoolWatch+<>.<Stage>b__1 (waiting DelayExecution);
locks waited for: a PoolWatch+TestGate (43 waiting) held by a pool worker in Thread.SleepInternal < Thread.Sleep <
PoolWatch.HoldTheGate < PoolWatch+<>.<Stage>b__1
```

Reading it:
- Busy workers are grouped by stack, innermost first: the runtime's innermost frames (what the thread is in: a lock, a
  wait, a read), then ours and LibreMetaverse's; the pool's dispatch and async plumbing are left out. Idle workers are
  only counted. Many threads in one place is that place holding them; each in a place of its own points away from our
  code.
- In brackets, what Windows' scheduler had those threads doing as they were read: `running`; `ready` (wanting a
  processor: starved by other work, ours or other programs'); or `waiting` with the kernel's reason: `UserRequest` (a
  handle: a contended `lock`, an event, a task waited on), `DelayExecution` (asleep), `WrQueue` (a completion port: an
  idle pool thread's), `PageIn`/`WrPageIn` (a page read back from disk), `WrPushLock`, `WrResource` or
  `WrGuardedMutex` (a lock inside the kernel, the memory manager's among them), `WrAlertByThreadId` (a slim
  reader/writer lock or WaitOnAddress, the runtime's own locks among them).
- `locks waited for`: monitors (`lock`) with threads waiting, and the stack of the thread holding each, wherever it runs.
- Around it: few items run a second means the threads were held, many a backlog of quick work; the collections'
  pauses taking most of the wait is the runtime (its threads aren't read then); a working set falling by hundreds of MB
  with many page faults but few hard ones is Windows trimming the app, whose pages then fault back from memory; the
  pool's own count of the processors' load is what it goes by in deciding whether to add threads.

Her crossing into Nessus fits a trim, unproven: in the 10 s around it the app's working set fell 394 MB while its
private bytes fell 93 MB (the render line's memory), the minute's memory line had the app's RAM 1.76 -> 1.25 GB and the
PC's free memory 0.70 -> 1.26 GB, and it's the only such fall in that log; the other big falls came with the private
bytes falling as far (memory given back). Trimming takes the process's working-set lock, which a page fault needs too,
so a big trim may hold threads that fault meanwhile; whether that's what held these, the line will say next time.

A snapshot shares the process's pages with its copy, so the private part of the working set reads low afterwards until
the pages are written again (0.16 GB to 0.03 here): the line gives the whole working set, read before its snapshot, and
a memory line just after any stack read (the window's too) understates "its own". The runtime's reader loaded for a
read also shows as a hundred or so hard faults just after.

Without room for the snapshot, as on the blind tester's PC every time (her 15 stalls of 2026-12-12, 0.52-0.56 s, 14 with
0 items run a second, all refused as "a copy of the app (2.0 GB) would take most of the 2.5 GB Windows has left to give"
or its like), the line
says what Windows' scheduler had the pool's workers doing instead (since 2026-12-12, `PoolWatch.Scheduled`): the
workers found by the name .NET gives them (".NET TP Worker"), idle ones (waiting WrQueue, on the pool's completion port)
counted and busy ones tallied as above, from the read taken before the snapshot was refused; then from a second read
200 ms on, the busy ones' processor time between them with the kernel's part, how often they were switched to and how
many were still as they were, the rest of the app's processor time, the PC's processors, and whether the work had run;
and the app's other threads at work at the first read (running, ready, or in a wait of the kernel's own rather than on
a handle, a sleep, a completion port, a slim lock or a message), by name. Two reads of the PC's list of threads (about a
millisecond each, into Paging's buffer) and a name a thread: nothing like the copy's memory. Staged
(`SOJOURN_TEST_HOLD_POOL=5,100,1500` with `SOJOURN_TEST_NO_SNAPSHOT=1`, which refuses every snapshot, the window
watch's too), the end of the line:

```
their stacks not read (no copy of the app made, for a test (SOJOURN_TEST_NO_SNAPSHOT)); as Windows' scheduler had them
580 ms in: 12 pool workers, 0 idle, 12 busy (waiting UserRequest 11, waiting DelayExecution 1); over the next 208 ms the
busy ones ran 0 ms between them (0 in the kernel), were switched to 0 times, 12 of 12 as they were, the app's other
threads ran 0 ms (0 in the kernel), the PC's processors 1% busy, the work still waiting then, 789 ms
```

Workers held on a lock of ours read like that: waiting UserRequest (a monitor, an event, a task waited on) or
WrAlertByThreadId, running nothing, not switched to. In the kernel: waiting PageIn or WrPageIn, WrPushLock, WrResource,
WrGuardedMutex or Executive, or running on the kernel's time. Starved of a processor: ready, the PC's processors busy.
Processor time is counted at the clock's ticks (15.6 ms), so a few milliseconds between them is noise.

A stall during a crossing is read whatever the two minutes say (since 2026-12-12, `PoolWatch.Run`), as those are what
the readout is for: a crossing whose CrossedRegion reached us from 5 s before the stalled work was queued to a second
after it ran, one line a crossing and 30 a session, the line saying so: ", during the crossing into Nessus (its
CrossedRegion reached us 450 ms after this work was queued)". Nothing marks a crossing before its CrossedRegion has been
through the pool, so a stall holding one is raised before the crossing is known: a stall the two minutes don't allow is
read anyway (no sooner than 2 s after the last read began), held until its work has run and a second more, and its line
kept only if a crossing turned out to be in that window (`CrossingGuard.HeardBetween`, the last few crossings as they
reached us). Such a read copies the app only for a crossing already under way as it reads; one not yet known gets
Windows' scheduler's view alone, as without room. Staged on the local grid (the scripted test's step for a seat's
script starting over at a border, with `SOJOURN_TEST_HOLD_POOL=25,100,2500,3`, the pool held 2.5 s of every 3, and
`SOJOURN_TEST_NO_SNAPSHOT=1`): the first stall had the ordinary read, the kart crossed into Atelier East during the next,
and that one's line began "work waited 546 ms so far (33 threads, 100 items waiting as it was queued), during the
crossing into Atelier East (its CrossedRegion reached us 1326 ms after this work was queued)" and ended "it ran 2483 ms
after it was queued"; the stalls after it, in the same crossing or none, weren't logged.

## Busy places: the CPU

The first main-grid sessions (2026-10-25) were CPU-bound: the render thread's scene phase took 12-58 ms and probe
planning 4-14, growing with the objects in range and with assets still loading, and the render thread allocated
~400 MB/s. What's there now because of it:
- **An object index** (`RegionScene.Index.cs`): placements follow the region's change reports (`RegionSource.Changes`),
  objects sit in 16 m columns culled whole (draw distance, frustum, which shadow maps reach them), lights and
  attachments are lists of their own, and probe scans and particle tracking follow the same reports; a few objects a
  frame are rechecked as a safety net. Before, sync, attachment indexing, shadow extents, projectors, the draw list,
  probe scans and particle tracking each walked every object every frame. Moving prims are placed every frame only
  while they move (`docs/vr.md` > The rig > Moving things).
- **Face caches that hold waiting faces**, valid until a texture changes state or a material arrives; materials tell
  "on its way" from "failed" (retried after 30 s). Worn objects cache too, keyed by the wearer's bakes, and
  `Avatars.WornState` runs when what's worn changes rather than every frame.
- **The scene budget** (`Realtime/SceneBudget.cs`, `Budget` on the renderer): twice a second the scene phase's mean
  decides; over 5 ms, objects under a few pixels of radius on screen stop casting shadows (2.5x the draw threshold),
  then stop being drawn, a step at a time (0.6 to 6 px); under three quarters of the budget for 2 s it steps back. Worn
  meshes go by their wearer's size, their shadows first (at 4x). A band stops objects at the threshold popping
  (`docs/rendering.md` > The scene budget's band). The view line says when it's stepped in. Its avatars side is left
  to the governor's impostor trim (2026-10-29: a second trigger would make more avatars impostors than the user agreed to).
- **Time budgets for resolving and uploads** (the governor's table), with an out-of-date object drawn as it was for up
  to two frames and new objects over 16 m away waiting a frame, so near ones resolve first.
- **Probe captures**: pooled draw lists, rebuilt at a capture's start and halfway rather than every frame, and before
  faces are drawn from lists over two world frames old (they name texture slots, which retirement frees five frames on:
  Sojourn Access on a small PC > An integrated GPU); objects under
  a pixel of a 256-pixel face left out; one capture at a time, two of its twelve face renders a frame (a whole capture
  had added ~1-4 ms to one frame).
- **Terrain** surfaces (10-17 ms) and patch meshes (8-28 ms) build off the render thread, on the view's loading threads
  (Threads > Loading on threads of its own), the last one drawn meanwhile (`World/Terrain.cs`): they had dropped frames
  while walking.
- **Particles** carry on from the last frame; bouncing and homing ones were integrated from birth every frame
  (`render_scenes.py particles`: 7.4-10.6 -> 1.1-2.1 ms a frame, 2026-10-26).
- **Decoding** by OpenJPEG (native, `tools/openjpeg.py`): 1.7x faster than CoreJ2K on full decodes, a tenth of the
  garbage. Downloads stream by byte range, largest on screen first (`docs/client.md` > Assets).
- Smaller: the draws' sort by geometry arena is a counting pass; the region's simulator (a lock shared with the network
  threads) and the LOD radius aren't looked up per object per frame.

The forest arriving cold with 120 ms latency at 30 Mbit/s (2026-10-25, two Quest-sized eyes on the desktop): frames over
10 ms of CPU 1032-1043 -> 57, CPU p95 10-19 -> 6.7-7.2 ms, 120-127 GB allocated -> 7.8 GB in 150 s, GC pauses 2.0 -> 0.7 s;
everything loaded at the same time (~105-120 s: the network decides). Profiled on the forest, objects cost ~0.3 us
each against ~1.2 in Mirromere (2026-10-26), so the synthetic scene doesn't show what makes SL's objects dear (faces per
object, PBR overrides?); `tools/cputrace.py` in a busy main-grid place would.

### Garbage

A session on 2026-10-26 had a quarter of its late frames with every phase inflated together, which is what collections
look like: the process allocated ~500 MB/s. The cause was **worn meshes' joint palettes**: every rigged mesh got a
fresh `Matrix4x4[]` each frame, and many SL creators' skins list ~110 joints whatever the mesh uses (~7 KB and 110
matrix products a worn mesh a frame; an SL avatar wears 100+). Now a palette is per avatar and skin content
(`SkinShare`: joint map and inverse binds, shared by a body's pieces, its clothes and every LOD), written straight into
the draw list; the view line says `worn meshes N a frame, M palettes, K shapes built`. `tools/crowd.py build
--full-skins` makes SL-like skins (scene `forestcrowdfull`); our first crowd listed only the joints used and never
showed it. Measured 2026-10-27 (40 dancing NPCs in full skins, all whole, two Quest-sized eyes, the machine idle):

| | before | after |
|---|---|---|
| allocated | 448 MB/s (Matrix4x4[] 78%) | 15 MB/s |
| gen0 collections, GC pause | ~23/s, ~14 ms a second | 0.9/s, 0.4 ms a second |
| CPU a frame, median (p95) | 4.8 (5.6) ms | 3.5 (4.2) ms |
| worn meshes, palettes a frame | 520, 520 | 520, 40 |

Also off the render thread's garbage since: a `FaceGeometry` per rigged face per frame, the animator's per-joint arrays,
the probe list's grid, the overlay's vertex list, ray candidates' copies, the fixed sky's LLSD parsed every frame;
texture decodes take their buffers from the shared array pool. Body shapes rebuild for morph-only changes (an
expression fading in) at most 10 times a second an avatar and once a frame overall. Geometry builds make faces' boxes
and pick copies on their own threads. The collector runs in SustainedLowLatency.

## The GPU in busy places

Measured in the headset on 2026-10-27 (GPU ms a frame, then the costliest passes, ms an eye unless "a frame"; full Link
size, shadow cap 1536; before light tiles, the alpha paths and simpler see-through lighting):

| place | GPU | lights / projectors in view | costliest |
|---|---|---|---|
| Mirromere | 22.2 | 100-160 / 35-64 | alpha 2.2, projectors 1.4, probes 1.4 a frame, shadows 1.3 a frame, local lights 1.1, ssao blur 1.0 |
| Calas Galadhon | 22.6 | ~117 / ~52 | projectors 2.1, alpha 1.7, local lights 1.7, shadows 1.2 a frame, probes 0.9 a frame |
| Envision (club) | 23.4 | ~116 / ~55 | projectors 3.3, local lights 1.8, shadows 1.2 a frame, gbuffer 1.0 |
| calm regions | 8.4-9.0 | 10-30 / 0 | ssao blur 0.8-0.9, sunlight 0.6 |

On 2026-10-28 at Mirromere, with the user's heavier settings (full size, shadows 3072), alpha took 4-12 ms and water
3-13 ms a frame, rising together: the water pass included the pool of blended faces drawn before it.

What was done, with what each measured (details in `docs/rendering.md`, by section):
- **Light tiles** (2026-10-27, > Light tiles): local lights and projectors loop over their 16x16 tile's lights, and
  leave tiles none of theirs reaches. `render_scenes.py club` (100 point lights, 48 projectors): local lights 3.99 ->
  2.54 ms an eye, projectors 3.66 -> 0.64, tiles 0.35; frame 24 -> 15 ms. A club is the hard case; spread-out places
  gain more. Folding them into the sun and ambient pass was slower where rooms are full of light.
- **Blended faces** (> The alpha shader, > See-through surfaces, > Small, invisible savings): the sun shadow only for
  fragments that show, the viewer's discards on every path (12 flowered panes: 1.72 -> 1.30 ms an eye); `alpha.frag`
  compiled per material path (flower field 7.5 -> 5.6 ms a frame); **simpler lighting** for blended faces, on by default
  since the user chose it (2026-10-27, Luane's World: no difference they could see; the blended pass 11-17 -> 4.4-5 ms,
  the GPU frame ~29-38 -> ~21-23; in the test scenes -70% of the pass). The layer cap (`alpha_layers`) saved nothing in
  the tested scenes and costs its counting pass, so it's off.
- **The pre-water pool** (2026-10-29, > Blended or masked): drawn per material path, judged by each face's own box rather
  than its object's sphere, and lit as `simple_see_through` says. `render_scenes.py shore` (a bank of blended grass
  sloping into the sea; views in `tools/shore-views.txt`; two eyes 2448x2672, shadows 3072), GPU ms a frame for the bank,
  low, above and under views: the water pass 3.9 / 8.6 / 4.2 / 8.9 -> about 1.3 / 2.6 / 1.8 / 2.3, the frame 17.0 / 20.0 /
  17.0 / 24.1 -> 15.2 / 16.0 / 15.3 / 19.7 before the lighting change. Pictures identical above water.
- **Probe captures' sun shadow** drawn once a capture pass and copied back on its later frames (2026-10-29): captures
  0.55-0.61 -> 0.30-0.46 ms a frame while the forest fills in. Captures also take only the GPU's spare time (the
  governor).
- **Shadows**: the cap (the user's 3072); casters that cut nothing drawn depth alone; the far cascades kept from the frame
  before while the view holds still (-0.45-0.78 ms at 3072); a coarse far cascade so shadows don't end in a ring
  (~0.02 ms a frame); the governor's trim under lag.
- **The lenses' hidden area** not shaded (-0.3 to -1.2 ms a frame with a test lens hiding 19%).
- **Foveated rendering** took a third off the fullscreen passes (flower field 11.1 -> 8.0 ms) and was removed: too
  visible at the edges of view (the user's call, 2026-10-27). Not to be offered again in that form.
- **Detail levels** in the headset follow the viewer's default camera angle rather than the lenses' (`docs/rendering.md`
  > The headset's near plane and detail levels), which puts more triangles in view in busy places: deliberate.

What's left: Mirromere at the 2026-10-29 build is estimated, not measured (the water pass at a third to a half; still
over 11.1 ms: the post-water alpha, shadows and the lighting chain remain; a check is on the board). The real places
cost 3-4 times our rebuilds of them at the same size (flower field 4.5 ms at x0.6 against 11-18 ms in Mirromere and the
café, 2026-10-26), and which part (more blended layers, lights, mesh triangles in four cascades, probes) isn't known;
the `content:` line next to the pacing line in those places would say. The remaining levers change the look and are
the person's: resolution auto, Link at 72 Hz, the half-size light map (`half_ssao`, -1.3 to -1.6 ms; the user kept full
size as the default, 2026-10-28).

Not looked into: half rate with the GPU to spare. In a garden near Mirromere (2026-10-31) the display stepped at half
rate in 20-97% of frames while the GPU passes summed to ~7-10 ms and the GPU sat idle 2.4-7.6 ms between frames, so
something other than the GPU's work held those frames; the overlap's hand-over (`docs/vr.md` > Overlap; the pacing
line's `idle between frames`) is the first place to look.

## A long session's loading

A 67-minute session with 13 teleports (2026-10-27) loaded places more and more slowly: meshes didn't keep up (all 8
fetches busy for the last 20 minutes with thousands waiting). What's there now (`docs/client.md` > Assets):
- Meshes have connections and a queue of their own; LibreMetaverse's single FIFO of 8, never cancelled, had every legacy
  bump-mapped face's diffuse texture, bakes and sounds ahead of them, including places left behind. Bump maps are on the
  texture scheduler.
- Mesh bytes are held only up to 256 MB, and wants nobody asked about for a minute are dropped.
- LibreMetaverse's cache holds 4 GB (it was 1 GB: after an hour only the last ~10 minutes were on disk).
- The texture scheduler and eviction no longer copy the whole texture dictionary (35k entries) 50 times a second.

The reproduction (`places`, `tools/teleports.py`, 13 teleports at 70 s a stop, cold cache, 120 ms and 30 Mbit/s): seconds
until pending was under 20 on each first visit went from 52-70+ and rising place by place to 32-36 and level. The
local grid's single OpenSim serves ~0.2-1.7 MB/s, so it says more about order and queueing than about SL's speed.

## Crowds

`World/Avatars.Crowd.cs`, `Frame/Renderer.Impostors.cs`, `Frame/ImpostorAtlas.cs`, `Shaders/impostor.*`. Since
2026-10-26.
- **Who's drawn how**: the nearest `full_avatars` (16, the viewer's High-Ultra) whole, and anyone within 2.5 m; the
  rest impostors; out of view beyond the count, nothing (impostors cast no shadow). Over `avatar_complexity` (350,000)
  or 1000 m² of attachments, a jelly doll (the system body in the viewer's colours, no attachments, no worn particles);
  "never" a grey one. The person's own avatar is never limited. Beyond the governor's distance trim, impostors whatever
  the count. `SojournAvatars list|render|inspect`, settings menu > view. On first sight an avatar is a cloud
  ("loading") until the attachments its appearance lists are in (`docs/rendering.md` > Avatars' faces against the viewer).
- **Complexity** is the viewer's ARC (getRenderCost, texture costs, 200 a bake), with meshes judged from their headers
  (`GeometryCache.MeshCost` fetches a mesh's data without building it). Until every worn mesh's header is known an
  avatar is a cloud ("checking"), so a crasher attachment is never decoded or drawn once over the limit. A checked
  avatar's mesh fetches count 4x its screen area. Your own is judged too (shown, never limited).
- **Worn rigged meshes** take the wearer's LOD (calcLOD: the avatar's distance and animated extents) as soon as the mesh
  header says rigged.
- **Impostors**: a capture draws the avatar once, with the G-buffer pipelines, into a tile of an atlas in the G-buffer's
  formats (16 tiles 256x512, 32 of 128x256, 128 of 64x128; 117 MB, made on first use), from an orthographic box along the
  line from the camera whose view is a translation only (world normals). In the scene its box is drawn back faces only
  and `impostor.frag` marches each eye's ray through the tile's depth to the surface, writing that texel's G-buffer and
  depth: each eye sees the surfaces at their own depth (no card), and lights, shadows received and SSAO treat it as
  geometry. Up to 4 captures a frame by staleness (fewer under lag: the governor's table): 4-30 times a second by size on
  screen, at once past 2 degrees of view change or 15% of distance. Between captures only the root moves.
- **The test crowd**: `tools/crowd.py` (scene `crowd`): OpenSim NPCs in three outfits of our own rigged mesh (~230k
  triangles at high LOD, ~90 prims each with jewellery, bakes-on-mesh skin, blended hair; ARC 400-470k, so jelly dolls at
  the default limit), dancing; `--say "spawn 40 7 1.5"` etc. through `tools/perfrun.py`.
- **Numbers** (2026-10-26, two Quest-sized eyes on the desktop, complexity limit off): 80 avatars all whole: CPU median
  10 ms (p95 14), scene 7, GPU 14.6 ms (alpha 2.3, shadows 2.3, skinning 1.45); with 16 whole and the rest impostors: CPU
  median 4.9-5.6 (p95 7.6-9.2), scene 3.6-4.0. The GPU after wasn't measured cleanly (another session filled the VRAM).
  A real SL crowd with impostors hasn't been measured.

## Toward ~11 ms for two eyes (90 Hz)

The plan from 2026-10-21, when the dense scene took 14 ms at full Link size and real SL places were known to be heavier.
Where each item stands (2026-10-31):

1. **Hitches on arrival and while moving: done.** The scene budget, resolve and upload time budgets, pooled capture
   lists, sliced probe captures, terrain off the thread, loading in the GPU's spare time, and the threads (Busy places:
   the CPU; Threads).
2. **Fold the lighting chain: done as far as it pays.** Light tiles for local lights and projectors (with early outs:
   -0.4 to -0.6 ms a frame in most views). One pass for everything was slower on this card (club 8.6 -> 10.7 ms).
   Half-resolution SSAO is built as `half_ssao`, off: the user could hardly tell but kept full size as the default
   (2026-10-28).
3. **Shadows under 1 ms: partly.** Done: the cap, depth-only casters, far cascades kept while still, the coarse far
   cascade, the governor's trim. Built as options and left off by the user's verdict (2026-10-28): far cascades fitted
   larger so they hold while moving (`far_shadow_margin`; 0.1 took a moving view's shadows 2.17 -> 1.72 ms), small casters
   left out (`min_caster_texels`, nothing gained in the forest). Not built: lower-detail casters (a coarser caster
   shadows its own finer surface wrongly, and needs a second detail level of each mesh). Open: what shadows cost in SL's
   busy places, with far casters by the million.
4. **Multiview: done, saves nothing.** The G-buffer drawn to both eyes at once was 2-3 times slower on the RTX 5070, so
   only the forward and alpha passes are multiview (`docs/rendering.md` > Two eyes).

   4b. **The lenses' hidden area: done**; Meta's real mesh in the headset hasn't been looked at (the console logs each
   eye's triangles when they arrive; the XR Simulator doesn't offer it).

   4c. **See-through surfaces: done** (per path, simpler lighting on by default, the pre-water pool; the layer cap off).
5. **Fixed foveated rendering: removed** (the user, 2026-10-27: too visible at the edges of view).
6. **Avatars: done** (Crowds). Open: measuring a real SL crowd.
7. **CPU at SL scale: done** (the index, persistent instances and materials, parallel draw lists, particles);
   GPU-driven culling not needed at these numbers. Open: `tools/cputrace.py` in a busy main-grid place, since our forest
   doesn't show what makes SL's objects dear.
8. **Small ones**: the G-buffer's clears are gone; precise barriers are behind `SOJOURN_PRECISE_BARRIERS=1`, off (not
   measurable under the shared GPU's load); narrow G-buffer normals built as `narrow_gbuffer`, off (-0.02 to -0.05 ms;
   a narrow emissive target banded the sky).

What would still buy frames at busy places is in The GPU in busy places > What's left.
