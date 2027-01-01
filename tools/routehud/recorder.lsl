// Route recorder: a HUD for someone who can see to record a drive for a blind friend, written as the lines Sojourn
// Access's own route recordings are (docs/access-app.md > Walk mode > Recording a route > A drive), so a notecard of
// them plays with //route like one recorded in the app. Its partner script, Route pages (pages.lsl), goes in the same
// prim. Wear the prim as a HUD, sit on the vehicle, touch the HUD and choose Start; drive the route; touch it and choose
// Stop. Get route then opens the route's text as a web page, to copy into a notecard.
//
// What it keeps, as the app's recorder does: where the seat went and how fast, a point wherever the line between
// points would stray more than half a metre from the way driven or about 0.8 m/s from its speed, at least every 30 m;
// a stop of 2 seconds or more as a wait (",wN"); the height where it changes by a whole metre (",zN"). Not kept: jumps
// (",a"), flights, teleports (one ends the recording), or walking (recording waits while you're not seated).
// Written by Claude Opus 5.5, 2026-12-31.

float TICK = 0.25;          // a sample this often, seconds
float TOL = 0.5;            // the line between points strays no more than this from the way, metres
float SPEED_W = 0.6;        // a metre a second counts as this many metres of straying
float HEIGHT_W = 0.25;      // a metre of height as this many
float APART = 30.0;         // a point at least this often, metres
float STILL = 1.5;          // a stop: within this of one place, metres ...
float STILL_FOR = 2.0;      // ... for this long, seconds
integer MAX_BUF = 80;       // samples weighed at once at most (a point kept when there are more)
integer PAGE = 10000;       // characters on a page: what the pages script can send at once
integer MOST = 62000;       // a notecard holds 64 KB: recording stops here
float EDGE = 20.0;          // a page ends this far inside a region at least (the next page's drive is read in it)

integer chan;
integer listening;
integer recording;
integer paused;
vector base;                // the first region's corner: every place is kept in metres from it
vector stoodAt;             // where recording paused, standing up

// the raw samples: the last five [t, x, y, z]; a sample's speed is over the second round it, so it's weighed two late
list raw;
integer taken;
integer done;
float rt;                   // the last sample's time ...
float rx;
float ry;                   // ... and place
integer rejects;
float clockOffset;
float clockLast;

// the line so far: the last point kept, and the samples since
float ax; float ay; float az; float av;
integer haveA;
list buf;                   // [x, y, z, v] each

// a stop
float x0; float y0;         // where the drive began (no stop counts till it's left)
integer moved;
float sx; float sy; float st;
integer stopped;
float px; float py; float pz;

// the text: chunks of about 900 characters in the linkset's data ("rr:c1" ...), a page a //drive line ("rr:p1": its
// first and last chunk and the words before its points), "rr:start" its first line, "rr:pages" how many
string chunk;
integer chunks;
integer pages;
integer pageFirst;
integer pageChars;
integer total;
float fx; float fy;         // the page's frame (the corner of the region its drive is read in, from base)
float lx; float ly; float lv;
integer lz;
integer anyPoint;
integer points;
float pageLen; float pageSecs;
float allLen; float allSecs;

