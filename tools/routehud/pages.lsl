// Route pages: the other half of the Route recorder HUD (recorder.lsl, in the same prim). Gives the route it recorded
// as a web page of plain text, to copy into a notecard: the recorder's "Get route" asks for it, and the page opens in
// the viewer's browser. A page holds about 10,000 characters, what a script's memory can send at once; a longer route
// comes as several, each a //drive line of its own, pasted into the notecard one after another, each on its own line.
// Written by Claude Opus 5.5, 2026-12-31.

string url;
integer secure = TRUE;

string page(integer p)
{
    integer pages = (integer)llLinksetDataRead("rr:pages");
    if (p < 1 || p > pages) return "";
    list m = llParseStringKeepNulls(llLinksetDataRead("rr:p" + (string)p), ["|"], []);
    integer a = llList2Integer(m, 0);
    integer b = llList2Integer(m, 1);
    string t = "";
    if (p == 1) t = llLinksetDataRead("rr:start") + "\n";
    t += llList2String(m, 2);
    m = [];
    for (; a <= b; ++a) t += llLinksetDataRead("rr:c" + (string)a);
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
            llOwnerSay("The region gave no web address for the route's pages: " + body);
            return;
        }
        if (method != "GET") { llHTTPResponse(id, 405, "Only GET."); return; }
        string q = llGetHTTPHeader(id, "x-query-string");
        integer p = 1;
        if (llGetSubString(q, 0, 1) == "p=") p = (integer)llGetSubString(q, 2, -1);
        string t = page(p);
        if (t == "") { llHTTPResponse(id, 404, "No such page."); return; }
        llHTTPResponse(id, 200, t);
    }
}
