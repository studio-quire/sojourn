// Route recorder: a HUD for someone who can see to record a drive for a blind friend, written as the lines Sojourn
// Access's own route recordings are (docs/access-app.md > Walk mode > Recording a route > A drive), so a notecard of
// them plays with //route like one recorded in the app. Its partner script, Route pages (pages.lsl), goes in the same
// prim. Wear the prim as a HUD, sit on the vehicle, touch the HUD and choose Start; drive the route; touch it and choose
// Stop. Get route then opens the route's text as a web page, to copy into a notecard.
//
// What it keeps, as the app's recorder does: where the seat went and how fast (over the second round each sample), a
// point wherever the line between points would stray more than half a metre from the way driven or about 0.8 m/s from
// its speed, at least every 30 m; a stop of 2 seconds or more as a wait (",wN"); the height where it changes by a whole
// metre (",zN"). Not kept: jumps (",a"), flights, teleports (one ends the recording). Standing up, recording waits till
// the wearer sits again, the time stood left out; taken off, the route ends where it got to when the HUD is worn again.
// The times are the wall clock's: a script's own clock stops while the HUD crosses a border (on OpenSim it starts over).
// Written by Claude Opus 5.5; tested on the local grid by tools/routehud.py.
//
// Setting it up: rez a box, make two new scripts in its contents, "Route recorder" with this text and "Route pages" with
// pages.lsl's, take the box and wear it on a HUD point. To record: sit on the vehicle at the route's start, touch the HUD,
// Start, drive, touch it, Stop, then Get route. The page (or pages, for a long route: paste each at the end of the
// notecard on a line of its own, in order) is the notecard's text: select all, copy, paste into a new notecard, save,
// and give it to her. She sits on her own vehicle at the route's start and plays it with //route and the notecard's name.
// Nothing leaves the HUD but the page, whose web address is told to the wearer alone and lasts till the HUD changes
// region; Start forgets the route recorded before.

float TICK = 0.25;          // a sample this often, seconds (OpenSim's timers go no faster than 0.5)
float TOL = 0.5;            // the line between points strays no more than this from the way, metres
float SPEED_W = 0.6;        // a metre a second counts as this many metres of straying
float HEIGHT_W = 0.25;      // a metre of height as this many
float APART = 30.0;         // a point at least this often, metres
float STILL = 1.5;          // a stop: within this of one place, metres ...
float STILL_FOR = 2.0;      // ... for this long, seconds
integer MOST_WAIT = 3600;   // a stop is an hour at most, as the app reads one
float AROUND = 0.5;         // a sample's speed: along the samples this far either side of it, seconds
integer MAX_BUF = 80;       // samples weighed at once at most (a point kept when there are more)
integer PAGE = 8000;        // characters on a page, about (up to a quarter more along a border): what the pages script sends at once
integer MOST = 62000;       // a notecard holds 64 KB: recording stops here
float EDGE = 20.0;          // a page ends this far inside a region at least (the next page's drive is read in it)
float FAR = 60.0;           // no vehicle goes faster than this, m/s: a place further on is a crossing's moment ...
float FAR_FOR = 3.0;        // ... waited out this long at most, seconds
float AWAY_FOR = 2.0;       // not seated this long before recording waits (a border can unseat for a moment)
integer DEBUG = FALSE;      // what it did, said to the wearer (the test's copy)

integer chan;
integer listening;
integer recording;
integer paused;
integer full;               // the linkset's store refused a chunk
vector origin;              // the first region's corner: every place is kept in metres from it
float clock0;               // the day's seconds (UTC) when recording started
float shift;                // seconds left out of the times: standing, while recording waited
float awayAt = -1.0;        // when the wearer was first seen standing (-1: seated)
float farAt = -1.0;         // when a place too far from the last was first seen (-1: none)
float rt; float rx; float ry;   // the last sample taken: when, where
integer haveR;
integer taken;
integer skipped;

// the samples round the next to weigh, [t, x, y, z] each: a sample's speed waits for the samples AROUND after it
list raw;
integer next;

// the line so far: the last point kept, and the samples since
float ax; float ay; float az; float av;
integer haveA;
list buf;                   // [x, y, z, v] each

// a stop: where it may be stopping (the first sample of those within STILL of it) and when, the samples since, held
// till it's known (a stop of STILL_FOR drops them, its point where it came to stand, as the app's), and the stop
float sx; float sy; float sz; float st;
integer first;              // that's where the drive began (a stop there has no wait)
list held;                  // [x, y, z, v] each
integer stopped;
integer waits;              // the stop has a wait, written as it moves off