float now()
{
    float t = llGetTime() + clockOffset;
    if (t < clockLast) { clockOffset += clockLast - t + TICK; t = clockLast + TICK; }   // (the script's clock started over)
    clockLast = t;
    return t;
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

vector here()
{
    return llGetRegionCorner() - base + llList2Vector(llGetObjectDetails(llGetOwner(), [OBJECT_POS]), 0);
}

flush()
{
    if (chunk == "") return;
    ++chunks;
    if (llLinksetDataWrite("rr:c" + (string)chunks, chunk)) llOwnerSay("The HUD's store is full: the route is cut short here.");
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
    lx = x; ly = y; lv = v;
    anyPoint = TRUE;
    if (llStringLength(chunk) >= 900) flush();
}

// a point kept; a full page ends at one well inside a region, and the next page's drive begins from it
point(float x, float y, float z, float v, integer wait)
{
    write(x, y, z, v, wait);
    if (pageChars < PAGE || wait) return;
    float cx = x - fx - llFloor((x - fx) / 256.0) * 256.0;
    float cy = y - fy - llFloor((y - fy) / 256.0) * 256.0;
    if (cx < EDGE || cx > 256.0 - EDGE || cy < EDGE || cy > 256.0 - EDGE) return;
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

// a stop of STILL_FOR within STILL of a place is one point, written with its wait as the drive moves off
weigh(float x, float y, float z, float v, float t)
{
    if (!moved && (x - x0) * (x - x0) + (y - y0) * (y - y0) > STILL * STILL) moved = TRUE;
    if ((x - sx) * (x - sx) + (y - sy) * (y - sy) <= STILL * STILL)
    {
        if (stopped) return;
        if (moved && t - st >= STILL_FOR)
        {
            stopped = TRUE;
            px = x; py = y; pz = z;
            sample(x, y, z, 0.0, TRUE);
            return;
        }
        sample(x, y, z, v, FALSE);
        return;
    }
    if (stopped) { stopped = FALSE; point(px, py, pz, 0.0, llRound(t - st)); }
    sx = x; sy = y; st = t;
    sample(x, y, z, v, FALSE);
}

// the raw sample at the ring's index m, its speed over the samples two either side of it
proc(integer m)
{
    integer n = llGetListLength(raw) / 4;
    integer lo = m - 2;
    if (lo < 0) lo = 0;
    integer hi = m + 2;
    if (hi > n - 1) hi = n - 1;
    float len = 0.0;
    integer i;
    for (i = lo + 1; i <= hi; ++i)
    {
        float dx = llList2Float(raw, i * 4 + 1) - llList2Float(raw, i * 4 - 3);
        float dy = llList2Float(raw, i * 4 + 2) - llList2Float(raw, i * 4 - 2);
        float dz = llList2Float(raw, i * 4 + 3) - llList2Float(raw, i * 4 - 1);
        len += llSqrt(dx * dx + dy * dy + dz * dz);
    }
    float dt = llList2Float(raw, hi * 4) - llList2Float(raw, lo * 4);
    float v = 0.0;
    if (dt > 0.0) v = len / dt;
    weigh(llList2Float(raw, m * 4 + 1), llList2Float(raw, m * 4 + 2), llList2Float(raw, m * 4 + 3), v, llList2Float(raw, m * 4));
    ++done;
}

take(float t, vector g)
{
    raw += [t, g.x, g.y, g.z];
    ++taken;
    if (llGetListLength(raw) > 20) raw = llDeleteSubList(raw, 0, 3);
    if (taken - done > 2) proc(done - (taken - llGetListLength(raw) / 4));
}

start()
{
    llLinksetDataDeleteFound("^rr:", "");
    base = llGetRegionCorner();
    vector p = here();
    llLinksetDataWrite("rr:start", "Starts in " + llGetRegionName() + ", at " + (string)llRound(p.x) + ", " + (string)llRound(p.y) + ", " + (string)llRound(p.z) + ".");
    raw = []; taken = 0; done = 0; rt = 0.0; rejects = 0;
    haveA = FALSE; buf = [];
    x0 = p.x; y0 = p.y; sx = p.x; sy = p.y; st = now(); moved = FALSE; stopped = FALSE;
    chunk = ""; chunks = 0; pages = 0; total = 0; points = 0; allLen = 0.0; allSecs = 0.0;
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
    integer n = llGetListLength(raw) / 4;
    while (done < taken) proc(done - (taken - n));
    if (stopped) point(px, py, pz, 0.0, 0);
    else if (llGetListLength(buf) >= 4)
    {
        // the last sample is the drive's end: the samples before it weighed against the line to it first
        integer k = llGetListLength(buf) - 4;
        float x = llList2Float(buf, k); float y = llList2Float(buf, k + 1); float z = llList2Float(buf, k + 2); float v = llList2Float(buf, k + 3);
        buf = llDeleteSubList(buf, k, k + 3);
        sample(x, y, z, v, TRUE);
        point(x, y, z, v, 0);
    }
    buf = []; raw = [];
    if (points < 2) { llLinksetDataDeleteFound("^rr:", ""); llOwnerSay(why + "Nothing was driven, so nothing is kept."); return; }
    endPage();
    string p = " in 1 page";
    if (pages > 1) p = " in " + (string)pages + " pages, each a drive of its own";
    integer secs = llRound(allSecs);
    if (secs < 1) secs = 1;
    llOwnerSay(why + "Recorded " + lengthWords(allLen) + ", about " + waitWords(secs) + ", " + (string)points + " points" + p + ". Touch me and choose Get route for the text to copy into a notecard.");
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
        if (m == "Start")
        {
            if (!seated()) { llOwnerSay("Sit on the vehicle first, at the route's start, then choose Start."); return; }
            start();
        }
        else if (m == "Stop" && recording) finish("");
        else if (m == "Get route") llMessageLinked(LINK_THIS, 0, "pages", NULL_KEY);
    }

    timer()
    {
        if (!recording) { llSetTimerEvent(0.0); return; }
        if (!seated())
        {
            if (!paused) { paused = TRUE; stoodAt = here(); llOwnerSay("You're not sitting on anything: recording waits till you sit again."); }
            return;
        }
        vector g = here();
        if (paused)
        {
            paused = FALSE;
            float off = llVecDist(<g.x, g.y, 0.0>, <stoodAt.x, stoodAt.y, 0.0>);
            if (off > 5.0) llOwnerSay("Recording again. The drive goes straight from where you stood up to here, " + (string)llRound(off) + " metres.");
            else llOwnerSay("Recording again.");
            rt = 0.0;
        }
        float t = now();
        // (a place much further than any vehicle goes is a region crossing's moment in the wrong frame: waited out, 3 s at most)
        if (rt > 0.0 && llVecDist(<g.x, g.y, 0.0>, <rx, ry, 0.0>) > 60.0 * (t - rt) + 5.0 && rejects < 12) { ++rejects; return; }
        rejects = 0;
        rt = t; rx = g.x; ry = g.y;
        take(t, g);
        if (total >= MOST) finish("The route is as long as a notecard holds, so it ends here; record the rest as another route from here. ");
    }
}
