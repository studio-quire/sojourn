# Inventory and the avatar's own (SojournInventory, SojournAo)

Written by Claude Opus 5.5, 2026-10-29 (batch B7 of `docs/viewer-gaps.md` > Closing the rest). Agent-facing.
Thumbnails (an item's picture seen, and set), favourites, protected folders, a client-side AO from an inventory folder
in Firestorm's format, and Firestorm's pose stand. Each as the viewers do it (their source read for each, named
below), ops on `SojournInventory` and `SojournAo` (`client_api`, `api_help`), the AO's switches also on
`SojournSettings` (section you). What deletes waits for the person's press.

Code: `Core/Agents/InventoryMeta.cs` (thumbnails, favourites), `InventoryOps.cs` (protected folders, `Locked`,
`Refusal`), `AoEngine.cs` (the overrider, pure logic), `AoFolders.cs` (the folder format, ZHAO-II notecards),
`AoDriver.cs` (the AO's session half), `PoseStand.cs`, `AccountStore.cs` (`inventory.json` per account),
`AgentSession.Inventory.cs`; `Leap/Apis/SojournInventory.cs`, `SojournAo.cs`; the client half
`Client/Inventory/InventoryWiring.cs` (the APIs registered, confirmations, the refusal before asking, OpenJPEG for
pictures, the settings). Hunks in shared files: `SelfAnimations.cs` (the AO hooked to the region's list, "my AO" in
`animations`, a stop that keeps permissions), `AgentSession.Events.cs` (one line: the relay's owner-say taken out of
chat), `Confirmations.cs` (`Refusals`, a list beside `Cases`), `Program.cs` (one line).

## Loading (AgentInventory)

At login the person's inventory is fetched in the background (`Loading`, which the outfit, the AO and gestures wait
for), then the Library, as the viewer's background fetch does. `LoadSubtreeAsync` fetches every folder under a root
over FetchInventoryDescendents2 / FetchLibDescendents2, 10 folders a request and 4 requests at once, a folder that
doesn't answer retried once; one walk per root at a time, shared by callers, running on when a caller stops waiting.
`CollectAsync` (LLInventory `collectDescendantsIf`) walks the store after it and says `partial` when folders didn't
answer; `SojournEnvironment mine` waits at most 5 s and says `partial` while the Library is still arriving. The
batching matters: the Library is ~490 folders and ~2,100 items on SL, and fetched a folder at a time it took far longer
than the API's 15 s.

`ReloadAsync` (Sojourn Access's F5, Radegast's Reload Inventory) walks the person's own folders again the same way, but
reads each reply itself (`FetchExactAsync`, Claude Opus 5.5, 2026-11-08): LibreMetaverse 3.2.0's fetch
(`RequestFolderContentsAsync`) only adds and updates, never touches a folder whose reply says it's empty, and leaves a
folder it already knows under its old parent, so something deleted or moved in another viewer, or by the grid, stayed
where it had been until the next login. Here each reply is taken as all its folder holds: its folders and items go into
the store where the reply puts them (a known folder moved if its parent changed), and what the store had in the folder
before asking that the reply left out is noted; at the end of the walk each noted thing still under that folder is
removed (one a later reply put elsewhere has moved, not gone). Things that arrived while asking aren't judged, and a reply
listing fewer than its own `descendents` count leaves its folder as it was (logged). The log line "inventory read again:
N folders, M things the grid no longer had dropped" says what it did. Checked on the local grid by deleting a card and
moving a folder in its inventory database behind the app (`docs/access-testing.md`, the housekeeping step); Second Life's
replies are the same cap and shape, not run there yet.

Every folder's list of what's in it is made as the folder comes into the store (`MakeChildList`, Claude Opus 5.5,
2026-12-12). LibreMetaverse 3.5.0 makes that list on first use without a lock (`InventoryNode.Nodes`) and handles each
UpdateCreateInventoryItem, BulkUpdateInventory and event-queue message on a thread of its own, so two things arriving at
once into a folder nothing had listed yet could each make one. The thing put in the list that was dropped stayed in the
store by id (so `copyAllFromContents` counted it) but out of its folder's listing, the tree and every walk for the rest
of the session, and no fetch or F5 put it back: the store takes it for one already where it belongs. Seen as Unbox's new
folder holding one of its crate's two notecards, a different one each time, the app having said "2 of 2" (the inventory
step, 3 of the 8 runs kept from 11-27 to 12-11). Without the fix, a log line at the end of `copyAllFromContents` caught
it in the app (one unbox of ten, 2026-12-12): the copy in the store with the new folder as its parent, not in the
folder's listing, before anything had fetched the folder. A scratch program on LibreMetaverse 3.5.0 alone, CreateFolder
then two UpdateCreateInventoryItem packets raised through its own dispatch, lost one in 75 of 3000 and none with
`MakeChildList` subscribed; the inventory step passed 10 runs of 10 with it. Nothing in it is OpenSim's: Second Life
answers each item's MoveTaskInventory with a message of its own too, as far as we know, and LibreMetaverse handles UDP
and event-queue messages alike on threads of their own, so it can happen there; replies spaced by the internet probably
make it rarer than on the local grid, where both land within the same moment. The login's folders get their lists from
the load's walk, which lists each. Not covered: a folder the store only knows as the parent of something that arrived
first (LibreMetaverse makes a stand-in for it).