// the text: chunks of about 900 characters in the linkset's data ("rr:c1" ...), a page a //drive line ("rr:p1": its
// first and last chunk and the words before its points), "rr:start" its first line, "rr:pages" how many
string chunk;
integer chunks;
integer pages;
integer pageFirst;
integer pageChars;
integer pagePoints;
integer total;
float fx; float fy;         // the page's frame (the corner of the region its drive is read in, from origin)
float lx; float ly; float lv;
integer lz;
integer anyPoint;
integer points;
float pageLen; float pageSecs;
float allLen; float allSecs;

float day()
{
    string s = llGetTimestamp();   // 2026-12-31T23:59:59.123456Z
    return (float)llGetSubString(s, 11, 12) * 3600.0 + (float)llGetSubString(s, 14, 15) * 60.0 + (float)llGetSubString(s, 17, -2);
}

// seconds since recording started, the time it waited left out
float now()
{
    float t = day() - clock0;
    if (t < -60.0) t += 86400.0;   // (past midnight)
    return t - shift;
}

string f1(float f)
{
    integer i = llRound(f * 10.0);
    string s = "";
    if (i < 0) { s = "-"; i = -i; }
    s += (string)(i / 10);
    if (i % 10) s += "." + (string)(i % 10);
    return s;
}

string lengthWords(float m)
{
    if (m < 1.0) return "under a metre";
    if (m < 20.0) { integer w = llRound(m); if (w == 1) return "1 metre"; return (string)w + " metres"; }
    if (m < 1000.0) return (string)(llRound(m / 10.0) * 10) + " metres";
    integer k = llRound(m / 100.0);
    string s = (string)(k / 10);
    if (k % 10) s += "." + (string)(k % 10);
    return s + " kilometres";
}

string waitWords(integer secs)
{
    if (secs >= 3600 && secs % 3600 == 0) { if (secs == 3600) return "1 hour"; return (string)(secs / 3600) + " hours"; }
    if (secs < 60) { if (secs == 1) return "1 second"; return (string)secs + " seconds"; }
    integer m = secs / 60;
    integer s = secs % 60;
    string w = (string)m + " minutes";
    if (m == 1) w = "1 minute";
    if (s == 1) w += " 1 second";
    else if (s) w += " " + (string)s + " seconds";
    return w;
}

integer seated()
{
    return (llGetAgentInfo(llGetOwner()) & AGENT_ON_OBJECT) != 0;
}

flush()
{
    if (chunk == "") return;
    if (llLinksetDataWrite("rr:c" + (string)(chunks + 1), chunk)) full = TRUE;
    else ++chunks;
    chunk = "";
}

endPage()
{
    flush();
    integer secs = llRound(pageSecs);
    if (secs < 1) secs = 1;
    llLinksetDataWrite("rr:p" + (string)pages, (string)pageFirst + "|" + (string)chunks + "|//drive " + lengthWords(pageLen) + ", about " + waitWords(secs) + ":");
    llLinksetDataWrite("rr:pages", (string)pages);
}

newPage(float x, float y)
{
    ++pages;
    pageFirst = chunks + 1;
    fx = llFloor(x / 256.0) * 256.0;
    fy = llFloor(y / 256.0) * 256.0;
    lz = -1;
    anyPoint = FALSE;
    pageChars = 0;
    pagePoints = 0;
    pageLen = 0.0;
    pageSecs = 0.0;
}

write(float x, float y, float z, float v, integer wait)
{
    if (anyPoint)
    {
        float d = llSqrt((x - lx) * (x - lx) + (y - ly) * (y - ly));
        float m = (lv + v) / 2.0;
        if (m < 0.5) m = 0.5;
        pageLen += d; allLen += d;
        pageSecs += d / m + wait; allSecs += d / m + wait;
    }
    string w = " " + f1(x - fx) + "," + f1(y - fy) + "," + f1(v);
    if (wait > 0) w += ",w" + (string)wait;
    integer h = llRound(z);
    if (h < 0) h = 0;
    if (h != lz) { w += ",z" + (string)h; lz = h; }
    chunk += w;
    integer n = llStringLength(w);
    pageChars += n;
    total += n;
    ++points;
    ++pagePoints;
    lx = x; ly = y; lv = v;
    anyPoint = TRUE;
    if (llStringLength(chunk) >= 900) flush();
}

