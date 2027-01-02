// Route pages: the other half of the Route recorder HUD (recorder.lsl, in the same prim). Gives the route it recorded
// as a web page of plain text, to copy into a notecard: the recorder's "Get route" asks for it, and the page opens in
// the viewer's browser. A page holds about 8,000 characters of points (the recorder's PAGE), 10,000 at most where its
// end runs on along a border: a script's strings are two bytes a character, and put together a page is two copies at
// once, some 40 KB at the most of the 64 KB a script has on Second Life. A longer route comes as several, each a
// //drive line of its own, pasted into the notecard one after another, each on its own line; Sojourn Access drives
// them as one (DriveTrack.JoinMeeting).
// Written by Claude Opus 5.5, 2026-12-31; tested on the local grid by tools/routehud.py.

string url;
integer secure = TRUE;
integer DEBUG = FALSE;      // what it sent, said to the wearer (the test's copy)

string page(integer p)
{
    integer pages = (integer)llLinksetDataRead("rr:pages");
    if (p < 1 || p > pages) return "";
    list m = llParseStringKeepNulls(llLinksetDataRead("rr:p" + (string)p), ["|"], []);
    integer a = llList2Integer(m, 0);
    integer b = llList2Integer(m, 1);
    string t = llList2String(m, 2);
    m = [];
    if (p == 1) t = llLinksetDataRead("rr:start") + "\n" + t;
    integer i;
    for (i = a; i <= b; ++i) t += llLinksetDataRead("rr:c" + (string)i);
    return t + "\n";
}

tell()
{
    integer pages = (integer)llLinksetDataRead("rr:pages");
    if (!pages) { llOwnerSay("No route is recorded yet."); return; }
    if (pages == 1)
    {
        llLoadURL(llGetOwner(), "The route: select all of the page, copy it, and paste it into a new notecard.", url + "?p=1");
        return;
    }
    llOwnerSay("The route is " + (string)pages + " pages. Paste each into the notecard in turn, each on a line of its own:");
    integer p;
    for (p = 1; p <= pages; ++p) llOwnerSay("Page " + (string)p + ": " + url + "?p=" + (string)p);
    llLoadURL(llGetOwner(), "Page 1 of " + (string)pages + " of the route: select all, copy, and paste it into a new notecard.", url + "?p=1");
}

ask()
{
    if (secure) llRequestSecureURL();
    else llRequestURL();
}

default
{
    on_rez(integer p)
    {
        url = "";
    }

    changed(integer c)
    {
        // (a script's web address lasts only while it stays in one region)
        if (c & (CHANGED_REGION | CHANGED_TELEPORT | CHANGED_REGION_START)) url = "";
    }

    link_message(integer from, integer n, string m, key id)
    {
        if (m != "pages") return;
        if (url == "") ask();
        else tell();
    }

    http_request(key id, string method, string body)
    {
        if (method == URL_REQUEST_GRANTED) { url = body; tell(); return; }
        if (method == URL_REQUEST_DENIED)
        {
            if (secure) { secure = FALSE; ask(); return; }
            llOwnerSay("This region won't give the HUD a web address just now, so the route can't be shown here. Try again in a while, or in another region.");
            return;
        }
        if (method != "GET") { llHTTPResponse(id, 405, "Only GET."); return; }
        // (a browser asks for its icon too)
        string path = llGetHTTPHeader(id, "x-path-info");
        if (path != "" && path != "/") { llHTTPResponse(id, 404, "Not here."); return; }
        string q = llGetHTTPHeader(id, "x-query-string");
        integer p = 1;
        if (llGetSubString(q, 0, 1) == "p=") p = (integer)llGetSubString(q, 2, -1);
        string t = page(p);
        if (t == "") { llHTTPResponse(id, 404, "No such page."); return; }
        // (a whole page at once: an audit's worry that Second Life cuts a response at 2,048 bytes was weighed against the
        // first routes recorded there, 2027-01-01: a 4,557-byte page and drives of 831 points reached the app whole)
        llHTTPResponse(id, 200, t);
        if (DEBUG) llOwnerSay("rr debug: page " + (string)p + ", " + (string)llStringLength(t) + " characters; memory " + (string)llGetUsedMemory()
            + " used, " + (string)llGetFreeMemory() + " free");
    }
}