On Second Life the outfit's objects are attached once it has loaded (`Look.RezOutfitAttachmentsAsync`): only those the
avatar doesn't wear, as the current region has it, and only once that region has been current 10 s. Right after a
teleport the avatar arrives before its attachments, and a worn object attached again drops off and comes back; before
the wait, a teleport home in the first minute or so after logging in (while a big inventory loads) could do that (a
blind tester's skirt dropped off and came back on a teleport home, 2026-10-31: the only way of ours we found).
Nothing of ours touches attachments on a teleport or crossing otherwise: LibreMetaverse 3.2.0's own outfit resend
after each region change (RezMultipleAttachmentsFromInv with FirstDetachAll) is off with its `SendAppearance`.

## Thumbnails and favourites (InventoryMeta)

The official viewer's 2023-2025 inventory keeps both on the inventory service beside each item and folder:
`"thumbnail": {"asset_id"}` and `"favorite": {"toggled"}` (`llinventory.cpp`; the old fetch caps carry them under
`"metadata"`). LibreMetaverse 3.2.0 parses neither, so they're read from AIS3's own answers (`GET
category/<id>/children?depth=50`, `item/<id>`, `category/<id>`) into a cache, and changed by AIS PATCH as the
viewer's `update_inventory_item`/`update_inventory_category` do.
- `meta {id}`: thumbnail id and favourite flag.
- `picture {id, size=256}`: what an item looks like, as the viewer's gallery shows it: its thumbnail, else a texture's
  (or snapshot's) own image; a PNG (base64) decoded by the renderer's OpenJPEG. The assistant's `item` tool turns it
  into an image (through `client_api` it would come back as text).
- `thumbnail {id, texture_id | item_id | path | view: true | remove: true}`: the viewer's Change Thumbnail. A square
  texture of 64-256 px is set as it is (an item's needs copy and transfer, as the viewer asks); anything else is
  cropped to its middle square, scaled to at most 256, J2C-encoded and uploaded through `InventoryThumbnailUpload`
  (LibreMetaverse's `UploadThumbnailAsync`), which sets it. `view` takes a picture of the view (the snapshot provider)
  for it, as the viewer's floater does. The viewer refuses a texture that isn't square; this crops it and says so.
- `favorites {refresh?}` (the viewer's Favorites tab): the whole tree read from the service once a session (a
  subtree at a time; one the service finds too big, HTTP 403, split by its folders, four at a time), then kept by our
  own changes; with each favourite's path and thumbnail. The official viewer needs no such sweep (its own fetch,
  AIS or the old caps' "metadata", carries every flag); LibreMetaverse's drops them. Sojourn Access runs it once
  after login (`docs/access-app.md` > Keys, Favorites). `favorite {id, on}`, as the viewer's `set_favorite`: a link's
  mark goes on what it links to, nothing in the Library or Trash is marked, and unmarking sends an undefined
  `"favorite"` (the viewer's `LLSD()`), not `toggled: false`. Changes go out as PATCH to the cap ourselves, as
  LibreMetaverse's `UpdateItemAsync` would, so a test's stand-in (`SOJOURN_TEST_AIS`, a base URL used only when the
  region has no InventoryAPIv3) gets the same request.
- OpenSim (our grid) has no InventoryAPIv3 or InventoryThumbnailUpload: those ops say so; textures' own pictures work.

## Moving and tidying (the user, 2026-10-31)

Plain moves between folders don't ask: a move is easy to undo, and gating each one would mean a press per item while
the assistant tidies. Moves into Trash (and deleting) wait for the person's press, as deleting (`docs/assistant.md` >
Confirmations). While tidying, the assistant gathers everything bound for Trash into one `TesselInventory move {ids,
folder_id}`, so the person answers one question for the lot (the user preferred batching to a switch that lets Trash
moves through unasked). The confirmation names six and "N more".

Moves, moves to the Trash, renames and an item's changes wait for the grid (`InventoryOps.Service.cs`). LibreMetaverse's
MoveFolder, MoveItem, UpdateFolderProperties and RequestUpdateItem change the store, then on Second Life send the
change to the inventory service without waiting (`_ = AisClient.MoveCategoryAsync(...)`), so a refusal reached only
its logger. Renames and an item's changes go as the same PATCH (`name`, or the item's fields, its folder unchanged, as
the viewer's `update_inventory_item` sends it) and are awaited: only a success changes the store, and a refusal or no
answer within 30 s is the op's error. Moves don't go that way: Second Life's service refuses a PATCH of `parent_id`
(HTTP 400; every delete the blind tester tried on 0.1.0.996, a landmark and an object, 2026-11-08 and 09), so
LibreMetaverse's moves never happened there (on 0.1.0.955 she was told a folder of landmarks was deleted, and still saw
it), and the official viewer moves by its UDP messages on every grid (`LLViewerInventoryItem::updateParentOnServer`).
Ours do the same, stamped into the Trash as the viewer's delete is, every message of a move or delete of many sent at
once, and where there's a service each thing read back from it (after 0.25 s, then each 0.5-1 s, up to 15 s) until it
shows the new folder: only then is the store moved and that one done; still elsewhere, the store follows the service and
the error says it ("Second Life still had X where it was 15 seconds later", with how many others went). A read that fails,
errors or names no folder is asked again, and if none ever answered, the error says Second Life couldn't be asked and
that F5 shows where things are; only the tests' stand-in, which holds no inventory, is taken at an answer naming no folder.
The session log has how long the service took to show a move and how many reads it took ("inventory: 3 moved into ...,
shown by the service after 640 ms (4 reads)"), so a tester's log says whether Second Life shows them promptly.
Without the service (OpenSim) the store moves at once, as the viewer's does, with no answer. The AO's removal of a
folder goes the same way (reloading the AO whatever came of it). Refusals for what's locked or isn't hers come before
anything is sent, so a move or delete of many goes whole or names what didn't. A purge counts as done only if the node has left the store (LibreMetaverse's RemoveItemAsync
and RemoveFolderAsync log a refusal and return). The store's node is the one callers hold, so a move changes their
copy's ParentUUID too: read where a thing was before moving it (Sojourn Access's Delete refreshed the folder it had
moved to rather than the one it left, so a deleted folder stayed in her tree until she logged in again, 2026-11-07).
The tests' stand-in for the service (`SOJOURN_TEST_AIS`) answers these too, as Second Life does: a PATCH of `parent_id`
alone refused with 400 (it took them until 2026-11-09, which is how the refusal reached her), a change refused for the
ids it's told to refuse, and those ids read back in the folder it's given, so a move shows as not done; the UDP message
follows so OpenSim matches. Only Second Life checks the real service's answers: that a move read back shows its new
folder within a second or so is reasoning from the viewer's behaviour, not yet seen there.

## Giving, links, outfits and landmarks

- `TesselAgent give` with a folder (`InventoryOps.Gives.cs`) works as the viewer's `giveInventoryCategory`, not
  LibreMetaverse's `GiveFolderAsync` (which fetched every item one at a time and returned silently over 66 things or
  with no items directly inside): everything under the folder from the store, its folders fetched first if they
  aren't (30 s, else refused as the viewer refuses an incomplete folder), items that can be given (transferable, not
  worn; a link by its original), counted with the folders against the viewer's 42 (`MaxGive`, its MAX_ITEMS), and
  the viewer's bucket sent. Over 42 or nothing to give is refused in words, at the confirmation gate too.