// a point kept; a full page ends at one well inside a region, and the next page's drive begins from it
point(float x, float y, float z, float v, integer wait)
{
    write(x, y, z, v, wait);
    if (pageChars < PAGE || wait || pagePoints < 2) return;
    float cx = x - llFloor(x / 256.0) * 256.0;
    float cy = y - llFloor(y / 256.0) * 256.0;
    float edge = EDGE;
    if (pageChars > PAGE + PAGE / 4) edge = 2.0;   // (a long way along a border: ended wherever it's clear of one)
    if (cx < edge || cx > 256.0 - edge || cy < edge || cy > 256.0 - edge) return;
    endPage();
    newPage(x, y);
    write(x, y, z, v, 0);
}

// a sample with its speed: kept as a point where the line from the last point would stray from the samples since
sample(float x, float y, float z, float v, integer force)
{
    if (!haveA) { ax = x; ay = y; az = z; av = v; haveA = TRUE; buf = []; point(x, y, z, v, 0); return; }
    integer n = llGetListLength(buf) / 4;
    float dx = x - ax;
    float dy = y - ay;
    float l2 = dx * dx + dy * dy;
    integer keep = l2 > APART * APART || n >= MAX_BUF;
    integer i;
    for (i = 0; i < n && !keep; ++i)
    {
        integer j = i * 4;
        float qx = llList2Float(buf, j);
        float qy = llList2Float(buf, j + 1);
        float u = 0.0;
        if (l2 > 0.0) u = ((qx - ax) * dx + (qy - ay) * dy) / l2;
        if (u < 0.0) u = 0.0;
        else if (u > 1.0) u = 1.0;
        float ex = qx - (ax + u * dx);
        float ey = qy - (ay + u * dy);
        float ez = HEIGHT_W * (llList2Float(buf, j + 2) - (az + u * (z - az)));
        float ev = SPEED_W * (llList2Float(buf, j + 3) - (av + u * (v - av)));
        if (ex * ex + ey * ey + ez * ez + ev * ev > TOL * TOL) keep = TRUE;
    }
    if (keep && n > 0)
    {
        integer k = (n - 1) * 4;
        ax = llList2Float(buf, k); ay = llList2Float(buf, k + 1); az = llList2Float(buf, k + 2); av = llList2Float(buf, k + 3);
        point(ax, ay, az, av, 0);
        buf = [];
    }
    if (force) { ax = x; ay = y; az = z; av = v; buf = []; return; }   // (the caller writes it: a stop's point)
    // (standing where the last sample stood says nothing new: before the start, or creeping)
    float bx = ax; float by = ay; float bv = av;
    if (n > 0 && !keep) { integer b = (n - 1) * 4; bx = llList2Float(buf, b); by = llList2Float(buf, b + 1); bv = llList2Float(buf, b + 3); }
    if ((x - bx) * (x - bx) + (y - by) * (y - by) < 0.01 && llFabs(v - bv) < 0.3) return;
    buf += [x, y, z, v];
}

// the samples held where it might have stopped, weighed as they came: it didn't
release()
{
    integer n = llGetListLength(held);
    integer i;
    for (i = 0; i < n; i += 4) sample(llList2Float(held, i), llList2Float(held, i + 1), llList2Float(held, i + 2), llList2Float(held, i + 3), FALSE);
    held = [];
}

// a stop of STILL_FOR within STILL of a place is one point there, where it came to stand, the samples after it dropped
// (as the app's FromSamples); its wait is written as the drive moves off (none where the drive began, nor at its end)
weigh(float x, float y, float z, float v, float t)
{
    if ((x - sx) * (x - sx) + (y - sy) * (y - sy) <= STILL * STILL)
    {
        if (stopped) return;
        if (t - st < STILL_FOR) { held += [x, y, z, v]; return; }
        stopped = TRUE;
        waits = !first;
        held = [];
        // (on the way, forced: the line to it weighed now, it written with its wait; at the start, the drive's first point)
        sample(sx, sy, sz, 0.0, waits);
        return;
    }
    if (stopped)
    {
        stopped = FALSE;
        integer w = llRound(t - st);
        if (w > MOST_WAIT) w = MOST_WAIT;
        if (waits) point(sx, sy, sz, 0.0, w);
    }
    else release();
    sx = x; sy = y; sz = z; st = t; first = FALSE;
    held = [x, y, z, v];
}