- `TesselInventory link {item_id, folder_id}`: the viewer's Paste as link, named as the item with its description, a
  link's link going to its original; waits for the grid, and refuses the Current Outfit folder (wearing is how links
  get there) and a notecard or material with no asset yet.
- `TesselAgent saveOutfit {name}`: the viewer's Save Outfit, a folder of the outfit type in My Outfits with a link to
  everything worn, each keeping its outfit link's description; links the grid didn't make are listed in `not_linked`.
- `TesselInventory landmarkAbout {item_id}`: where a landmark points and the parcel there, as the viewer's landmark
  panel asks it (RemoteParcelRequest, then ParcelInfoRequest; the reply's flags read from the packet: 0x1 moderate,
  0x2 adult, 0x4 group-owned).

## Protected folders (InventoryOps)

Firestorm's "Protect folder" (`fsfloaterprotectedfolders.cpp`, per-account `FSProtectedFolders`; checked in
`get_is_category_removable`, `..._renameable`, `isItemMovable`): a protected folder can't be deleted, moved or renamed
(its contents can), until unprotected. Kept per account in `inventory.json`. `protected`, `protect {folder_id}`,
`unprotect {folder_id}`. And Firestorm's `LockAOFolders` (on by default): the AO's folder and everything in it can't
be deleted, moved or renamed by the inventory ops; the AO's own ops change it (`ao_lock_folders` turns the lock off).
`InventoryOps.Locked` answers for system folders too (they were already refused). The confirmation gate asks
`Refusal` first, so the person is never asked to confirm a deletion that would then be refused.