// the speed at raw's sample m: along the samples within AROUND either side of it, and the next either side at least,
// over the time between, as the app's. (At 2 samples a second, as on OpenSim, one AROUND off is in or out by a few
// milliseconds: a window of one side only read a hard stop's last metres at a crawl, 2.5 m at 0.3 to 1.3 m/s.)
float speedAt(integer m)
{
    integer n = llGetListLength(raw) / 4;
    float t = llList2Float(raw, m * 4);
    integer lo = m;
    while (lo > 0 && llList2Float(raw, lo * 4 - 4) >= t - AROUND) --lo;
    if (lo == m && m > 0) lo = m - 1;
    integer hi = m;
    while (hi < n - 1 && llList2Float(raw, hi * 4 + 4) <= t + AROUND) ++hi;
    if (hi == m && m < n - 1) hi = m + 1;
    float len = 0.0;
    integer i;
    for (i = lo + 1; i <= hi; ++i)
    {
        float dx = llList2Float(raw, i * 4 + 1) - llList2Float(raw, i * 4 - 3);
        float dy = llList2Float(raw, i * 4 + 2) - llList2Float(raw, i * 4 - 2);
        len += llSqrt(dx * dx + dy * dy);
    }
    float dt = llList2Float(raw, hi * 4) - llList2Float(raw, lo * 4);
    if (dt > 0.0) return len / dt;
    return 0.0;
}

// the samples whose speed can be told weighed (all of them, at the end), and those no longer needed let go
weighReady(integer all)
{
    integer n = llGetListLength(raw) / 4;
    float last = llList2Float(raw, -4);
    while (next < n && (all || llList2Float(raw, next * 4) + AROUND < last))
    {
        integer j = next * 4;
        weigh(llList2Float(raw, j + 1), llList2Float(raw, j + 2), llList2Float(raw, j + 3), speedAt(next), llList2Float(raw, j));
        ++next;
    }
    float from = last;
    if (next < n) from = llList2Float(raw, next * 4);
    while (next > 1 && llList2Float(raw, 4) < from - AROUND) { raw = llDeleteSubList(raw, 0, 3); --next; }
}

start(vector p)
{
    llLinksetDataDeleteFound("^rr:", "");
    origin = llGetRegionCorner();
    llLinksetDataWrite("rr:start", "Starts in " + llGetRegionName() + ", at " + (string)llRound(p.x) + ", " + (string)llRound(p.y) + ", " + (string)llRound(p.z) + ".");
    clock0 = day(); shift = 0.0; awayAt = -1.0; farAt = -1.0;
    rt = 0.0; rx = p.x; ry = p.y; haveR = FALSE; taken = 0; skipped = 0;
    raw = []; next = 0;
    haveA = FALSE; buf = [];
    sx = p.x; sy = p.y; sz = p.z; st = 0.0; first = TRUE; held = []; stopped = FALSE; waits = FALSE;
    chunk = ""; chunks = 0; pages = 0; total = 0; points = 0; allLen = 0.0; allSecs = 0.0; full = FALSE;
    newPage(p.x, p.y);
    recording = TRUE;
    paused = FALSE;
    llSetTimerEvent(TICK);
    llOwnerSay("Recording a drive from here, in " + llGetRegionName() + ". Drive the route; at its end, touch me and choose Stop.");
}

finish(string why)
{
    llSetTimerEvent(0.0);
    recording = FALSE;
    if (llGetListLength(raw)) weighReady(TRUE);
    // (the end is written as it is: a page isn't ended at it)
    if (stopped) { if (waits) write(sx, sy, sz, 0.0, 0); }
    else
    {
        release();
        if (llGetListLength(buf) >= 4)
        {
            // the last sample is the drive's end: the samples before it weighed against the line to it first
            integer k = llGetListLength(buf) - 4;
            float x = llList2Float(buf, k); float y = llList2Float(buf, k + 1); float z = llList2Float(buf, k + 2); float v = llList2Float(buf, k + 3);
            buf = llDeleteSubList(buf, k, k + 3);
            sample(x, y, z, v, TRUE);
            write(x, y, z, v, 0);
        }
    }
    buf = []; raw = []; held = []; next = 0;
    if (DEBUG) llOwnerSay("rr debug: " + (string)taken + " samples, " + (string)skipped + " passed over as too far, " + (string)points
        + " points, " + (string)total + " characters; memory " + (string)llGetUsedMemory() + " used, " + (string)llGetFreeMemory() + " free");
    if (points < 2) { llLinksetDataDeleteFound("^rr:", ""); llOwnerSay(why + "Nothing was driven, so nothing is kept."); return; }
    // (a page begun at the last point kept has nothing of its own: the one before ends there)
    if (pagePoints < 2) { chunk = ""; --pages; }
    else endPage();
    string p = "";
    if (pages > 1) p = ", in " + (string)pages + " pages, to paste one after another into the notecard";
    integer secs = llRound(allSecs);
    if (secs < 1) secs = 1;
    llOwnerSay(why + "Recorded " + lengthWords(allLen) + ", about " + waitWords(secs) + p + ". Touch me and choose Get route for the text to copy into a notecard.");
}