## The AO (AoEngine, AoFolders, AoDriver)

Firestorm's AO (`aoengine.cpp`, `aoset.cpp`, master of 2026-10, ~4.5k lines read) ported, not reinvented: the same
folder format, so a person's existing `#Firestorm/#AO` plays here as it does in Firestorm, and anything changed here
reads back in Firestorm.

The format (`AoFolders`): the AO folder holds a folder per set, `name[:SO][:SM][:DM][:**]` (sit override, smart sit,
no stands in mouselook, the default set); a set holds a folder per state by Firestorm's or ZHAO's name (Standing or
Stand.1, Walking or Walk.N, Sitting On Ground or Sit.G...: 26 states, swimming and Always included),
`State[:CT<seconds>][:CY][:RN]` (cycle time, cycle, random); a state holds animations (links, usually), each one's
order as its description; a subfolder `name:OR<n>` is a group played together as one step, `name:TR[:CT..][:CY][:RN]`
a track of animations played alongside the state's own. Unknown options and states are warned about (`status`'s
`warnings`), as Firestorm logs them.

How it plays (`AoEngine`, Firestorm's `override()` and its friends, line for line where it matters): Firestorm hooks
`LLVOAvatar::startMotion/stopMotion` for self; here `SelfAnimations.Wire` hands every AvatarAnimation for my avatar to
`AoDriver.OnSelfAnimations`, which diffs it (a new id or a new sequence number is a start, as
`processAnimationStateChanges` restarts) and asks the engine for each default motion; what the engine starts and stops
goes out as one ordered AgentAnimation. So everyone sees the AO, as with Firestorm's. In detail: the state's step
starts in place of the motion (its other members and its tracks beside it); a cycling state moves to its next (or a
random) step each time it starts and every cycle time; transient motions (ground sit, pre-jump, stand up, landings)
play beside the Linden motion, which the viewer needs; typing plays beside whatever plays; stray animations of other
states are cleaned up on every change; turning on stops the Linden motion at the region (its echo ignored once) and
turning off starts it again; swimming replaces flying under the region's water; Always plays throughout, started again
when the region loses it (at most every 3 s per animation); a region change asks for the motion again.

What gives way, as the viewers do:
- Seats keep their own sits unless the set overrides sits (`:SO`, off by default); with smart sit (`:SM`), for a
  second after sitting the AO checks whether the seat plays its own animation on you (an unworn prim of the seat's
  linkset) and gives way if it does. A ground sit while on a prim (scripted seats that use it) is the seat's.
- Objects that animate you otherwise (dance machines) play over the AO by their priority, as in Firestorm; the AO
  isn't stopped for them. (A possible departure, not built: pausing stands while `SelfAnimations.AnimatedByThings`.)
- The headset's tracked hands: the AO's animations are mine (their source is my avatar), so under `tracking` auto
  they never count as things animating me and the tracked hands win over them; `off` lets them move the arms.
- The pose stand pauses it.
- Seat leftovers (`SeatLeftovers.cs`) never touch the AO's animations (they aren't the seat's); "Stop animating me"
  stops them with everything else, and the AO overrides again on the region's next stand.

Which folder (`folder`; per account): `firestorm`, the default, is `#Firestorm/#AO` when the person has one (read
from the root's `#Firestorm`); else nothing plays until the person picks one or asks for a set. Sojourn makes no
folder by itself: `newSet` makes `#Firestorm/#AO` only when there's no AO folder and the person asks for a set (the
user's open decision, below, can change that). A picked folder may be a folder of sets, one set (its subfolders named
for states), or a scripted AO's folder with a ZHAO-II notecard and its animations (`[ Standing ]a|b,c`: `|` between
steps, `,` within a group, `#` comments), read in place with nothing copied (Firestorm only imports those into its own
folders); a notecard set's flags are kept by Sojourn in `inventory.json`.

Ops: `status`, `on {on}` (Firestorm's UseAO, off by default), `stands {on}` (UseAOStands, on), `folder {folder}`,
`reload`, `set {name?}` (states and steps), `select {name}`, `next`, `previous`, `play {step | index}`, `setFlags
{name?, default?, sit_override?, smart_sit?, no_mouselook_stands?}` and `stateFlags {set?, state, cycle?, random?,
cycle_time?}` (both written into the folders' names, as Firestorm saves them; renamed at once rather than on
Firestorm's 5 s settings timer), `add {set?, state, item_id | item_ids}` (links; the state's folder made if missing),
`remove {set?, state, step | index}` and `removeSet {name}` (confirmed: links deleted, a set's folder to Trash; the
animations themselves stay), `newSet {name}`, `renameSet {name, to}`, `collar {opencollar?, lockmeister?,
lock_folders?}`, `relayScript`. `TesselAgent animations` names the AO's as started by "my AO (SojournAo)".

OpenCollar and LockMeister: in Firestorm they reach the AO through its worn LSL bridge (the bridge listens on the
collar's channels and owner-says `<clientAO state=on|off|standon|standoff>`; `fslslbridge.cpp`,
`EBEDD1D2-...lsltxt`). Sojourn obeys the same line from any of the person's attachments (not from rezzed objects),
with `source=oc|lm` from its own relay checked against the `ao_opencollar`/`ao_lockmeister` switches (on by default,
as Firestorm's BridgeIntegrationOC/LM), and keeps it out of chat: on unpauses (and turns stands on), off pauses,
standon/standoff the stands; nothing while the AO is off, as in Firestorm. The relay (`relayScript`, the bridge's
OC/LM half, pairing with the collar as it does) must be worn: whether Sojourn offers or makes one is the user's call,
like movelock's push resistance. Without it, collars can't reach the AO (non-zero channels never reach a viewer).

Not ported: Firestorm's AO floater as such (the assistant is the interface; the menu's you > AO has the AO, its set
by a stepper, stands, the collars' switches and the folder's lock), reordering steps by hand (`add` appends; the order
is the links' descriptions, editable with `TesselInventory update desc`), editing groups and tracks (read and played, not made), the ZHAO-II import that copies
a notecard set into `#Firestorm/#AO` (played in place instead), Firestorm's moving of foreign items out of `#AO` to
Lost and Found (left where they are, ignored), remembering each state's position across logins
(`FSCurrentAOState`; the current set is remembered), and mouselook: `AoDriver.Mouselook` is the hook for the desktop's
first person, unwired (the headset's view never follows the avatar's animations, so `:DM` has nothing to do there).

## The pose stand (PoseStand)

Firestorm's (`fsfloaterposestand.cpp`, `fspose.cpp`, `app_settings/posestand.xml`): `poseStand {pose? | item_id?,
lock?}` pauses the AO, stops what plays (`LLAgent::stopCurrentAnimations(true)`: objects keep their permissions, a
seat isn't left), sits on the ground first so movement can't break the pose (Firestorm's lock, on by default; not
when already seated) and plays the pose; called again it swaps the pose; `poseStandOff` stops it, stands up if it sat,
and brings the AO back. `poses` lists Firestorm's eleven (T pose, arms down legs together, ...: Second Life asset
ids; other grids lack them) and the last one used; any animation of the person's by name or item works too. The pose
counts as the agent API animating me, so in the headset the arms follow it under `tracking` auto (seen in a mirror).

## Defaults the user may want to change

- The AO off until turned on (Firestorm's default), though a person with a filled `#Firestorm/#AO` probably used it.
  On by default would fight a worn scripted AO HUD.
- No folder of Sojourn's own; `#Firestorm/#AO` read when present, made only by `newSet` (board: the user's decision).
- Collar switches on; the AO folder locked; the pose stand locks by sitting on the ground.
- Thumbnails that aren't square are cropped rather than refused.
- Sits not overridden unless the set says so; objects other than seats aren't yielded to beyond their priority.