hear()
{
    // (the prim's key changes as it's rezzed or worn: the channel with it)
    llListenRemove(listening);
    chan = -1 - (integer)("0x" + llGetSubString((string)llGetKey(), -7, -1));
    listening = llListen(chan, "", llGetOwner(), "");
}

menu()
{
    if (recording)
    {
        string s = "Recording: " + lengthWords(allLen) + " so far";
        if (paused) s += ", waiting for you to sit again";
        llDialog(llGetOwner(), s + ". Stop ends the route here.", ["Stop", "Close"], chan);
        return;
    }
    string s = "Route recorder. Start records a drive from where you sit, in place of the last one.";
    integer kept = (integer)llLinksetDataRead("rr:pages");
    if (kept) s += " The last one is kept: Get route opens it.";
    llDialog(llGetOwner(), s, ["Start", "Get route", "Close"], chan);
}

default
{
    state_entry()
    {
        hear();
    }

    on_rez(integer p)
    {
        hear();
    }

    attach(key id)
    {
        // (taken off or logged out while recording: what was kept stays, and the route ends where it got to)
        if (id != NULL_KEY && recording) finish("Recording stopped when you took me off. ");
    }

    changed(integer c)
    {
        if (c & CHANGED_OWNER) { llLinksetDataDeleteFound("^rr:", ""); llResetScript(); }
        if ((c & CHANGED_TELEPORT) && recording) finish("You teleported, so the route ends where you left. ");
    }

    touch_start(integer n)
    {
        if (llDetectedKey(0) == llGetOwner()) menu();
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "Start" && !recording)
        {
            list d = llGetObjectDetails(llGetOwner(), [OBJECT_POS]);
            if (!seated() || !llGetListLength(d)) { llOwnerSay("Sit on the vehicle first, at the route's start, then choose Start."); return; }
            start(llList2Vector(d, 0));
        }
        else if (m == "Stop" && recording) finish("");
        else if (m == "Get route" && !recording) llMessageLinked(LINK_THIS, 0, "pages", NULL_KEY);
    }

    timer()
    {
        if (!recording) { llSetTimerEvent(0.0); return; }
        if (full) { finish("The HUD is full, so the route ends here; record the rest as another route from here. "); return; }
        // (the wearer not in this region yet: a crossing's moment)
        list d = llGetObjectDetails(llGetOwner(), [OBJECT_POS]);
        if (!llGetListLength(d)) return;
        float t = now();
        if (!seated())
        {
            if (paused) return;
            if (awayAt < 0.0) awayAt = t;
            if (t - awayAt < AWAY_FOR) return;
            // standing: what was taken so far weighed, so a speed isn't told across the time stood
            paused = TRUE;
            if (llGetListLength(raw)) weighReady(TRUE);
            raw = []; next = 0;
            llOwnerSay("You're not sitting on anything: recording waits till you sit again.");
            return;
        }
        awayAt = -1.0;
        vector g = llGetRegionCorner() - origin + llList2Vector(d, 0);
        if (paused)
        {
            // (the time stood isn't a stop on the way)
            paused = FALSE;
            shift += t - rt - TICK;
            t = rt + TICK;
            haveR = FALSE;
            float off = llVecDist(<g.x, g.y, 0.0>, <rx, ry, 0.0>);
            if (off > 5.0) llOwnerSay("Recording again. The drive goes straight from where you stood up to here, " + (string)llRound(off) + " metres.");
            else llOwnerSay("Recording again.");
        }
        // (a place much further than any vehicle goes is a crossing's moment in the wrong frame: waited out, FAR_FOR at most)
        if (haveR && llVecDist(<g.x, g.y, 0.0>, <rx, ry, 0.0>) > FAR * (t - rt) + 5.0)
        {
            if (farAt < 0.0) farAt = t;
            if (t - farAt < FAR_FOR) { ++skipped; return; }
        }
        farAt = -1.0;
        haveR = TRUE;
        rt = t; rx = g.x; ry = g.y;
        raw += [t, g.x, g.y, g.z];
        ++taken;
        weighReady(FALSE);
        if (total >= MOST) finish("The route is as long as a notecard holds, so it ends here; record the rest as another route from here. ");
    }
}