## The assistant's side

Its `ao` tool (`assistant/moretools.py`) covers status, on and off, stands, sets, next and previous, play, and the pose
stand; editing sets and picking another folder go through `client_api`. Its `item` tool covers pictures, favourites
and thumbnails (`from: view` for "use what I'm looking at"); protected folders are `client_api`. In blind incognito the
AO's and the pose stand's ops are allowed (the person's own avatar, as outfits are; the folder is picked only outside a
spell); pictures of inventory aren't (`Session/Private/Allowlist.cs`).

## Testing

- `dotnet run --project tools/aocheck -p:SojournOut=<build dir>`: 52 checks of the format, ZHAO-II and the engine
  (start, cycle timers, next/previous, walking, typing, sits with and without override, smart sit giving way, ground
  sits on prims, stands off, swimming, landings, Always reasserted, region change, off, selecting a set). No grid.
- `python tools/ao.py [--dll DIR]` (the local grid; Sojourn Dancer on :9881 in Atelier, base `local/ao/a`): the whole
  path from no folder through `newSet`, links, standing, cycling, walking, sitting with and without override, stands
  off, the locks and protection, the pose stand, a worn relay's off and on, a ZHAO-II folder in place, a removal
  pressed and one cancelled, a texture's picture, and what OpenSim's lack of AIS3 answers.

## Checks only Second Life can do

- Thumbnails and favourites against the real inventory service: `meta`, `favorites` on a large inventory (the 403
  split, and how long the sweep after login takes: Access logs "favorites read from the inventory service: N in M
  ms"), `favorite` on and off (the official viewer showing the star and losing it), `thumbnail` by texture, by file
  and by view (and that the viewer shows them). Favourites have been checked only against Access's test stand-in.
- A real `#Firestorm/#AO` made by Firestorm (its sets, groups, tracks) playing here as there, on SL's server-side
  default animations; a seat with its own animation under smart sit; swimming in Linden water.
- The pose stand's Firestorm poses (SL assets) and the lock.
- A worn relay with a real OpenCollar (its `OpenCollar?` pairing and ZHAO_AOOFF) and a LockMeister item.
