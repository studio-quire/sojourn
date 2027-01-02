// Visitor: a second avatar on the local grid that does things to the client under test, on command.
// Copied from Radegast Legacy's contrib tools (projects/radegast/tools/Visitor, written by Claude Opus 5.5) for Sojourn
// Access's checks (tools/access.py), and extended there: Access Visitor by default, what it hears and is sent kept for
// asking, a scripted fixture box, notecard offers, facing and walking.
//
//   Visitor [--port 9886] [--first Access] [--last Visitor] [--password sojourn-local] [--start Atelier/68/38/24]
//           [--login http://127.0.0.1:9700/] [--accept-friends]   (the last: takes any friendship offered)
// Commands, one per TCP connection (QuireUia send --port 9886 ... works as a client):
//   say TEXT | shout TEXT | whisper TEXT | emote TEXT     local chat
//   im UUID TEXT                                          instant message
//   group create NAME | invite GROUP UUID | accept GROUP (its invitation) | chat GROUP TEXT | notice GROUP SUBJECT | TEXT
//   tplure UUID TEXT | friend UUID                        teleport offer / friendship offer
//   offer UUID                                            offer it the notecard "Access Card" from the visitor's inventory
//   callingcard NAME UUID [key=KEY]                       a calling card named NAME, the visitor its creator (so the card
//                                                         is the visitor's, as a viewer reads one), offered to UUID; with
//                                                         key=, KEY its description, as a viewer's own card for a friend
//                                                         has (that card is KEY's, whoever made it)
//   rez NAME X Y Z [size SX SY SZ] [rot DEG] [texture UUID] [exact]
//                                                         a box with that name at region coordinates (0.5 m by default),
//                                                         turned DEG about the vertical (0: its x axis east, 90 north),
//                                                         every face showing that texture; exact: made in free air and
//                                                         moved there (the region sets a box made into another on top)
//   chest NAME X Y Z                                      a linked set with a touch script in a part "Latch"
//   treasure [NAME] X Y Z                                 a chest (default "Treasure Chest") whose root does nothing on a
//                                                         touch; only its unnamed lid answers ("chest lid touched by ...")
//   nearbox NAME X Y Z                                    a box that answers a touch only from within 5 m ("NAME gives NAME a
//                                                         present"), and says nothing to one from further
//   tipjar [NAME] X Y Z                                   a 0.4 m box (default "Access Tip Jar") that takes money: pay buttons
//                                                         L$10 and L$50 or any amount, left click set to pay, and says "paid N by NAME"
//   forsale NAME X Y Z PRICE                              a 0.4 m box for sale as a copy at that price; everyone may copy it
//   facebox [NAME] X Y Z                                  a 0.5 m box (default name "Access Facebox") whose script says
//                                                         "NAME touched face F st <s, t, 0>" for each touch
//   fixture [NAME] X Y Z                                  the Access fixture (default name "Access Fixture"): a box
//                                                         holding the notecard and a script that obeys the visitor on
//                                                         channel 7 (it must stay within 20 m of the visitor)
//   fmenu UUID | ftext UUID | fperm UUID | fgive UUID     the fixture sends that avatar a script menu (Red, Green,
//                                                         Blue; says "picked X"), a text box ("typed X"), a request
//                                                         to animate it ("permission N") or the notecard
//   embedcard NAME UUID                                   a notecard NAME holding a landmark ("NAME Landmark", its place
//                                                         in the text's second line) and a notecard ("NAME Inner", at the
//                                                         end), full rights, in the viewer's own format, offered to UUID
//   conferenceline UUID TEXT                              TEXT to UUID as a conference's line, as Second Life sends one
//   fmenu12 UUID                                          a script menu of twelve (One ... Ten, Next, Back)
//   fmenu5 UUID                                           a script menu of five (Back, Main, More, Tea, Cake: a paged
//                                                         menu's last page, its top row short)
//   frelay UUID im|say NAME | TEXT                        the fixture passes TEXT on to that avatar under NAME, as a parcel's
//                                                         chat relay does: by llInstantMessage or llRegionSayTo, renamed
//                                                         NAME for it and back after
//   fmenuchat UUID                                        a script menu ("Access Job: ...", OK) whose words the fixture
//                                                         also says to that avatar in chat, as a freight HUD does
//   fdance UUID                                           a dance machine's menu (Waltz, Tango): each pick says
//                                                         "danced X" and sends the menu again
//   heard [N] | events [N] [since S]                      the last N chat lines heard / other things received (script
//                                                         dialogs, permission questions, IMs and offers), as JSON lines
//                                                         with a running number "n"; "since S" keeps those after n=S
//   effects [N] [since S]                                 others' viewer effects received, the same way: a PointAt, a LookAt
//                                                         or a beam ("type"), its source, sender, target, how (a PointAt's
//                                                         or LookAt's kind: 1 or 7 select, 3 or 10 clear), duration and id
//   camera on|off                                         its camera kept at its head (a viewer's is), so the region sends it
//                                                         the LookAts and beams it keeps for those looking from nearby; off: back
//   dreply LABEL                                          answer the newest script dialog: a button, or a text box's text
//   qreply yes|no                                         answer the newest permission question
//   face DEGREES | goto X Y Z                             turn to a heading (0 east, 90 north) / walk to a spot
//   tp REGION X Y Z | fly on|off                        teleport (waits for the arrival) / fly or land
//   sofa [NAME] X Y Z                                     a seat (default "Access Sofa") that renames itself NAME for
//                                                         two while sat on or after a touch, back on standing or the
//                                                         next touch ("NAME renamed to N")
//   cart [NAME] X Y Z                                     a cart to drive seated (default "Walk Cart"): takes the sitter's
//                                                         movement keys, moves on forward and back, turns on left and right
//   kart [NAME] X Y Z [facing DEG] [train SECS] [sound UUID] [throttle STEP] [endx X] [hover 1] [lose N] [start P] [quiet 1] [lift 1|2|3|4]
//                                                         a physical car vehicle (default "Walk Kart") for seated
//                                                         crossings, heading east or DEG (0 east, 90 north); with train,
//                                                         the forward key starts it driving on its own for SECS, keys or
//                                                         not, as a train does; with a sound, it loops it while sat on;
//                                                         with throttle, a throttle train: each forward press opens it
//                                                         STEP% (of 10 m/s), each back press closes it STEP%, on past 0
//                                                         into reverse, each change said ("throttle 35"); with endx, its
//                                                         track ends once it's east of X: "sensor : No further track
//                                                         guide detected", then twice 2 s apart while still moving
//                                                         "no_sensor : No Guide found" (Access's stop at a track's end);
//                                                         lift 1: it flies, held up by itself, Page Up and Page
//                                                         Down (E and C) raising and lowering it at 5 m/s; lift 2:
//                                                         it takes those two and does nothing by them; lift 3: it flies
//                                                         and slides, going on the way it went as it turns or is let go;
//                                                         lift 4: that, turning as slowly to come and go as the
//                                                         blind tester's carpet (a model fitted to her flights);
//                                                         lift 5: a riding horse that flies as hers says it does:
//                                                         on the ground till Page Up is held, then flying (held up
//                                                         by itself, Page Up and Page Down raising and lowering it);
//                                                         both held at once, it stops flying and falls ("landing"),
//                                                         slowly (a quarter of gravity), as hers fell off a cave's floor;
//                                                         said as she sits, in her horse's own words;
//                                                         neutral 1: a car with gears sat on in neutral, Up and Down
//                                                         moving it nothing till Page Up ("Gear 1"), Page Down back
//                                                         ("Neutral");
//                                                         hover 1: shows "Throttle N%" and its speed as floating text;
//                                                         lose N: every Nth press (forward or back) is ignored, as one
//                                                         that never reached the script; start P: the throttle at P%
//                                                         once sat on; quiet 1: the throttle isn't said aloud (its
//                                                         changes always go to the visitor by llOwnerSay)
//   switch X Y Z [CHANNEL] [long]                         a rail switch as the SLRR standard describes one (Sojourn
//                                                         Access's rail switches): a "Switch Stand" whose description is
//                                                         "Walk Junction.N~Main~Walk Halt~North Station~East Yard~N",
//                                                         1.8 m north of X Y, a touch part over it, and two guide rails
//                                                         10 m long running east, the main one 3 m north and the branch 4.2; a
//                                                         touch, or "Main" or "Branch" on CHANNEL (133), sets it (says
//                                                         "switch Main" / "switch Branch"); long: each rail four sections
//                                                         of their own 14 m apart, the branch's parting north to 10 m, its
//                                                         furthest 43 m from the stand (as the Linden railroad's reach on
//                                                         past their stands)
//   rails Z KIND,X,Y,DEG,LEN;...                          guide rails laid as given, all at height Z, for a track
//                                                         (Sojourn Access's rail switches followed along the track):
//                                                         each a 0.5 m square box LEN long along its x axis, facing DEG
//                                                         (0 east, 90 north); KIND G a "Guide", solid, A an "Alternate
//                                                         Guide", phantom (no scripts: they don't change); with
//                                                         " switch CH LAG" after them, a switch's own: all phantom,
//                                                         each with a script that swaps its name LAG seconds after
//                                                         the stand on CH changes (G the main line's, A the branch's),
//                                                         as the Linden railroad's follow their stand by 1 to 3 s
//   stand X Y Z DESC                                      a phantom "Switch Stand" with that description and no script
//   standscript X Y Z DESC                                the same with the switch's script: a touch flips it, "Main" or
//                                                         "Branch" on its channel (DESC's last field) sets it, its
//                                                         rails told (rails ... switch); says "switch Main" / "switch
//                                                         Branch", and "switch ready" once running
//   chan N TEXT                                           TEXT shouted on channel N (a switch's channel, from afar)
//   cleanup                                               take every object it rezzed in this run to its trash
//   derez NAME                                            take every object it rezzed with that name to its trash
//   land show X Y | land divide W S E N | land sell X Y PRICE BUYER_UUID | land pass X Y PRICE HOURS | land tidy
//                                                         the region owner's chores (run as Estate Keeper) for About
//                                                         Land's step: a parcel divided off and sold to one buyer, passes
//                                                         sold on one, and tidy: every parcel not its own reclaimed and
//                                                         the region joined into one again
//   land name X Y NAME | land access X Y on|off            for the test road: a parcel named, a parcel's access list used
//                                                         (on, nobody on it: only its owner may enter, others meet ban lines);
//                                                         refused for a parcel over 4096 square metres (the region's own)
//   land build X Y everyone|group GROUP_UUID|none [RETURN_MINUTES]
//                                                         for the rez land step: who may build on a fixture's parcel (About
//                                                         Land's Create Objects for everyone, for its group, the group set
//                                                         to that one, or only its owner), and its objects' auto return;
//                                                         refused for the region's own parcel, as name and access are
//   estate manager add|remove UUID | estate unban UUID     the estate owner's (Estate Keeper's) for the estate step
//   point UUID | point clear | point UUID as SOURCE       select a thing as the official viewer does on a right click:
//                                                         a PointAt and a LookAt of type select at it (clear: let go);
//                                                         as SOURCE: both claiming another avatar sent them
//   beam UUID                                             a building beam at it (as texturing a selection sends)
//   animate NAME | animate stop NAME                      play or stop one of Second Life's own animations (dance1...)
//   dancer [NAME] X Y Z [hud]                             a dance machine (default "Access Dance Machine"): asks an avatar
//                                                         to animate them and plays its dances on them (LoopA, LoopB) on
//                                                         the visitor's word (dancetell); hud: worn on a HUD point, as a
//                                                         partner's couples' dance HUD, which nobody else sees
//   dancetell NAME | ask UUID [ANIM] | play ANIM | stop   that dancer: ask UUID and play ANIM once allowed ("NAME
//                                                         allowed" without one); the next dance (the one before stopped
//                                                         first, as a playlist goes on); stop. Each says "NAME playing
//                                                         ANIM", "NAME stopped ANIM", or "NAME not allowed" when it may
//                                                         not animate them
//   danceball [NAME] X Y Z                                a dance ball (default "Access Dance Ball") that dances whoever
//                                                         sits on it (LoopA in place of the sit), as clubs' do
//   pos | whereis | quit                                  "REGION <x, y, z> heading DEG" (as the region has it)
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;
using LibreMetaverse.Packets;

static class Program
{
    const int FixtureChannel = 7;
    const string CardName = "Access Card";
    const string CardText = "Access Card\n\nA notecard from the Access Visitor, for Sojourn Access's checks.\nIts second line.\n";

    static GridClient client;
    static readonly ConcurrentDictionary<UUID, bool> joinedGroupChats = new();
    static readonly ConcurrentDictionary<UUID, UUID> groupInvites = new();   // a group's invitation waiting: its IM session
    static readonly List<string> heard = new(), events = new(), effects = new();
    static int counter;
    static ScriptDialogEventArgs lastDialog;
    static ScriptQuestionEventArgs lastQuestion;
    static readonly List<uint> rezzed = new();
    static readonly Dictionary<uint, string> named = new();   // what we named the objects we rezzed, for derez NAME
    static InventoryItem card;

    static string Opt(List<string> a, string name, string dflt)
    {
        int i = a.IndexOf(name);
        return i >= 0 && i + 1 < a.Count ? a[i + 1] : dflt;
    }

    static async Task<int> Main(string[] argv)
    {
        var a = argv.ToList();
        int port = int.Parse(Opt(a, "--port", "9886"));
        var first = Opt(a, "--first", "Access");
        var last = Opt(a, "--last", "Visitor");
        var pw = Opt(a, "--password", "sojourn-local");
        var start = Opt(a, "--start", "Atelier/68/38/24").Split('/');
        var login = Opt(a, "--login", "http://127.0.0.1:9700/");

        client = new GridClient();
        var lp = client.Network.DefaultLoginParams(first, last, pw, "AccessVisitor", "1.0");
        lp.URI = login;
        lp.Start = NetworkManager.StartLocation(start[0], int.Parse(start[1]), int.Parse(start[2]), int.Parse(start[3]));
        Hook();
        // --accept-friends: a friend for the test's friends-online-at-login check, taking any friendship offered
        if (a.Contains("--accept-friends"))
            client.Friends.FriendshipOffered += (s, e) => client.Friends.AcceptFriendship(e.AgentID, e.SessionID);
        if (!await client.Network.LoginAsync(lp, CancellationToken.None))
        {
            Console.WriteLine("login failed: " + client.Network.LoginMessage);
            return 1;
        }
        Console.WriteLine($"logged in as {client.Self.Name} {client.Self.AgentID} at {client.Network.CurrentSim?.Name} {client.Self.SimPosition}");

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var quit = new CancellationTokenSource();
        while (!quit.IsCancellationRequested)
        {
            using var c = await listener.AcceptTcpClientAsync();
            var s = c.GetStream();
            var line = await new StreamReader(s, Encoding.UTF8).ReadLineAsync() ?? "";
            string reply;
            try { reply = await Command(line.Trim(), quit); }
            catch (Exception e) { reply = "ERR " + e.Message; }
            Console.WriteLine($"> {line.Trim()}\n< {reply}");
            var b = Encoding.UTF8.GetBytes(reply + "\n");
            await s.WriteAsync(b);
        }
        // (the default is a wait of 5 s for a LogoutReply, which OpenSim closes the circuit without sending)
        client.Settings.Timing.LogoutTimeout = 1000;
        await client.Network.LogoutAsync(CancellationToken.None);
        return 0;
    }

    // ---- what arrives ----

    static string J(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "").Replace("\t", "\\t") + "\"";

    static void Keep(List<string> into, string kind, string fields)
    {
        lock (into)
        {
            var line = $"{{\"n\":{Interlocked.Increment(ref counter)},\"t\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()},\"kind\":{J(kind)},{fields}}}";
            into.Add(line);
            if (into.Count > 500) into.RemoveAt(0);
            Console.WriteLine(line);
        }
    }

    static void Hook()
    {
        client.Self.ChatFromSimulator += (s, e) =>
        {
            if (e.Type == ChatType.StartTyping || e.Type == ChatType.StopTyping || e.Type == ChatType.Debug) return;
            if (string.IsNullOrEmpty(e.Message)) return;
            Keep(heard, "chat", $"\"type\":{J(e.Type.ToString())},\"source\":{J(e.SourceType.ToString())},\"from\":{J(e.FromName)}," +
                $"\"id\":{J(e.SourceID.ToString())},\"msg\":{J(e.Message)}");
        };
        client.Self.IM += (s, e) =>
        {
            var im = e.IM;
            if (im.Dialog == InstantMessageDialog.StartTyping || im.Dialog == InstantMessageDialog.StopTyping) return;
            if (im.Dialog == InstantMessageDialog.GroupInvitation) groupInvites[im.FromAgentID] = im.IMSessionID;
            Keep(events, "im", $"\"dialog\":{J(im.Dialog.ToString())},\"from\":{J(im.FromAgentName)},\"id\":{J(im.FromAgentID.ToString())}," +
                $"\"msg\":{J(im.Message)}");
        };
        client.Self.ScriptDialog += (s, e) =>
        {
            lastDialog = e;
            Keep(events, "dialog", $"\"object\":{J(e.ObjectName)},\"objectId\":{J(e.ObjectID.ToString())},\"channel\":{e.Channel}," +
                $"\"msg\":{J(e.Message)},\"buttons\":[{string.Join(",", e.ButtonLabels.Select(J))}]");
        };
        client.Self.ScriptQuestion += (s, e) =>
        {
            lastQuestion = e;
            Keep(events, "question", $"\"object\":{J(e.ObjectName)},\"owner\":{J(e.ObjectOwnerName)},\"taskId\":{J(e.TaskID.ToString())}," +
                $"\"perms\":{(int)e.Questions},\"names\":{J(e.Questions.ToString())}");
        };
        // the region's alerts (an estate's message to the region, a restart's countdown)
        client.Self.AlertMessage += (s, e) => Keep(events, "alert", $"\"msg\":{J(e.Message)}");
        // Offers stay unanswered (declined when they time out); the IM above has logged them
        client.Inventory.InventoryObjectOffered += (s, e) => e.Accept = false;
        // others' viewer effects (a PointAt, a LookAt, a beam), apart from the events so a beam each second doesn't
        // crowd them out: what Sojourn Access's Point at sends, as other viewers receive it
        client.Network.RegisterCallback(PacketType.ViewerEffect, (s, e) =>
        {
            foreach (var b in ((ViewerEffectPacket)e.Packet).Effect)
            {
                var kind = b.Type switch { 7 => "beam", 13 => "edit", 14 => "lookat", 15 => "pointat", _ => null };
                if (kind == null || b.TypeData is not { Length: >= 56 } d) continue;
                var source = new UUID(d, 0);
                if (source == client.Self.AgentID) continue;
                Keep(effects, "effect", $"\"type\":{J(kind)},\"source\":{J(source.ToString())},\"sender\":{J(b.AgentID.ToString())}," +
                    $"\"target\":{J(new UUID(d, 16).ToString())},\"how\":{(d.Length == 57 ? d[56] : -1)}," +
                    $"\"duration\":{b.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"id\":{J(b.ID.ToString())}");
            }
        }, false);
    }

    static string Recent(List<string> from, string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int since = -1;
        int si = parts.IndexOf("since");
        if (si >= 0 && si + 1 < parts.Count) { since = int.Parse(parts[si + 1]); parts.RemoveRange(si, 2); }
        int n = parts.Count > 0 ? int.Parse(parts[0]) : 20;
        lock (from)
        {
            var lines = from.Where(l => since < 0 || int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > since).ToList();
            return lines.Count == 0 ? "none" : string.Join("\n", lines.Skip(Math.Max(0, lines.Count - n)));
        }
    }

    // ---- commands ----

    static (string head, string rest) Split(string s)
    {
        int i = s.IndexOf(' ');
        return i < 0 ? (s, "") : (s.Substring(0, i), s.Substring(i + 1).Trim());
    }

    static async Task<string> Command(string line, CancellationTokenSource quit)
    {
        var (verb, rest) = Split(line);
        switch (verb)
        {
            case "say": client.Self.Chat(rest, 0, ChatType.Normal); return "ok";
            case "shout": client.Self.Chat(rest, 0, ChatType.Shout); return "ok";
            case "chan":
            {
                var cw = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (cw.Length < 2 || !int.TryParse(cw[0], out var ch)) return "ERR chan N TEXT";
                client.Self.Chat(cw[1], ch, ChatType.Shout);
                return "ok";
            }
            case "whisper": client.Self.Chat(rest, 0, ChatType.Whisper); return "ok";
            case "emote": client.Self.Chat("/me " + rest, 0, ChatType.Normal); return "ok";
            // a line on a channel (a script's listen): "sayon 7134 release"
            case "sayon" when rest.Split(' ', 2) is [var ch, var said] && int.TryParse(ch, out var channel):
                client.Self.Chat(said, channel, ChatType.Normal); return "ok";
            case "im":
                {
                    var (to, text) = Split(rest);
                    client.Self.InstantMessage(UUID.Parse(to), text);
                    return "ok";
                }
            case "tplure":
                {
                    var (to, text) = Split(rest);
                    client.Self.SendTeleportLure(UUID.Parse(to), text);
                    return "ok";
                }
            case "friend": client.Friends.OfferFriendship(UUID.Parse(rest)); return "ok";
            case "offer":
                {
                    var item = await Card();
                    client.Inventory.GiveItem(item.UUID, item.Name, AssetType.Notecard, UUID.Parse(rest), false);
                    return "offered " + item.Name;
                }
            case "callingcard":
                {
                    var cw = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                    var cdesc = "";
                    if (cw.Count > 0 && cw[^1].StartsWith("key=")) { cdesc = cw[^1][4..]; cw.RemoveAt(cw.Count - 1); }
                    if (cw.Count < 2 || !UUID.TryParse(cw[^1], out var to)) return "ERR callingcard NAME UUID [key=KEY]";
                    var cname = string.Join(' ', cw[..^1]);
                    var cc = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.CallingCard), cname, cdesc,
                        AssetType.CallingCard, UUID.Zero, InventoryType.CallingCard, PermissionMask.All);
                    if (cc == null) return "ERR couldn't create the calling card";
                    client.Inventory.GiveItem(cc.UUID, cc.Name, AssetType.CallingCard, to, false);
                    return $"offered {cc.Name} created by {cc.CreatorID}, its description '{cc.Description}'";
                }
            case "embedcard": return await EmbedCard(rest);
            case "nocopycard": return await NoCopyCard(rest);
            case "nomodcard": return await NoModCard(rest);
            // a line of a conference as SL's event queue sends one: dialog 0, the session not the pair's. The session is the
            // visitor's own id, so a reply into it (a session's message, addressed to the session's id) reaches the visitor;
            // the packet by hand, as LibreMetaverse's InstantMessage turns that session into the pair's
            case "conferenceline":
                {
                    var words = rest.Split(' ', 2);
                    var packet = new ImprovedInstantMessagePacket();
                    packet.AgentData.AgentID = client.Self.AgentID;
                    packet.AgentData.SessionID = client.Self.SessionID;
                    packet.MessageBlock.Dialog = (byte)InstantMessageDialog.MessageFromAgent;
                    packet.MessageBlock.FromAgentName = Utils.StringToBytes(client.Self.Name);
                    packet.MessageBlock.ID = client.Self.AgentID;
                    packet.MessageBlock.ToAgentID = UUID.Parse(words[0]);
                    packet.MessageBlock.Message = Utils.StringToBytes(words[1]);
                    packet.MessageBlock.BinaryBucket = Encoding.UTF8.GetBytes("Visitor's Conference\0");
                    packet.MessageBlock.RegionID = client.Network.CurrentSim.ID;
                    client.Network.SendPacket(packet);
                    return "ok";
                }
            case "point": return Point(rest);
            case "beam":
                client.Self.BeamEffect(client.Self.AgentID, UUID.Parse(rest), Vector3d.Zero, new Color4(1f, 1f, 1f, 1f), 1f, UUID.Random());
                return "ok";
            case "animate":
                {
                    bool stop = rest.StartsWith("stop ");
                    var name = (stop ? rest[5..] : rest).Trim().ToUpperInvariant();
                    var f = typeof(Animations).GetField(name);
                    if (f?.GetValue(null) is not UUID anim) return $"ERR no animation {name}";
                    if (stop) client.Self.AnimationStop(anim, true); else client.Self.AnimationStart(anim, true);
                    return $"{(stop ? "stopped" : "playing")} {name.ToLowerInvariant()} {anim}";
                }
            case "pos": case "whereis":
                {
                    client.Self.SimRotation.GetEulerAngles(out _, out _, out var yaw);
                    return $"{client.Network.CurrentSim?.Name} {client.Self.SimPosition} heading {Math.Round(yaw * 180 / Math.PI)}";
                }
            case "faces":   // which way someone standing here faces as this avatar sees them (a compass bearing)
                {
                    if (client.Network.CurrentSim?.ObjectsAvatars.Values.FirstOrDefault(a => a?.Name == rest) is not { } who) return "not here";
                    who.Rotation.GetEulerAngles(out _, out _, out var yaw);
                    return Math.Round((450 - yaw * 180 / Math.PI) % 360).ToString();
                }
            case "quit": quit.Cancel(); return "bye";
            case "group": return await Group(rest);
            case "rez": return await Rez(rest);
            case "boxes": return await Boxes(rest);
            case "media": return await Media(rest);
            case "mediaurl": return await MediaUrl(rest);
            case "descr": return Descr(rest);
            case "rights":
                {
                    var (who, onoff) = Split(rest);
                    client.Friends.GrantRights(UUID.Parse(who), onoff == "on" ? FriendRights.CanSeeOnline | FriendRights.CanModifyObjects : onoff == "map" ? FriendRights.CanSeeOnline | FriendRights.CanSeeOnMap : FriendRights.CanSeeOnline);
                    return "ok";
                }
            case "rightsof":   // what a friend lets this bot do, and what it lets them: "has 3 gives 1" (FriendRights bits)
                {
                    if (!client.Friends.FriendList.TryGetValue(UUID.Parse(rest.Trim()), out var f)) return "not a friend";
                    return $"has {(int)f.MyFriendRights} gives {(int)f.TheirFriendRights}";
                }
            case "pet": return await Pet(rest);
            case "unpet": return Unpet(rest);
            case "whoops": return await Whoops(rest);
            case "chest": return await Chest(rest);
            case "treasure": return await Treasure(rest);
            case "nearbox": return await NearBox(rest);
            case "tipjar": return await TipJar(rest);
            case "forsale": return await ForSale(rest);
            case "fixture": return await Fixture(rest);
            case "facebox": return await Facebox(rest);
            case "sofa": return await Sofa(rest);
            case "ball": return await Ball(rest);
            case "dancer": return await Dancer(rest);
            case "dancetell":
                {
                    int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
                    if (bar < 0) return "ERR dancetell NAME | ask UUID ANIM | play ANIM | stop";
                    client.Self.Chat($"dancer|{rest[..bar]}|{rest[(bar + 3)..]}", FixtureChannel, ChatType.Normal);
                    return "ok";
                }
            case "danceball": return await DanceBall(rest);
            case "sled": return await Sled(rest);
            case "portal": return await Portal(rest);
            case "portaltell":
                {
                    int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
                    if (bar < 0) return "ERR portaltell NAME | vd | solid | off | on";
                    client.Self.Chat($"portal|{rest[..bar]}|{rest[(bar + 3)..]}", FixtureChannel, ChatType.Normal);
                    return "ok";
                }
            case "sit": return await SitOn(rest);
            case "unsit": client.Self.Stand(); return "standing";
            case "cart": return await Cart(rest);
            case "kart": return await Kart(rest);
            case "switch": return await Switch(rest);
            case "rails": return await Rails(rest);
            case "stand": return await Stand(rest);
            case "standscript": return await Stand(rest, scripted: true);
            case "fmenu": return Tell("menu", rest);
            case "fmenu12": return Tell("menu12", rest);
            case "fmenu5": return Tell("menu5", rest);
            case "fmenuchat": return Tell("menuchat", rest);
            case "frelay":
                {
                    var m = Regex.Match(rest, @"^(\S+) (im|say) (.+?) \| (.*)$");
                    if (!m.Success || !UUID.TryParse(m.Groups[1].Value, out var to)) return "ERR frelay UUID im|say NAME | TEXT";
                    client.Self.Chat($"relay|{to}|{m.Groups[2].Value}|{m.Groups[3].Value}|{m.Groups[4].Value}", FixtureChannel, ChatType.Normal);
                    return "ok";
                }
            case "fdance": return Tell("dance", rest);
            case "ftext": return Tell("text", rest);
            case "fperm": return Tell("perm", rest);
            case "fgive": return Tell("give", rest);
            case "heard": return Recent(heard, rest);
            case "events": return Recent(events, rest);
            case "effects": return Recent(effects, rest);
            case "dreply":
                {
                    var d = lastDialog;
                    if (d == null) return "ERR no dialog yet";
                    int idx = Math.Max(0, d.ButtonLabels.IndexOf(rest));
                    client.Self.ReplyToScriptDialog(d.Channel, idx, rest, d.ObjectID);
                    return $"replied {rest} to {d.ObjectName} on {d.Channel}";
                }
            case "qreply":
                {
                    var q = lastQuestion;
                    if (q == null) return "ERR no question yet";
                    client.Self.ScriptQuestionReply(q.Simulator, q.ItemID, q.TaskID, rest == "yes" ? q.Questions : ScriptPermission.None);
                    return $"answered {rest} to {q.ObjectName}";
                }
            case "face":
                {
                    var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(double.Parse(rest) * Math.PI / 180));
                    client.Self.Movement.BodyRotation = rot;
                    client.Self.Movement.HeadRotation = rot;
                    client.Self.Movement.SendUpdate(true);
                    return "ok";
                }
            case "goto":
                {
                    var p = rest.Split(' ').Select(float.Parse).ToArray();
                    client.Self.AutoPilotLocal((int)p[0], (int)p[1], p.Length > 2 ? p[2] : client.Self.SimPosition.Z);
                    return "walking";
                }
            case "tp":
                {
                    // tp REGION X Y Z (the region's name may have spaces: the last three words are the place)
                    var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (w.Length < 4) return "ERR tp REGION X Y Z";
                    var region = string.Join(" ", w[..^3]);
                    var at = new Vector3(float.Parse(w[^3]), float.Parse(w[^2]), float.Parse(w[^1]));
                    var from = client.Network.CurrentSim;
                    bool ok = await client.Self.TeleportAsync(region, at);
                    // LibreMetaverse reports a local teleport failed now and then as it arrives (the app's
                    // AgentSession.TeleportAsync has the same check): there within 3 s, it arrived
                    if (!ok && string.Equals(from?.Name, region, StringComparison.OrdinalIgnoreCase))
                        for (int i = 0; i < 30 && !ok; i++)
                        {
                            ok = ReferenceEquals(client.Network.CurrentSim, from)
                                && Vector2.Distance(new Vector2(client.Self.SimPosition.X, client.Self.SimPosition.Y), new Vector2(at.X, at.Y)) < 5;
                            if (!ok) await Task.Delay(100);
                        }
                    if (!ok) return $"ERR the teleport failed ({client.Self.TeleportMessage})";
                    // to another region: the position is the old region's until the new one's movement completes
                    for (int i = 0; i < 100 && !ReferenceEquals(client.Network.CurrentSim, from) && client.Network.CurrentSim is { AgentMovementComplete: false }; i++)
                        await Task.Delay(100);
                    return $"arrived {client.Network.CurrentSim?.Name} {client.Self.SimPosition}";
                }
            case "camera": return Camera(rest.Trim() == "on");
            case "fly":
                client.Self.Fly(rest.Trim() != "off");
                return "ok";
            case "cleanup": return Cleanup();
            case "derez": return Derez(rest);
            case "land": return await Land(rest);
            case "estate": return Estate(rest);
            default: return "ERR unknown command";
        }
    }

    // ---- land, as the region's owner ----

    static int parcelAsks = 1000;

    /// <summary>The parcel at a point, as the region answers this ask (its own sequence id echoed back) and holding the
    /// point's cell: not an update sent meanwhile, nor a big parcel whose box merely covers the point (on a lagging grid
    /// that once put the test road's access list on Atelier East's whole parcel, 2026-12-13).</summary>
    static async Task<Parcel> ParcelAt(float x, float y)
    {
        var sim = client.Network.CurrentSim;
        int seq = Interlocked.Increment(ref parcelAsks);
        int cell = Math.Clamp((int)(y / 4), 0, 63) * 64 + Math.Clamp((int)(x / 4), 0, 63);
        var got = new TaskCompletionSource<Parcel>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<ParcelPropertiesEventArgs> h = (_, e) =>
        {
            if (e.Simulator == sim && e.SequenceID == seq && e.Parcel is { } p
                && (p.Bitmap is not { Length: 512 } bm || (bm[cell >> 3] >> (cell & 7) & 1) != 0)) got.TrySetResult(p);
        };
        client.Parcels.ParcelProperties += h;
        try
        {
            client.Parcels.RequestParcelProperties(sim, y + 1, x + 1, y - 1, x - 1, seq, false);
            return await Task.WhenAny(got.Task, Task.Delay(8000)) == got.Task ? got.Task.Result : null;
        }
        finally { client.Parcels.ParcelProperties -= h; }
    }

    static string ParcelWords(Parcel p) =>
        $"parcel {p.LocalID} owner {p.OwnerID} area {p.Area} sale {((p.Flags & ParcelFlags.ForSale) != 0 ? p.SalePrice.ToString() : "no")} name {p.Name}";

    static async Task<string> Land(string rest)
    {
        var (sub, args) = Split(rest);
        var a = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float F(int i) => float.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture);
        var sim = client.Network.CurrentSim;
        switch (sub)
        {
            case "show":
            {
                var p = await ParcelAt(F(0), F(1));
                return p == null ? "ERR the region didn't describe it" : ParcelWords(p);
            }
            case "divide":
            {
                client.Parcels.ParcelSubdivide(sim, F(0), F(1), F(2), F(3));
                await Task.Delay(2500);
                var p = await ParcelAt((F(0) + F(2)) / 2, (F(1) + F(3)) / 2);
                return p == null ? "ERR the region didn't describe it" : ParcelWords(p);
            }
            case "sell" or "pass":
            {
                var p = await ParcelAt(F(0), F(1));
                if (p == null) return "ERR the region didn't describe it";
                if (sub == "sell")
                {
                    p.Flags |= ParcelFlags.ForSale;
                    p.SalePrice = int.Parse(a[2]);
                    p.AuthBuyerID = UUID.Parse(a[3]);
                }
                else
                {
                    p.Flags |= ParcelFlags.UsePassList;
                    p.PassPrice = int.Parse(a[2]);
                    p.PassHours = F(3);
                }
                p.Update(client, sim, false);
                await Task.Delay(1500);
                var after = await ParcelAt(F(0), F(1));
                return after == null ? "ERR the region didn't describe it" : ParcelWords(after);
            }
            case "build":
            {
                var p = await ParcelAt(F(0), F(1));
                if (p == null) return "ERR the region didn't describe it";
                if (p.Area > 4096) return $"ERR not a fixture's parcel: {ParcelWords(p)}";
                var who = a.Length > 2 ? a[2] : "";
                p.Flags &= ~(ParcelFlags.CreateObjects | ParcelFlags.CreateGroupObjects);
                int more = 3;
                if (who == "everyone") p.Flags |= ParcelFlags.CreateObjects;
                else if (who == "group" && a.Length > 3 && UUID.TryParse(a[3], out var group)) { p.Flags |= ParcelFlags.CreateGroupObjects; p.GroupID = group; more = 4; }
                else if (who != "none") return "ERR land build X Y everyone|group GROUP_UUID|none [RETURN_MINUTES]";
                if (a.Length > more && int.TryParse(a[more], out var minutes)) p.OtherCleanTime = minutes;
                p.Update(client, sim, false);
                await Task.Delay(1500);
                var after = await ParcelAt(F(0), F(1));
                return after == null ? "ERR the region didn't describe it"
                    : ParcelWords(after) + $" flags 0x{(uint)after.Flags:x8} group {after.GroupID} return {after.OtherCleanTime}";
            }
            case "name" or "access":
            {
                var p = await ParcelAt(F(0), F(1));
                if (p == null) return "ERR the region didn't describe it";
                // (a fixture's parcel, never the region's own: a test that meant a small one and got the big one would
                // shut every other test out of the region)
                if (p.Area > 4096) return $"ERR not a fixture's parcel: {ParcelWords(p)}";
                if (sub == "name") p.Name = string.Join(" ", a.Skip(2));
                else if (a.Length > 2 && a[2] == "on") p.Flags |= ParcelFlags.UseAccessList;
                else p.Flags &= ~ParcelFlags.UseAccessList;
                p.Update(client, sim, false);
                await Task.Delay(1500);
                var after = await ParcelAt(F(0), F(1));
                return after == null ? "ERR the region didn't describe it" : ParcelWords(after) + $" flags 0x{(uint)after.Flags:x8}";
            }
            case "tidy":
            {
                // a fresh login's list of the region's parcels is the region's as it is now
                using (var cts = new CancellationTokenSource(15000))
                    try { await client.Parcels.RequestAllSimParcelsAsync(sim, cts.Token); } catch (OperationCanceledException) { }
                var parcels = sim.Parcels.Values.ToList();
                int reclaimed = 0;
                foreach (var p in parcels.Where(p => p.OwnerID != client.Self.AgentID))
                {
                    client.Parcels.Reclaim(sim, p.LocalID);
                    reclaimed++;
                }
                if (reclaimed > 0) await Task.Delay(2500);
                if (parcels.Count > 1)
                {
                    client.Parcels.ParcelJoin(sim, 0, 0, sim.SizeX, sim.SizeY);
                    await Task.Delay(3000);
                }
                var whole = await ParcelAt(sim.SizeX / 2f, sim.SizeY / 2f);
                return $"tidied: {parcels.Count} parcels, {reclaimed} reclaimed; now {(whole == null ? "not known" : ParcelWords(whole))}";
            }
        }
        return "ERR land show|divide|sell|pass|tidy|name|access|build";
    }

    /// <summary>The estate owner's chores (as Estate Keeper) for the estate step: someone made a manager or not, a ban
    /// lifted. The region applies estate changes a moment later; the test reads them back through the app.</summary>
    static string Estate(string rest)
    {
        var a = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length >= 3 && a[0] == "manager" && UUID.TryParse(a[2], out var who))
        {
            if (a[1] == "add") client.Estate.AddEstateManager(who, false);
            else if (a[1] == "remove") client.Estate.RemoveEstateManager(who, false);
            else return "ERR estate manager add|remove UUID";
            return "ok";
        }
        if (a.Length >= 2 && a[0] == "unban" && UUID.TryParse(a[1], out var banned)) { client.Estate.UnbanUser(banned, false); return "ok"; }
        return "ERR estate manager add|remove UUID | estate unban UUID";
    }

    static string Tell(string what, string who)
    {
        if (!UUID.TryParse(who, out var id)) return "ERR f" + what + " UUID";
        client.Self.Chat(what + " " + id, FixtureChannel, ChatType.Normal);
        return "ok";
    }

    static async Task<string> Group(string rest)
    {
        var (sub, args) = Split(rest);
        switch (sub)
        {
            case "create":
                {
                    var done = new TaskCompletionSource<string>();
                    EventHandler<GroupCreatedReplyEventArgs> h = (s, e) =>
                        done.TrySetResult(e.Success ? e.GroupID.ToString() : "ERR " + e.Message);
                    client.Groups.GroupCreatedReply += h;
                    var g = new LibreMetaverse.Group { Name = args, Charter = "Quire test group", OpenEnrollment = false, ShowInList = false };
                    client.Groups.RequestCreateGroup(g);
                    var r = await Task.WhenAny(done.Task, Task.Delay(15000));
                    client.Groups.GroupCreatedReply -= h;
                    return r == done.Task ? done.Task.Result : "ERR timeout";
                }
            case "invite":
                {
                    var (group, who) = Split(args);
                    client.Groups.Invite(UUID.Parse(group), new List<UUID> { UUID.Zero }, UUID.Parse(who));
                    return "ok";
                }
            case "chat":
                {
                    var (group, text) = Split(args);
                    var id = UUID.Parse(group);
                    if (!joinedGroupChats.ContainsKey(id))
                    {
                        var joined = new TaskCompletionSource<bool>();
                        EventHandler<GroupChatJoinedEventArgs> h = (s, e) => { if (e.SessionID == id) joined.TrySetResult(e.Success); };
                        client.Self.GroupChatJoined += h;
                        client.Self.RequestJoinGroupChat(id);
                        await Task.WhenAny(joined.Task, Task.Delay(10000));
                        client.Self.GroupChatJoined -= h;
                        joinedGroupChats[id] = true;
                    }
                    client.Self.InstantMessageGroup(id, text);
                    return "ok";
                }
            case "notice":
                {
                    var (group, body) = Split(args);
                    int bar = body.IndexOf(" | ");
                    var subject = bar < 0 ? body : body.Substring(0, bar);
                    var text = bar < 0 ? "" : body.Substring(bar + 3);
                    client.Groups.SendGroupNotice(UUID.Parse(group), new GroupNotice { Subject = subject, Message = text, OwnerID = client.Self.AgentID });
                    return "ok";
                }
            case "accept":
                {
                    // the group's invitation, waited for up to 15 s, accepted (the invite's IM names the group as its sender)
                    var id = UUID.Parse(args.Trim());
                    for (int i = 0; i < 60 && !groupInvites.ContainsKey(id); i++) await Task.Delay(250);
                    if (!groupInvites.TryRemove(id, out var session)) return "ERR no invitation";
                    client.Self.GroupInviteRespond(id, session, true);
                    return "ok";
                }
            default: return "ERR group create|invite|accept|chat|notice";
        }
    }

    // ---- objects ----

    static (string name, Vector3 pos)? NameAndPos(string rest, string dfltName)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return null;
        var name = parts.Length > 3 ? string.Join(" ", parts.Take(parts.Length - 3)) : dfltName;
        if (name == null) return null;
        return (name, new Vector3(float.Parse(parts[^3]), float.Parse(parts[^2]), float.Parse(parts[^1])));
    }

    static async Task<string> Rez(string rest)
    {
        // rez NAME X Y Z [size SX SY SZ] [rot DEG] [texture UUID]: a box, half a metre by default; the options after the
        // place, in any order
        const string usage = "ERR rez NAME X Y Z [size SX SY SZ] [rot DEG] [texture UUID] [exact]";
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int opts = w.FindIndex(t => t is "size" or "rot" or "texture" or "exact");
        var o = opts < 0 ? new List<string>() : w.GetRange(opts, w.Count - opts);
        if (opts >= 0) w.RemoveRange(opts, w.Count - opts);
        var scale = new Vector3(0.5f);
        float rot = 0;
        UUID texture = UUID.Zero;
        bool exact = false;
        try
        {
            for (int i = 0; i < o.Count;)
                switch (o[i])
                {
                    case "size": scale = new Vector3(float.Parse(o[i + 1]), float.Parse(o[i + 2]), float.Parse(o[i + 3])); i += 4; break;
                    case "rot": rot = float.Parse(o[i + 1]); i += 2; break;
                    case "texture": texture = UUID.Parse(o[i + 1]); i += 2; break;
                    case "exact": exact = true; i += 1; break;
                    default: return usage;
                }
        }
        catch (Exception) { return usage; }
        if (NameAndPos(string.Join(" ", w), null) is not var (name, pos)) return usage;
        // exact: made in free air 30 m up and moved into place, as the region sets a box made into another on top of it
        var prim = await RezBox(exact ? pos + new Vector3(0, 0, 30) : pos, scale);
        if (prim == null) return "ERR no object came back";
        var sim = client.Network.CurrentSim;
        Named(prim.LocalID, name);
        if (exact) client.Objects.SetPosition(sim, prim.LocalID, pos);
        if (rot != 0) client.Objects.SetRotation(sim, prim.LocalID, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rot * MathF.PI / 180));
        if (texture != UUID.Zero) client.Objects.SetTextures(sim, prim.LocalID, new Primitive.TextureEntry(texture));
        client.Objects.DeselectObject(sim, prim.LocalID);
        return $"rezzed {name} local {prim.LocalID} id {prim.ID}";
    }

    /// <summary>media NAME X Y Z URL [URL...]: a thin box like a screen, its faces 1, 2... showing those pages (media on a prim).</summary>
    static async Task<string> Media(string rest)
    {
        int at = rest.IndexOf(" http", StringComparison.Ordinal);
        if (at < 0 || NameAndPos(rest[..at], null) is not var (name, pos)) return "ERR media NAME X Y Z URL [URL...]";
        var prim = await RezBox(pos, new Vector3(2, 0.1f, 1));
        if (prim == null) return "ERR no object came back";
        Named(prim.LocalID, name);
        client.Objects.DeselectObject(client.Network.CurrentSim, prim.LocalID);
        await Task.Delay(500);
        await Shows(prim.ID, rest[at..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return $"rezzed {name} local {prim.LocalID} id {prim.ID}";
    }

    /// <summary>mediaurl ID URL [URL...]: what its faces show from now on.</summary>
    static async Task<string> MediaUrl(string rest)
    {
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 2) return "ERR mediaurl ID URL [URL...]";
        await Shows(UUID.Parse(w[0]), w[1..]);
        return "ok";
    }

    static Task Shows(UUID id, string[] urls) => client.Objects.UpdateObjectMediaAsync(id,
        new MediaEntry[] { null }.Concat(urls.Select(u => new MediaEntry
        {
            CurrentURL = u, HomeURL = u, AutoPlay = true, InteractPermissions = MediaPermission.All, ControlPermissions = MediaPermission.All,
        })).ToArray(), client.Network.CurrentSim, CancellationToken.None);

    /// <summary>boxes NAME N X Y Z: N small boxes side by side from there, all called NAME (derez NAME takes them all).</summary>
    static async Task<string> Boxes(string rest)
    {
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 5 || !int.TryParse(w[^4], out int n)) return "ERR boxes NAME N X Y Z";
        var name = string.Join(" ", w[..^4]);
        var at = new Vector3(float.Parse(w[^3]), float.Parse(w[^2]), float.Parse(w[^1]));
        for (int i = 0; i < n; i++)
        {
            var prim = await RezBox(at + new Vector3(i % 10 * 0.3f, i / 10 * 0.3f, 0), new Vector3(0.2f));
            if (prim == null) return $"ERR box {i} didn't come back";
            Named(prim.LocalID, name);
            client.Objects.DeselectObject(client.Network.CurrentSim, prim.LocalID);
        }
        return $"rezzed {n} of {name}";
    }

    /// <summary>descr NAME | WORDS: what a thing it rezzed says about itself.</summary>
    static string Descr(string rest)
    {
        int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
        if (bar < 0) return "ERR descr NAME | WORDS";
        var name = rest[..bar];
        uint[] ids;
        lock (rezzed) ids = named.Where(kv => kv.Value == name).Select(kv => kv.Key).ToArray();
        foreach (var id in ids) client.Objects.SetDescription(client.Network.CurrentSim, id, rest[(bar + 3)..]);
        return $"described {ids.Length}";
    }

    /// <summary>pet NAME X Y Z: a box with a touch script (and a money event), worn on the left shoulder: something
    /// someone wears, for the tester to find and touch. unpet NAME takes it off.</summary>
    static async Task<string> Pet(string rest)
    {
        if (NameAndPos(rest, "Access Pet") is not var (name, pos)) return "ERR pet [NAME] X Y Z";
        var box = await RezBox(pos, new Vector3(0.2f));
        if (box == null) return "ERR the pet didn't come back";
        Named(box.LocalID, name);
        var script = await UploadScript("Pet touch",
            "default { state_entry() { llSay(0, \"pet ready\"); } touch_start(integer n) { llSay(0, \"pet touched by \" + llDetectedName(0)); } money(key who, integer n) { } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        if (!await Heard("pet ready", mark)) return $"ERR pet {name}: its script didn't say it was ready";
        client.Objects.DeselectObject(client.Network.CurrentSim, box.LocalID);
        client.Objects.AttachObject(client.Network.CurrentSim, box.LocalID, AttachmentPoint.LeftShoulder, Quaternion.Identity);
        await Task.Delay(1500);
        return $"pet {name} id {box.ID} local {box.LocalID}";
    }

    static Timer camTimer;
    static Vector3 camWas, camAt;

    /// <summary>camera on: its camera kept at its head as it moves, as a viewer's is (LibreMetaverse leaves it where it was
    /// put, at the region's corner here), so the region sends it what's sent only to those looking from nearby: OpenSim holds
    /// back a packet of only LookAts and beams from anyone whose camera is over 10 m from their sender. camera off: back.</summary>
    static string Camera(bool on)
    {
        camTimer?.Dispose();
        camTimer = null;
        var m = client.Self.Movement;
        if (!on)
        {
            m.Camera.Position = camWas;
            m.SendUpdate(true);
            return "camera off";
        }
        camWas = m.Camera.Position;
        camAt = new Vector3(-100);
        camTimer = new Timer(_ =>
        {
            var head = client.Self.SimPosition + new Vector3(0, 0, 0.8f);
            if (Vector3.Distance(head, camAt) < 0.5f) return;
            camAt = head;
            m.Camera.Position = head;
            m.SendUpdate(true);
        }, null, 0, 1000);
        return "camera on";
    }

    static readonly UUID pointId = UUID.Random(), lookId = UUID.Random();

    /// <summary>point UUID [as SOURCE] | point clear: what the official viewer sends while its person has a thing selected
    /// (LLSelectMgr::updatePointAt): a PointAt and a LookAt, both of type select, at it; clear when the selection ends.</summary>
    static string Point(string rest)
    {
        if (rest.Trim() == "clear")
        {
            client.Self.PointAtEffect(client.Self.AgentID, UUID.Zero, Vector3d.Zero, PointAtType.Clear, pointId);
            client.Self.LookAtEffect(client.Self.AgentID, UUID.Zero, Vector3d.Zero, LookAtType.Clear, lookId);
            return "cleared";
        }
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var target = UUID.Parse(w[0]);
        if (w.Length == 3 && w[1] == "as")
        {
            // someone else's pointing, forged: the block and the data both name them
            var source = UUID.Parse(w[2]);
            var data = new byte[57];
            Buffer.BlockCopy(source.GetBytes(), 0, data, 0, 16);
            Buffer.BlockCopy(target.GetBytes(), 0, data, 16, 16);
            data[56] = (byte)PointAtType.Select;
            client.Network.SendPacket(new ViewerEffectPacket
            {
                AgentData = { AgentID = client.Self.AgentID, SessionID = client.Self.SessionID },
                Effect = new[] { new ViewerEffectPacket.EffectBlock { AgentID = source, Color = new byte[4], Duration = float.MaxValue / 4, ID = UUID.Random(), Type = (byte)EffectType.PointAt, TypeData = data } },
            });
            return $"pointed as {source}";
        }
        client.Self.PointAtEffect(client.Self.AgentID, target, Vector3d.Zero, PointAtType.Select, pointId);
        client.Self.LookAtEffect(client.Self.AgentID, target, Vector3d.Zero, LookAtType.Select, lookId);
        return $"pointed at {target}";
    }

    static string Unpet(string name)
    {
        uint[] ids;
        lock (rezzed)
        {
            ids = named.Where(kv => kv.Value == name).Select(kv => kv.Key).ToArray();
            foreach (var id in ids) { named.Remove(id); rezzed.Remove(id); }
        }
        foreach (var id in ids)
            client.Network.SendPacket(new ObjectDetachPacket
            {
                AgentData = { AgentID = client.Self.AgentID, SessionID = client.Self.SessionID },
                ObjectData = new[] { new ObjectDetachPacket.ObjectDataBlock { ObjectLocalID = id } },
            });
        return $"took off {ids.Length}";
    }

    /// <summary>whoops NAME X Y Z | WORDS: a box of the visitor's whose script says WORDS on the debug channel when touched,
    /// as a script's error is said: the tester must never hear it.</summary>
    static async Task<string> Whoops(string rest)
    {
        int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
        if (bar < 0 || NameAndPos(rest[..bar], null) is not var (name, pos)) return "ERR whoops NAME X Y Z | WORDS";
        var box = await RezBox(pos, new Vector3(0.4f));
        if (box == null) return "ERR it didn't come back";
        Named(box.LocalID, name);
        var script = await UploadScript("Whoops",
            "default { state_entry() { llSay(0, \"whoops ready\"); } touch_start(integer n) { llSay(DEBUG_CHANNEL, \"" + rest[(bar + 3)..] + "\"); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        if (!await Heard("whoops ready", mark)) return $"ERR whoops {name}: its script didn't say it was ready";
        client.Objects.DeselectObject(client.Network.CurrentSim, box.LocalID);
        return $"whoops {name} id {box.ID}";
    }

    static async Task<bool> Heard(string words, int after)
    {
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(words) && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > after)) return true;
        }
        return false;
    }

    static async Task<Primitive> RezBox(Vector3 pos, Vector3 scale)
    {
        var got = new TaskCompletionSource<Primitive>();
        EventHandler<PrimEventArgs> h = (s, e) =>
        {
            if (e.IsNew && e.Prim.ParentID == 0 && Vector3.Distance(e.Prim.Position, pos) < 1f)
                got.TrySetResult(e.Prim);
        };
        client.Objects.ObjectUpdate += h;
        client.Objects.AddPrim(client.Network.CurrentSim, ObjectManager.BuildBasicShape(PrimType.Box), UUID.Zero, pos, scale, Quaternion.Identity);
        var r = await Task.WhenAny(got.Task, Task.Delay(10000));
        client.Objects.ObjectUpdate -= h;
        if (r != got.Task) return null;
        lock (rezzed) rezzed.Add(got.Task.Result.LocalID);
        return got.Task.Result;
    }

    static async Task<InventoryItem> UploadScript(string name, string src)
    {
        var folder = client.Inventory.FindFolderForType(FolderType.LSLText);
        var item = await client.Inventory.CreateItemAsync(folder, name, "", AssetType.LSLText, UUID.Zero,
            InventoryType.LSL, PermissionMask.All);
        if (item == null) throw new Exception("couldn't create the script");
        var up = await client.Inventory.RequestUpdateScriptAgentInventoryAsync(Encoding.UTF8.GetBytes(src), item.UUID, true);
        // OpenSim reports compileSuccess false for scripts in agent inventory; it compiles them in the task
        if (!up.uploadSuccess)
            throw new Exception("script upload: " + up.uploadStatus + " " + string.Join("; ", up.compileMessages ?? new List<string>()));
        return item;
    }

    static async Task<string> Chest(string rest)
    {
        if (NameAndPos(rest, null) is not var (name, pos)) return "ERR chest NAME X Y Z";
        var sim = client.Network.CurrentSim;
        var root = await RezBox(pos, new Vector3(0.8f, 0.5f, 0.1f));
        var plain = await RezBox(pos - new Vector3(0, 0, 0.3f), new Vector3(0.8f, 0.5f, 0.5f));
        var latch = await RezBox(pos + new Vector3(0.45f, 0, -0.1f), new Vector3(0.1f, 0.1f, 0.1f));
        if (root == null || plain == null || latch == null) return "ERR a part didn't come back";
        Named(root.LocalID, name);
        client.Objects.SetName(sim, latch.LocalID, "Latch");
        var item = await UploadScript("Latch touch",
            "default { touch_start(integer n) { llSay(0, llGetObjectName() + \" touched by \" + llDetectedName(0) + \", link \" + (string)llDetectedLinkNumber(0)); } }");
        client.Inventory.CopyScriptToTask(latch.LocalID, item, true);
        await Task.Delay(1500);

        // ObjectLink: the first one becomes the root
        client.Objects.LinkPrims(sim, new List<uint> { root.LocalID, plain.LocalID, latch.LocalID });
        await Task.Delay(1500);
        client.Objects.DeselectObjects(sim, new[] { root.LocalID, plain.LocalID, latch.LocalID });
        return $"chest {name}: root local {root.LocalID}, plain {plain.LocalID}, latch {latch.LocalID}";
    }

    static async Task<string> NearBox(string rest)
    {
        if (NameAndPos(rest, null) is not var (name, pos)) return "ERR nearbox NAME X Y Z";
        if (await RezBox(pos, new Vector3(0.5f, 0.5f, 0.5f)) is not { } box) return "ERR it didn't come back";
        Named(box.LocalID, name);
        var item = await UploadScript("Near touch",
            "default { touch_start(integer n) { if (llVecDist(llDetectedPos(0), llGetPos()) < 5.0) llSay(0, llGetObjectName() + \" gives \" + llDetectedName(0) + \" a present\"); } }");
        client.Inventory.CopyScriptToTask(box.LocalID, item, true);
        await Task.Delay(3000);
        client.Objects.DeselectObjects(client.Network.CurrentSim, new[] { box.LocalID });
        return $"nearbox {name} local {box.LocalID} id {box.ID}";
    }

    /// <summary>The Linden sunken city's Treasure Chest 6 as a blind tester met it: a chest whose root does
    /// nothing when touched; only a child prim, its lid, unnamed as builders leave parts, answers ("chest lid touched by
    /// NAME, link N, face F"). Also a named latch in front (no script) and an unnamed foot below, so parts by name, by
    /// what and where they are, and the one that takes touches can all be told apart.</summary>
    static async Task<string> Treasure(string rest)
    {
        if (NameAndPos(rest, "Treasure Chest") is not var (name, pos)) return "ERR treasure [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var body = await RezBox(pos, new Vector3(0.8f, 0.5f, 0.4f));
        var lid = await RezBox(pos + new Vector3(0, 0, 0.24f), new Vector3(0.8f, 0.5f, 0.08f));
        var latch = await RezBox(pos + new Vector3(0, -0.28f, 0.1f), new Vector3(0.1f, 0.06f, 0.1f));
        var foot = await RezBox(pos + new Vector3(0.3f, 0.15f, -0.24f), new Vector3(0.1f, 0.1f, 0.08f));
        if (body == null || lid == null || latch == null || foot == null) return "ERR a part didn't come back";
        Named(body.LocalID, name);
        client.Objects.SetName(sim, latch.LocalID, "Latch");
        var script = await UploadScript("Chest lid",
            "default { state_entry() { llSay(0, \"chest lid ready\"); } "
            + "touch_start(integer n) { llResetTime(); llSay(0, \"chest lid touched by \" + llDetectedName(0) + \", link \" + (string)llDetectedLinkNumber(0) "
            + "+ \", face \" + (string)llDetectedTouchFace(0)); } "
            + "touch_end(integer n) { llSay(0, \"chest lid let go after \" + (string)((integer)(llGetTime() * 10)) + \" tenths\"); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(lid.LocalID, script, true);
        bool ready = false;
        for (int i = 0; i < 40 && !ready; i++)
        {
            await Task.Delay(250);
            lock (heard)
                ready = heard.Any(l => l.Contains("chest lid ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark);
        }
        if (!ready) return $"ERR treasure {name}: the lid's script didn't say it was ready";
        // ObjectLink: the first one becomes the root
        client.Objects.LinkPrims(sim, new List<uint> { body.LocalID, lid.LocalID, latch.LocalID, foot.LocalID });
        await Task.Delay(1500);
        client.Objects.DeselectObjects(sim, new[] { body.LocalID, lid.LocalID, latch.LocalID, foot.LocalID });
        return $"treasure {name} id {body.ID}: lid {lid.ID}, latch {latch.ID}, foot {foot.ID}";
    }

    /// <summary>A tip jar, as the blind tester met them at a club: pays, never touches.</summary>
    static async Task<string> TipJar(string rest)
    {
        if (NameAndPos(rest, "Access Tip Jar") is not var (name, pos)) return "ERR tipjar [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var jar = await RezBox(pos, new Vector3(0.4f, 0.4f, 0.4f));
        if (jar == null) return "ERR the jar didn't come back";
        Named(jar.LocalID, name);
        var script = await UploadScript("Tip jar",
            "default { state_entry() { llSetPayPrice(PAY_DEFAULT, [10, 50, PAY_HIDE, PAY_HIDE]); llSay(0, \"tip jar ready\"); } "
            + "money(key who, integer n) { llSay(0, \"paid \" + (string)n + \" by \" + llKey2Name(who)); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(jar.LocalID, script, true);
        bool ready = false;
        for (int i = 0; i < 40 && !ready; i++)
        {
            await Task.Delay(250);
            lock (heard)
                ready = heard.Any(l => l.Contains("tip jar ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark);
        }
        if (!ready) return $"ERR tipjar {name}: its script didn't say it was ready";
        client.Network.SendPacket(new ObjectClickActionPacket
        {
            AgentData = { AgentID = client.Self.AgentID, SessionID = client.Self.SessionID },
            ObjectData = new[] { new ObjectClickActionPacket.ObjectDataBlock { ObjectLocalID = jar.LocalID, ClickAction = (byte)ClickAction.Pay } },
        }, sim);
        await Task.Delay(500);
        client.Objects.DeselectObject(sim, jar.LocalID);
        return $"tipjar {name} id {jar.ID}";
    }

    static async Task<string> ForSale(string rest)
    {
        int cut = rest.TrimEnd().LastIndexOf(' ');
        if (cut < 0 || !int.TryParse(rest.TrimEnd()[(cut + 1)..], out int price) || NameAndPos(rest[..cut], "Access Vendor") is not var (name, pos))
            return "ERR forsale NAME X Y Z PRICE";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.4f, 0.4f, 0.4f));
        if (box == null) return "ERR the box didn't come back";
        Named(box.LocalID, name);
        client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.NextOwner, PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer, true);
        client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.Everyone, PermissionMask.Copy, true);
        client.Objects.SetSaleInfo(sim, box.LocalID, SaleType.Copy, price);
        await Task.Delay(500);
        client.Objects.DeselectObject(sim, box.LocalID);
        return $"forsale {name} id {box.ID}";
    }

    const string FixtureScript = """
        // Access fixture (projects/sojourn/tools/visitor): on its owner's word on channel 7, "menu|text|perm|give KEY",
        // it sends that avatar a script menu, a text box, a request to animate them or its notecard, and says what came back.
        integer chMenu;
        integer chText;
        integer chDance;
        default
        {
            state_entry()
            {
                chMenu = -70000 - (integer)llFrand(100000.0);
                chText = chMenu - 1;
                chDance = chMenu - 2;
                llListen(7, "", llGetOwner(), "");
                llListen(chMenu, "", NULL_KEY, "");
                llListen(chText, "", NULL_KEY, "");
                llListen(chDance, "", NULL_KEY, "");
                llSay(0, "Access fixture ready");
            }
            on_rez(integer p) { llResetScript(); }
            listen(integer c, string name, key id, string msg)
            {
                // a parcel's chat relay's way: someone's words passed on to one avatar under their name, by IM or
                // llRegionSayTo ("relay|KEY|im|say|NAME|TEXT"), then its own name back
                if (c == 7 && llGetSubString(msg, 0, 5) == "relay|")
                {
                    list r = llParseStringKeepNulls(msg, ["|"], []);
                    key to = (key)llList2String(r, 1);
                    string text = llDumpList2String(llList2List(r, 4, -1), "|");
                    string own = llGetObjectName();
                    llSetObjectName(llList2String(r, 3));
                    if (llList2String(r, 2) == "im") llInstantMessage(to, text);
                    else llRegionSayTo(to, 0, text);
                    llSetObjectName(own);
                    return;
                }
                if (c == chMenu) { llSay(0, "picked " + msg); return; }
                if (c == chText) { llSay(0, "typed " + msg); return; }
                // a dance machine's way: each pick answered, and the menu sent again for the next
                if (c == chDance) { llSay(0, "danced " + msg); llDialog(id, "Access Dance: pick a dance.", ["Waltz", "Tango"], chDance); return; }
                list w = llParseString2List(msg, [" "], []);
                string cmd = llList2String(w, 0);
                key who = (key)llList2String(w, 1);
                if (cmd == "menu") llDialog(who, "Access Menu: pick one.", ["Red", "Green", "Blue"], chMenu);
                // a freight HUD's way: its menu's words said in chat to the person too, at once
                else if (cmd == "menuchat") { llDialog(who, "Access Job: delivered to the depot, all done.", ["OK"], chMenu); llRegionSayTo(who, 0, "Access Job: delivered to the depot, all done."); }
                else if (cmd == "menu12") llDialog(who, "Access Long Menu: pick one.", ["One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Next", "Back"], chMenu);
                else if (cmd == "menu5") llDialog(who, "Access Short Menu: pick one.", ["Back", "Main", "More", "Tea", "Cake"], chMenu);
                else if (cmd == "dance") llDialog(who, "Access Dance: pick a dance.", ["Waltz", "Tango"], chDance);
                else if (cmd == "text") llTextBox(who, "Access Box: type a word.", chText);
                else if (cmd == "perm") llRequestPermissions(who, PERMISSION_TRIGGER_ANIMATION);
                else if (cmd == "give") llGiveInventory(who, "Access Card");
            }
            run_time_permissions(integer perm) { llSay(0, "permission " + (string)perm); }
        }
        """;

    static async Task<string> Fixture(string rest)
    {
        if (NameAndPos(rest, "Access Fixture") is not var (name, pos)) return "ERR fixture [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.5f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        var nc = await Card();
        client.Inventory.UpdateTaskInventory(box.LocalID, nc, sim, false);
        await Task.Delay(1000);
        var script = await UploadScript("Access fixture", FixtureScript);
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        // the script says it's ready from state_entry once it runs in the box
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains("Access fixture ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"fixture {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR fixture {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>A cart to drive (Sojourn Access's walk mode, seated): a box with a sit target whose script takes the
    /// sitter's movement keys and moves itself 0.3 m along its facing for each forward or back control event, turns 6
    /// degrees for each left or right, and says the first press of each ("cart: forward", "cart: left"). With hop METRES
    /// SECONDS, while sat on it also moves itself that far along its facing every so many seconds: a seat its script
    /// moves in steps, as a train on rails is, which reads as still between them.</summary>
    static async Task<string> Cart(string rest)
    {
        const string usage = "ERR cart [NAME] X Y Z [hop METRES SECONDS]";
        float hop = 0, every = 0;
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int at = words.IndexOf("hop");
        if (at >= 0)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (at + 2 >= words.Count || !float.TryParse(words[at + 1], System.Globalization.NumberStyles.Float, inv, out hop)
                || !float.TryParse(words[at + 2], System.Globalization.NumberStyles.Float, inv, out every) || hop <= 0 || hop > 10 || every <= 0) return usage;
            words.RemoveRange(at, 3);
            rest = string.Join(" ", words);
        }
        if (NameAndPos(rest, "Walk Cart") is not var (name, pos)) return usage;
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(1.6f, 1.0f, 0.4f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        var script = await UploadScript("Walk cart",
            "integer K; float HOP = " + hop.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; float EVERY = "
            + every.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; "
            + "default { state_entry() { llSitTarget(<0, 0, 0.7>, ZERO_ROTATION); "
            + "K = CONTROL_FWD | CONTROL_BACK | CONTROL_ROT_LEFT | CONTROL_ROT_RIGHT | CONTROL_LEFT | CONTROL_RIGHT | CONTROL_UP | CONTROL_DOWN | CONTROL_LBUTTON; "
            + "llSay(0, llGetObjectName() + \" ready\"); } "
            + "changed(integer c) { if (c & CHANGED_LINK) { key who = llAvatarOnSitTarget(); "
            + "if (who != NULL_KEY) { llRequestPermissions(who, PERMISSION_TAKE_CONTROLS); if (HOP > 0) llSetTimerEvent(EVERY); } "
            + "else { llSetTimerEvent(0); llSay(0, \"cart empty\"); } } } "
            + "timer() { llSetPos(llGetPos() + <HOP, 0, 0> * llGetRot()); } "
            + "run_time_permissions(integer p) { if (p & PERMISSION_TAKE_CONTROLS) { llTakeControls(K, TRUE, FALSE); llSay(0, \"cart controls taken\"); } } "
            + "control(key id, integer level, integer edge) { vector f = <1, 0, 0> * llGetRot(); "
            + "if (level & CONTROL_FWD) llSetPos(llGetPos() + f * 0.3); if (level & CONTROL_BACK) llSetPos(llGetPos() - f * 0.3); "
            + "if (level & (CONTROL_ROT_LEFT | CONTROL_LEFT)) llSetRot(llGetRot() * llEuler2Rot(<0, 0, 6> * DEG_TO_RAD)); "
            + "if (level & (CONTROL_ROT_RIGHT | CONTROL_RIGHT)) llSetRot(llGetRot() * llEuler2Rot(<0, 0, -6> * DEG_TO_RAD)); "
            + "if (edge & level & CONTROL_FWD) llSay(0, \"cart: forward\"); if (edge & level & CONTROL_ROT_LEFT) llSay(0, \"cart: left\"); "
            + "if (edge & level & CONTROL_LBUTTON) llSay(0, \"cart: click\"); if (edge & ~level & CONTROL_LBUTTON) llSay(0, \"cart: click up\"); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(name + " ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"cart {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR cart {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>A physical kart (an LSL car vehicle) for seated border crossings: its script takes the sitter's keys,
    /// turns physical while sat on, drives forward at up to 10 m/s and steers (or, as a train, drives itself once started);
    /// "kart controls taken" when it has them. "release" from its owner on channel 7134 lets go of them (said in a long
    /// line, as a train's script says its own news), "take" takes them again, "unsit" stands the sitter up, "turn moving"
    /// has it turn only while it moves ("turn still" back); with restart 1,
    /// crossing into a region it stops and asks for the keys again, as at a sit.</summary>
    static async Task<string> Kart(string rest)
    {
        const string usage = "ERR kart [NAME] X Y Z [facing DEG] [train SECS] [sound UUID] [throttle STEP] [endx X] [hover 1] [lose N] [start P] [quiet 1] [restart 1] [pillion 1] [lift 1|2|3|4|5] [gait 1|3] [neutral 1]";
        // the options after the place, in any order
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        string Option(string key)
        {
            int i = words.IndexOf(key);
            if (i < 0 || i + 1 >= words.Count) return null;
            var value = words[i + 1];
            words.RemoveRange(i, 2);
            return value;
        }
        var loop = Option("sound") ?? "";
        if (loop != "" && !UUID.TryParse(loop, out _)) return usage;
        float facing = 0;
        if (Option("facing") is { } fs && !float.TryParse(fs, out facing)) return usage;
        int train = 0;
        if (Option("train") is { } ts && !int.TryParse(ts, out train)) return usage;
        int step = 0;
        if (Option("throttle") is { } st && (!int.TryParse(st, out step) || step <= 0 || step > 100)) return usage;
        float endx = 0;
        if (Option("endx") is { } ex && !float.TryParse(ex, out endx)) return usage;
        // hover 1: a throttle train shows its throttle and speed as floating text, as the blind tester's partner's train does
        bool hover = Option("hover") == "1";
        // for Access's stop: presses lost on the way (lose N), a throttle opened before the arrows (start P), and nothing
        // said aloud of it (quiet 1)
        int lose = 0, start = 0;
        if (Option("lose") is { } ls && (!int.TryParse(ls, out lose) || lose < 0)) return usage;
        if (Option("start") is { } ss && !int.TryParse(ss, out start)) return usage;
        bool quiet = Option("quiet") == "1";
        // restart 1: crossing into a region, it starts over as the blind tester's train did at some borders on Second Life: stopped, its keys let go of and asked for again, as at a sit
        bool restart = Option("restart") == "1";
        // pillion 1: a seat of its own behind the driver's, a linked part (the blind tester riding behind another person on his
        // bike): the root's sit target is the driver's, whose keys it takes; someone sitting while that's taken
        // is put on the pillion
        bool pillion = Option("pillion") == "1";
        // lift 1: a flying carpet (the blind tester's); 2: one whose Page Up and Page Down change gear, say;
        // 5: her riding horse's flying: "Hold PgUp to fly; press PgUp and PgDn at once to stop flying"
        int lift = Option("lift") is { } ls2 && int.TryParse(ls2, out var up) ? up : 0;
        // gait 1: a rezzed horse as the blind tester's, as far as her logs show one: not physical, moved by its script four
        // times a second, at its gait's pace however long Up is held; Up let go and pressed again within 0.8 s is a gait faster
        // (said, "gait 2"), and it goes on by itself in that; Down a gait slower. gait 3: it starts in the third
        int gait = Option("gait") is { } gs && int.TryParse(gs, out var g0) ? g0 : 0;
        // neutral 1: a car with gears, as the blind tester's, sat on in neutral: Up and Down move it nothing till Page
        // Up puts it in gear ("Gear 1"), and Page Down back in neutral ("Neutral")
        bool neutral = Option("neutral") == "1";
        rest = string.Join(" ", words);
        if (NameAndPos(rest, "Walk Kart") is not var (name, pos)) return usage;
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(2.0f, 1.2f, 0.5f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, facing * MathF.PI / 180);
        if (facing != 0) client.Objects.SetRotation(sim, box.LocalID, turned);
        if (pillion)
        {
            var back = pos - new Vector3(MathF.Cos(facing * MathF.PI / 180), MathF.Sin(facing * MathF.PI / 180), 0) * 1.6f;
            var seat = await RezBox(back, new Vector3(1.0f, 1.0f, 0.4f));
            if (seat == null) return "ERR the pillion didn't come back";
            client.Objects.SetName(sim, seat.LocalID, "Pillion Seat");
            if (facing != 0) client.Objects.SetRotation(sim, seat.LocalID, turned);
            var sits = await UploadScript("Pillion seat", "default { state_entry() { llSitTarget(<0, 0, 0.75>, ZERO_ROTATION); } }");
            client.Inventory.CopyScriptToTask(seat.LocalID, sits, true);
            await Task.Delay(1500);
            // (ObjectLink: the first one becomes the root)
            client.Objects.LinkPrims(sim, new List<uint> { box.LocalID, seat.LocalID });
            await Task.Delay(1500);
            client.Objects.DeselectObjects(sim, new[] { box.LocalID, seat.LocalID });
        }
        var script = await UploadScript("Walk kart",
            "integer K; string LOOP = \"" + loop + "\"; integer TRAIN = " + train + "; integer ticks; "
            + "integer STEP = " + step + "; float ENDX = " + endx.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; "
            + "integer thr; integer ended; integer nags; integer nagTicks; integer HOVER = " + (hover ? 1 : 0) + "; integer hoverTicks; "
            + "integer LOSE = " + lose + "; integer START = " + start + "; integer QUIET = " + (quiet ? 1 : 0) + "; integer presses; "
            + "integer RESTART = " + (restart ? 1 : 0) + "; string REG; integer STILL_NO_TURN; integer LIFT = " + lift + "; "
            + "integer GAIT = " + gait + "; integer pace; integer up; float off; float turn; integer FLYING; "
            + "integer GEARS = " + (neutral ? 1 : 0) + "; integer NEUTRAL = " + (neutral ? 1 : 0) + "; "
            + "default { state_entry() { llSitTarget(<0, 0, 0.75>, ZERO_ROTATION); "
            + "if (HOVER) llSetText(\"Throttle 0%\\nSpeed 0 km/h\", <1, 1, 1>, 1.0); else llSetText(\"\", ZERO_VECTOR, 0); "
            + "K = CONTROL_FWD | CONTROL_BACK | CONTROL_ROT_LEFT | CONTROL_ROT_RIGHT | CONTROL_LEFT | CONTROL_RIGHT; if (LIFT || GEARS) K = K | CONTROL_UP | CONTROL_DOWN; "
            + "llSetVehicleType(VEHICLE_TYPE_CAR); if (LIFT == 1 || LIFT >= 3) { llRemoveVehicleFlags(VEHICLE_FLAG_LIMIT_MOTOR_UP | VEHICLE_FLAG_HOVER_UP_ONLY); llSetVehicleFloatParam(VEHICLE_BUOYANCY, 1.0); } llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 0.4); "
            + "llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 0.6); llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 0.2); "
            + "llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 0.3); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <100, 0.5, 100>); "
            + "if (LIFT == 1) llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <2, 0.5, 0.5>); "
            // (5: falling slowly, about as hers did off a cave's floor: 7 m in its first 2 s. A vertical friction of 0.4 s held it
            // up in the air altogether, its deck gone, on the local grid. And it stops within a second or so, let go, as a horse does)
            + "if (LIFT == 5) { llSetVehicleFloatParam(VEHICLE_BUOYANCY, 0.75); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <1, 0.5, 100>); } "
            // (3: as the blind tester's own did: it slides on the way it was going as it turns, and rises on once let go)
            + "if (LIFT == 3) { llSetVehicleFloatParam(VEHICLE_LINEAR_DEFLECTION_EFFICIENCY, 0.0); llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 2.0); llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 1.5); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <4, 6, 1.5>); llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 0.4); llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 0.8); } "
            // (4: as her carpet does by a model fitted to her flights: over a second to turn at its 50 degrees a
            // second and most of one to stop, 15 m/s after some seconds, its slide kept about two with Up held)
            + "if (LIFT == 4) { llSetVehicleFloatParam(VEHICLE_LINEAR_DEFLECTION_EFFICIENCY, 0.0); llSetVehicleFloatParam(VEHICLE_ANGULAR_DEFLECTION_EFFICIENCY, 0.0); llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 1.8); llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 1.5); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <100, 100, 1.5>); llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 1.3); llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 0.8); } "
            + "llListen(7134, \"\", llGetOwner(), \"\"); llSay(0, llGetObjectName() + \" ready\"); } "
            + "listen(integer ch, string n, key id, string msg) { if (msg == \"release\") { llReleaseControls(); "
            + "llSay(0, \"kart controls released, as a train's script lets go of its driver when someone else boards and it asks them for permissions instead\"); } "
            + "else if (msg == \"take\" && llAvatarOnSitTarget() != NULL_KEY) llRequestPermissions(llAvatarOnSitTarget(), PERMISSION_TAKE_CONTROLS); "
            + "else if (msg == \"unsit\" && llAvatarOnSitTarget() != NULL_KEY) llUnSit(llAvatarOnSitTarget()); "
            // "turn moving": it turns only while moving, as most vehicles do (the blind tester's motorbike)
            // "put X Y DEG": put there standing, facing DEG, as a train's rerail and flip do
            + "else if (llGetSubString(msg, 0, 3) == \"put \") { list w = llParseString2List(msg, [\" \"], []); vector at = llGetPos(); at.x = (float)llList2String(w, 1); at.y = (float)llList2String(w, 2); "
            + "llSetStatus(STATUS_PHYSICS, FALSE); llSetRegionPos(at); llSetRot(llEuler2Rot(<0, 0, (float)llList2String(w, 3) * DEG_TO_RAD>)); llSetStatus(STATUS_PHYSICS, TRUE); } "
            + "else if (msg == \"turn moving\") STILL_NO_TURN = TRUE; else if (msg == \"turn still\") STILL_NO_TURN = FALSE; "
            // "go SECS": it drives itself straight on at 10 m/s for that long, whoever's keys it has (a ride its script or
            // someone else drives, for a route recorded riding it)
            + "else if (llGetSubString(msg, 0, 2) == \"go \" && !STEP && !TRAIN) { ticks = (integer)llGetSubString(msg, 3, -1) * 10; llSetTimerEvent(0.1); llSay(0, \"kart going\"); } } "
            + "changed(integer c) { if (c & CHANGED_LINK) { key who = llAvatarOnSitTarget(); "
            + "if (who != NULL_KEY) { if (GAIT) llSetTimerEvent(0.25); else llSetStatus(STATUS_PHYSICS, TRUE); llRequestPermissions(who, PERMISSION_TAKE_CONTROLS); if (LOOP != \"\") llLoopSound(LOOP, 1.0); "
            + "if (LIFT == 5) llSay(0, \"Please turn off your AO. Hold PgUp to fly; press PgUp and PgDn at once to stop flying.\"); "
            // (restart: the region looked at every 0.2 s while sat on; OpenSim gave the script nothing usable at a crossing)
            + "if (RESTART && !STEP && !TRAIN) { REG = llGetRegionName(); llSetTimerEvent(0.2); } "
            + "if (STEP) { thr = START; if (START) llOwnerSay(\"throttle \" + (string)thr); llSetTimerEvent(0.1); } } "
            + "else { llSetStatus(STATUS_PHYSICS, FALSE); llStopSound(); if (STEP || GAIT) llSetTimerEvent(0); pace = up = 0; llSay(0, \"kart empty\"); } } } "
            + "run_time_permissions(integer p) { if (p & PERMISSION_TAKE_CONTROLS) { llTakeControls(K, TRUE, FALSE); llSay(0, \"kart controls taken\"); } } "
            // a train drives on its own once started, whatever the keys (ticks of 0.1 s; the motor set again each, as it decays)
            // a throttle train: the motor at the throttle each tick; past ENDX the track ends, said as the blind tester's train says it
            + "timer() { if (GAIT) { if (pace && (up || pace > 1)) { rotation r = llEuler2Rot(<0, 0, turn * 0.25>) * llGetRot(); "
            + "llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_POSITION, llGetPos() + <llList2Float([0, 2.0, 4.0, 6.0], pace) * 0.25, 0, 0> * r, PRIM_ROTATION, r]); } return; } if (RESTART && !STEP && !TRAIN) { if (llGetRegionName() != REG && llAvatarOnSitTarget() != NULL_KEY) { REG = llGetRegionName(); "
            + "llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR); llReleaseControls(); llSay(0, \"Stopped\"); "
            + "llRequestPermissions(llAvatarOnSitTarget(), PERMISSION_TAKE_CONTROLS); } return; } "
            + "if (STEP) { llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <thr * 0.1, 0, 0>); "
            + "if (ENDX > 0 && !ended && llGetPos().x > ENDX) { ended = TRUE; nags = 2; nagTicks = 0; llSay(0, \"sensor : No further track guide detected\"); } "
            + "else if (ended && nags > 0 && ++nagTicks >= 20) { nagTicks = 0; if (llVecMag(llGetVel()) > 0.5) { nags--; llSay(0, \"no_sensor : No Guide found\"); } } "
            + "if (HOVER && ++hoverTicks >= 10) { hoverTicks = 0; llSetText(\"Throttle \" + (string)thr + \"%\\nSpeed \" + (string)llRound(llVecMag(llGetVel()) * 3.6) + \" km/h\", <1, 1, 1>, 1.0); } "
            + "return; } "
            + "if (--ticks > 0) llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <10, 0, 0>); "
            + "else { llSetTimerEvent(0); llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR); llSay(0, \"kart stopped\"); } } "
            + "control(key id, integer level, integer edge) { if (GAIT) { up = (level & CONTROL_FWD) != 0; "
            + "if (level & edge & CONTROL_FWD) { if (pace == 0) { pace = GAIT; GAIT = 1; } else if (llGetTime() - off < 0.8 && pace < 3) { pace++; llSay(0, \"gait \" + (string)pace); } } "
            + "if (~level & edge & CONTROL_FWD) off = llGetTime(); if (level & edge & CONTROL_BACK) if (pace > 0) { pace--; llSay(0, \"gait \" + (string)pace); } "
            + "turn = 0; if (level & (CONTROL_ROT_LEFT | CONTROL_LEFT)) turn = 1; if (level & (CONTROL_ROT_RIGHT | CONTROL_RIGHT)) turn = -1; return; } if (STEP) { integer was = thr; "
            // (LSL's && evaluates both sides: a modulo by 0 would stop the script)
            + "if (LOSE) if (level & edge & (CONTROL_FWD | CONTROL_BACK)) if (++presses % LOSE == 0) return; "
            + "if (level & edge & CONTROL_FWD) thr += STEP; if (level & edge & CONTROL_BACK) thr -= STEP; "
            + "if (thr > 100) thr = 100; if (thr < -100) thr = -100; "
            + "if (thr != was) { if (!QUIET) llSay(0, \"throttle \" + (string)thr); llOwnerSay(\"throttle \" + (string)thr); } return; } "
            + "if (TRAIN) { if ((level & edge & CONTROL_FWD) && ticks <= 0) { ticks = TRAIN * 10; "
            + "llSetTimerEvent(0.1); llSay(0, \"kart driving\"); } return; } "
            + "vector m = ZERO_VECTOR; if (level & CONTROL_FWD) m.x = 10; if (level & CONTROL_BACK) m.x = -5; "
            + "if (GEARS) { if ((level & edge & CONTROL_UP) && NEUTRAL) { NEUTRAL = 0; llSay(0, \"Gear 1\"); } "
            + "if ((level & edge & CONTROL_DOWN) && !NEUTRAL) { NEUTRAL = 1; llSay(0, \"Neutral\"); } if (NEUTRAL) m.x = 0; } "
            + "if (LIFT == 1) { if (level & CONTROL_UP) m.z = 5; if (level & CONTROL_DOWN) m.z = -5; } "
            + "if (LIFT == 5) { if ((level & CONTROL_UP) && (level & CONTROL_DOWN)) { if (FLYING) { FLYING = FALSE; llSetVehicleFlags(VEHICLE_FLAG_LIMIT_MOTOR_UP); "
            + "llSetVehicleFloatParam(VEHICLE_BUOYANCY, 0.75); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <1, 0.5, 100>); llSay(0, \"landing\"); } } "
            + "else if (level & CONTROL_UP) { if (!FLYING) { FLYING = TRUE; llRemoveVehicleFlags(VEHICLE_FLAG_LIMIT_MOTOR_UP | VEHICLE_FLAG_HOVER_UP_ONLY); "
            + "llSetVehicleFloatParam(VEHICLE_BUOYANCY, 1.0); llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <2, 0.5, 0.5>); llSay(0, \"flying\"); } m.z = 5; } "
            + "else if ((level & CONTROL_DOWN) && FLYING) m.z = -5; } "
            + "if (LIFT == 4) { m.x = m.x * 1.5; if (level & CONTROL_UP) m.z = 10; if (level & CONTROL_DOWN) m.z = -10; } "
            + "if (LIFT == 3) { m.x = m.x * 1.8; if (level & CONTROL_UP) m.z = 10; if (level & CONTROL_DOWN) m.z = -10; } "
            + "llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, m); float t = 0; if (level & (CONTROL_ROT_LEFT | CONTROL_LEFT)) t = 1.5; "
            + "if (level & (CONTROL_ROT_RIGHT | CONTROL_RIGHT)) t = -1.5; if (LIFT == 3) t = t * 1.5; if (LIFT == 4) t = t * 0.57; if (STILL_NO_TURN && llVecMag(llGetVel()) < 0.5) t = 0; "
            + "llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0, 0, t>); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(name + " ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"kart {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR kart {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>A rail switch as the Second Life Railroad's standard has one (the SL wiki's "Second Life Railroad/SLRR
    /// Switch"): a phantom root named "Switch Stand" whose description is "Identifier~Status~Heading Name~Mainline
    /// Name~Branch Name~channel", a part over it taking touches, and invisible guide rails, the one in use named "Guide"
    /// and solid, the other "Alternate Guide" and phantom. Here the rails are objects of their own, set by the stand on a
    /// private channel (the standard doesn't say how its stands reach theirs). A touch flips it; "Main" or "Branch" on
    /// its channel (133 unless given) sets it; each change is said on channel 0 ("switch Branch") for the test.</summary>
    static async Task<string> Switch(string rest)
    {
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool lengthy = w.Remove("long");
        // slow: the stand takes 1.5 s to answer a touch, as on a busy region
        bool slow = w.Remove("slow");
        // stuck: the stand changes and says so, its rails never told (a stand out of order)
        bool stuck = w.Remove("stuck");
        int channel = 133;
        if (w.Count < 3 || !float.TryParse(w[0], out var x) || !float.TryParse(w[1], out var y) || !float.TryParse(w[2], out var z)
            || (w.Count > 3 && !int.TryParse(w[3], out channel)))
            return "ERR switch X Y Z [CHANNEL] [long] [slow] [stuck]";
        var sim = client.Network.CurrentSim;
        var stand = await RezBox(new Vector3(x, y + 1.8f, z + 0.6f), new Vector3(0.3f, 0.3f, 1.2f));
        var touch = await RezBox(new Vector3(x, y + 1.8f, z + 0.8f), new Vector3(0.8f, 0.8f, 1.6f));
        if (stand == null || touch == null) return "ERR a part didn't come back";
        // the rails: one section each, or four (east of the stand, 14 m apart, the branch parting north)
        var rails = new List<(Primitive P, bool Main)>();
        foreach (var (dx, branchY) in lengthy ? new[] { (0f, 4.2f), (14f, 5.5f), (28f, 7.5f), (42f, 10f) } : new[] { (0f, 4.2f) })
        {
            var m = await RezBox(new Vector3(x + dx, y + 3, z + 0.25f), new Vector3(10f, 0.5f, 0.5f));
            var br = await RezBox(new Vector3(x + dx, y + branchY, z + 0.25f), new Vector3(10f, 0.5f, 0.5f));
            if (m == null || br == null) return "ERR a rail didn't come back";
            rails.Add((m, true));
            rails.Add((br, false));
        }
        Named(stand.LocalID, "Switch Stand");
        client.Objects.SetName(sim, touch.LocalID, "Switch Touch");
        client.Objects.SetDescription(sim, stand.LocalID, $"Walk Junction.{channel}~Main~Walk Halt~North Station~East Yard~{channel}");
        foreach (var (r, isMain) in rails)
        {
            Named(r.LocalID, isMain ? "Guide" : "Alternate Guide");
            client.Objects.SetDescription(sim, r.LocalID, isMain ? "main" : "branch");
        }
        await Task.Delay(1000);
        var guide = await UploadScript("Walk guide", GuideScript(channel));
        foreach (var (r, _) in rails) client.Inventory.CopyScriptToTask(r.LocalID, guide, true);
        var toucher = await UploadScript("Walk switch touch",
            "default { touch_start(integer n) { llMessageLinked(LINK_ROOT, 0, \"toggle\", llDetectedKey(0)); } }");
        client.Inventory.CopyScriptToTask(touch.LocalID, toucher, true);
        var script = await UploadScript("Walk switch stand", StandScript(channel, slow, stuck));
        int mark = counter;
        client.Inventory.CopyScriptToTask(stand.LocalID, script, true);
        await Task.Delay(1500);
        // ObjectLink: the first one becomes the root
        client.Objects.LinkPrims(sim, new List<uint> { stand.LocalID, touch.LocalID });
        await Task.Delay(1500);
        client.Objects.DeselectObjects(sim, new[] { stand.LocalID, touch.LocalID }.Concat(rails.Select(r => r.P.LocalID)).ToArray());
        for (int i = 0; i < 40; i++)
        {
            lock (heard)
                if (heard.Any(l => l.Contains("switch ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"switch stand {stand.ID} touch {touch.ID} rails {rails.Count}";
            await Task.Delay(250);
        }
        return $"ERR switch (stand {stand.ID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>A switch's guide rail: named by whether its stand's setting is its own line's (its description, "main" or
    /// "branch"), told by the stand on a private channel. As the fixture's own rails, solid in use and phantom not, at
    /// once; with a lag, always phantom, renamed that many seconds after the stand says (the Linden railroad's: at
    /// Region 31 both rails are phantom and follow their stand by 1 to 3 s, so only the name says, and late).</summary>
    static string GuideScript(int channel, float lag = 0) =>
        "string track; integer CH = " + channel + "; float LAG = " + lag.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + "; "
        + "set(string s) { integer mine = llToLower(s) == track; "
        + "if (mine) llSetObjectName(\"Guide\"); else llSetObjectName(\"Alternate Guide\"); "
        + "if (LAG > 0.0) llSetPrimitiveParams([PRIM_PHANTOM, TRUE]); else llSetPrimitiveParams([PRIM_PHANTOM, !mine]); } "
        + "default { state_entry() { track = llGetObjectDesc(); set(\"main\"); llListen(-7133 - CH, \"\", NULL_KEY, \"\"); } "
        + "listen(integer c, string n, key id, string m) { if (llGetOwnerKey(id) == llGetOwner()) { if (LAG > 0.0) llSleep(LAG); set(m); } } }";

    /// <summary>A switch stand's script: its description's Status set by a toggle from a linked touch part, by a touch
    /// on itself (touch: a stand with no such part), or by "Main" or "Branch" on its channel; its rails told, unless
    /// stuck; each change said on channel 0.</summary>
    static string StandScript(int channel, bool slow = false, bool stuck = false, bool touch = false) =>
        "string status = \"Main\"; integer CH = " + channel + "; integer SLOW = " + (slow ? 1 : 0) + "; integer STUCK = " + (stuck ? 1 : 0) + "; "
        + "set(string s) { status = s; list f = llParseStringKeepNulls(llGetObjectDesc(), [\"~\"], []); "
        + "llSetObjectDesc(llDumpList2String(llListReplaceList(f, [s], 1, 1), \"~\")); if (!STUCK) llRegionSay(-7133 - CH, s); llSay(0, \"switch \" + s); } "
        + "toggle() { if (SLOW) llSleep(1.5); if (status == \"Main\") set(\"Branch\"); else set(\"Main\"); } "
        + "default { state_entry() { llSetPrimitiveParams([PRIM_PHANTOM, TRUE]); "
        + "status = llList2String(llParseStringKeepNulls(llGetObjectDesc(), [\"~\"], []), 1); if (status != \"Branch\") status = \"Main\"; "
        + "llListen(CH, \"\", NULL_KEY, \"\"); llSay(0, \"switch ready\"); } "
        + (touch ? "touch_start(integer n) { toggle(); } " : "")
        + "link_message(integer l, integer n, string m, key id) { if (m == \"toggle\") toggle(); } "
        + "listen(integer c, string n, key id, string m) { if (llToLower(m) == \"main\") set(\"Main\"); else if (llToLower(m) == \"branch\") set(\"Branch\"); } }";

    /// <summary>Guide rails laid as given, for a track to follow (Sojourn Access's rail switches, 2026-11-03): each a
    /// box 0.5 m square and LEN long along its x axis, turned to DEG, named "Guide" and solid or "Alternate Guide" and
    /// phantom, as the SLRR standard has the rails in use and not.</summary>
    static async Task<string> Rails(string rest)
    {
        const string usage = "ERR rails Z KIND,X,Y,DEG,LEN;... [switch CH LAG]";
        var w = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 2 || !float.TryParse(w[0], out var z)) return usage;
        int channel = 0;
        float lag = 0;
        bool scripted = w.Length > 2;
        if (scripted && (w.Length != 5 || w[2] != "switch" || !int.TryParse(w[3], out channel)
            || !float.TryParse(w[4], System.Globalization.CultureInfo.InvariantCulture, out lag) || lag <= 0)) return usage;
        var sim = client.Network.CurrentSim;
        var laid = new List<uint>();
        int n = 0;
        foreach (var spec in w[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = spec.Split(',');
            if (f.Length != 5 || (f[0] != "G" && f[0] != "A") || !float.TryParse(f[1], out var x) || !float.TryParse(f[2], out var y)
                || !float.TryParse(f[3], out var deg) || !float.TryParse(f[4], out var len)) return usage;
            var box = await RezBox(new Vector3(x, y, z), new Vector3(len, 0.5f, 0.5f));
            if (box == null) return $"ERR rail {n} didn't come back";
            Named(box.LocalID, f[0] == "G" ? "Guide" : "Alternate Guide");
            if (deg != 0) client.Objects.SetRotation(sim, box.LocalID, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, deg * MathF.PI / 180));
            if (f[0] == "A" || scripted) client.Objects.SetFlags(sim, box.LocalID, false, false, true, false);
            if (scripted)
            {
                client.Objects.SetDescription(sim, box.LocalID, f[0] == "G" ? "main" : "branch");
                laid.Add(box.LocalID);
            }
            else client.Objects.DeselectObject(sim, box.LocalID);
            n++;
        }
        if (scripted)
        {
            await Task.Delay(1000);
            var guide = await UploadScript("Walk guide lagging", GuideScript(channel, lag));
            foreach (var id in laid) client.Inventory.CopyScriptToTask(id, guide, true);
            await Task.Delay(1500);
            client.Objects.DeselectObjects(sim, laid.ToArray());
        }
        return $"rails {n}";
    }

    /// <summary>A switch stand: a phantom "Switch Stand" whose description is as given, with no script, or scripted, with
    /// the switch's (StandScript: touched, or told on the channel its description ends with; its rails are `rails ...
    /// switch`).</summary>
    static async Task<string> Stand(string rest, bool scripted = false)
    {
        var w = rest.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
        int channel = 0;
        if (w.Length < 4 || !float.TryParse(w[0], out var x) || !float.TryParse(w[1], out var y) || !float.TryParse(w[2], out var z)
            || (scripted && !int.TryParse(w[3].Split('~')[^1], out channel)))
            return $"ERR {(scripted ? "standscript X Y Z DESC (ending ~CHANNEL)" : "stand X Y Z DESC")}";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(new Vector3(x, y, z + 0.6f), new Vector3(0.3f, 0.3f, 1.2f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, "Switch Stand");
        client.Objects.SetDescription(sim, box.LocalID, w[3]);
        client.Objects.SetFlags(sim, box.LocalID, false, false, true, false);
        if (scripted)
        {
            await Task.Delay(1000);
            var script = await UploadScript("Walk switch stand touched", StandScript(channel, touch: true));
            int mark = counter;
            client.Inventory.CopyScriptToTask(box.LocalID, script, true);
            await Task.Delay(1500);
            client.Objects.DeselectObject(sim, box.LocalID);
            for (int i = 0; i < 40; i++)
            {
                lock (heard)
                    if (heard.Any(l => l.Contains("switch ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                        return $"stand {box.ID} local {box.LocalID}";
                await Task.Delay(250);
            }
            return $"ERR stand {box.ID} rezzed but its script didn't say it was ready";
        }
        client.Objects.DeselectObject(sim, box.LocalID);
        return $"stand {box.ID} local {box.LocalID}";
    }

    /// <summary>A self-naming seat, as a blind tester met one (a sofa that renamed itself as people sat,
    /// and Access's objects list kept the old name): a box with a sit target whose script renames it NAME + " for two"
    /// while someone sits on it or after a touch, and back to NAME when they stand or on the next touch, saying "NAME
    /// renamed to N" each time.</summary>
    static async Task<string> Sofa(string rest)
    {
        if (NameAndPos(rest, "Access Sofa") is not var (name, pos)) return "ERR sofa [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(1.6f, 0.7f, 0.5f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        var script = await UploadScript("Access sofa",
            "string baseName; integer taken; "
            + "rename(integer v) { taken = v; if (taken) llSetObjectName(baseName + \" for two\"); else llSetObjectName(baseName); "
            + "llSay(0, baseName + \" renamed to \" + llGetObjectName()); } "
            + "default { state_entry() { baseName = llGetObjectName(); llSitTarget(<0, 0, 0.6>, ZERO_ROTATION); llSay(0, baseName + \" ready\"); } "
            + "touch_start(integer n) { rename(!taken); } "
            + "changed(integer c) { if (c & CHANGED_LINK) rename(llAvatarOnSitTarget() != NULL_KEY); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(name + " ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"sofa {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR sofa {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>A dance ball as clubs and ballrooms have them: a small phantom box with a sit target, so a person on it
    /// sits where nothing solid is (the walks' people sitting, 2026-12-04).</summary>
    static async Task<string> Ball(string rest)
    {
        if (NameAndPos(rest, "Access Dance Ball") is not var (name, pos)) return "ERR ball [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.3f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        client.Objects.SetFlags(sim, box.LocalID, false, false, true, false);
        var script = await UploadScript("Access ball",
            "default { state_entry() { llSitTarget(<0, 0, 0.6>, ZERO_ROTATION); llSay(0, llGetObjectName() + \" ready\"); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(name + " ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"ball {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR ball {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    // A dance machine's way (Sojourn Access's own animations and what animates her): its owner's word on channel 7,
    // "dancer|NAME|ask KEY ANIM", "dancer|NAME|play ANIM", "dancer|NAME|stop", for this one by name.
    const string DancerScript = """
        string playing;
        default
        {
            state_entry() { llListen(7, "", llGetOwner(), ""); llSay(0, llGetObjectName() + " ready"); }
            listen(integer c, string n, key id, string msg)
            {
                list w = llParseString2List(msg, ["|"], []);
                if (llList2String(w, 0) != "dancer" || llList2String(w, 1) != llGetObjectName()) return;
                list a = llParseString2List(llList2String(w, 2), [" "], []);
                string cmd = llList2String(a, 0);
                if (cmd == "ask") { playing = llList2String(a, 2); llRequestPermissions((key)llList2String(a, 1), PERMISSION_TRIGGER_ANIMATION); return; }
                if (!(llGetPermissions() & PERMISSION_TRIGGER_ANIMATION)) { llSay(0, llGetObjectName() + " not allowed"); return; }
                if (cmd == "play")
                {
                    if (playing != "") llStopAnimation(playing);
                    playing = llList2String(a, 1);
                    llStartAnimation(playing);
                    llSay(0, llGetObjectName() + " playing " + playing);
                }
                else if (cmd == "stop") { if (playing != "") llStopAnimation(playing); llSay(0, llGetObjectName() + " stopped " + playing); playing = ""; }
            }
            run_time_permissions(integer p)
            {
                if (!(p & PERMISSION_TRIGGER_ANIMATION)) llSay(0, llGetObjectName() + " not allowed");
                else if (playing == "") llSay(0, llGetObjectName() + " allowed");
                else { llStartAnimation(playing); llSay(0, llGetObjectName() + " playing " + playing); }
            }
        }
        """;

    static async Task<string> Dancer(string rest)
    {
        bool hud = rest.EndsWith(" hud", StringComparison.Ordinal);
        if (hud) rest = rest[..^4];
        if (NameAndPos(rest, "Access Dance Machine") is not var (name, pos)) return "ERR dancer [NAME] X Y Z [hud]";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.3f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        foreach (var dance in await LoopDances()) client.Inventory.UpdateTaskInventory(box.LocalID, dance, sim, false);
        await Task.Delay(1000);
        var script = await UploadScript("Access dancer", DancerScript);
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        if (!await Heard(name + " ready", mark)) return $"ERR dancer {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
        if (hud)
        {
            client.Objects.AttachObject(sim, box.LocalID, AttachmentPoint.HUDCenter2, Quaternion.Identity);
            await Task.Delay(1500);
        }
        return $"dancer {name} local {box.LocalID} id {box.ID}{(hud ? " worn on HUD Center 2" : "")}";
    }

    static List<InventoryItem> loopDances;

    /// <summary>Two looping dances of the visitor's own, LoopA and LoopB (a chest swaying, two seconds, priority 3, in the
    /// viewer's .anim format), uploaded once: dance machines' dances loop, and this grid's copies of Second Life's own
    /// dances don't (dance1's says loop 0, 3 s), so a viewer stops them once they've played through, as it should.</summary>
    static async Task<List<InventoryItem>> LoopDances()
    {
        if (loopDances != null) return loopDances;
        var folder = client.Inventory.FindFolderForType(FolderType.Animation);
        var made = new List<InventoryItem>();
        foreach (var (name, sway) in new[] { ("LoopA", 0.2f), ("LoopB", -0.2f) })
        {
            var r = await client.Inventory.CreateItemFromAssetAsync(LoopDance(sway), name, "Sojourn Access test dance", AssetType.Animation,
                InventoryType.Animation, folder, new Permissions((uint)PermissionMask.All, (uint)PermissionMask.None, (uint)PermissionMask.None,
                    (uint)PermissionMask.All, (uint)PermissionMask.All), CancellationToken.None);
            if (!r.Success) throw new Exception($"the dance {name} didn't upload: {r.Status} {r.Error}");
            made.Add(new InventoryItem(r.ItemID)
            {
                Name = name, AssetUUID = r.AssetID, AssetType = AssetType.Animation, InventoryType = InventoryType.Animation,
                ParentUUID = folder, OwnerID = client.Self.AgentID, CreatorID = client.Self.AgentID,
                Permissions = new Permissions((uint)PermissionMask.All, 0, 0, (uint)PermissionMask.All, (uint)PermissionMask.All),
            });
        }
        return loopDances = made;
    }

    static byte[] LoopDance(float sway)
    {
        static ushort U16(float v, float lo, float hi) => (ushort)Math.Round((v - lo) / (hi - lo) * 65535);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)1); w.Write((ushort)0); w.Write(3); w.Write(2f);   // version, priority, duration
        w.Write((byte)0);                                                 // no emote
        w.Write(0f); w.Write(2f); w.Write(1); w.Write(0.3f); w.Write(0.3f);  // loop in, out, looping, ease in, out
        w.Write(1u);                                                      // hand pose
        w.Write(1);                                                       // one joint
        w.Write(Encoding.ASCII.GetBytes("mChest")); w.Write((byte)0);
        w.Write(3);                                                       // its priority
        var keys = new[] { (0f, 0f), (1f, sway), (2f, 0f) };
        w.Write(keys.Length);
        foreach (var (t, z) in keys) { w.Write(U16(t, 0, 2)); w.Write(U16(0, -1, 1)); w.Write(U16(0, -1, 1)); w.Write(U16(z, -1, 1)); }
        w.Write(0);                                                       // no position keys
        w.Write(0);                                                       // no constraints
        return ms.ToArray();
    }

    /// <summary>A dance ball as clubs have them: whoever sits on it is danced (LoopA in place of the sit), the animation
    /// permission given by sitting, and the dance stopped as they stand.</summary>
    static async Task<string> DanceBall(string rest)
    {
        if (NameAndPos(rest, "Access Dance Ball") is not var (name, pos)) return "ERR danceball [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.3f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        client.Objects.SetFlags(sim, box.LocalID, false, false, true, false);
        foreach (var dance in await LoopDances()) client.Inventory.UpdateTaskInventory(box.LocalID, dance, sim, false);
        await Task.Delay(1000);
        var script = await UploadScript("Access dance ball",
            "key sitter = NULL_KEY; "
            + "default { state_entry() { llSitTarget(<0, 0, 0.6>, ZERO_ROTATION); llSay(0, llGetObjectName() + \" ready\"); } "
            + "changed(integer c) { if (!(c & CHANGED_LINK)) return; key av = llAvatarOnSitTarget(); "
            + "if (av != NULL_KEY && sitter == NULL_KEY) { sitter = av; llRequestPermissions(av, PERMISSION_TRIGGER_ANIMATION); } "
            + "else if (av == NULL_KEY && sitter != NULL_KEY) { if (llGetPermissions() & PERMISSION_TRIGGER_ANIMATION) llStopAnimation(\"LoopA\"); "
            + "llSay(0, llGetObjectName() + \" let go\"); sitter = NULL_KEY; } } "
            + "run_time_permissions(integer p) { if (p & PERMISSION_TRIGGER_ANIMATION) { llStopAnimation(\"sit\"); llStartAnimation(\"LoopA\"); "
            + "llSay(0, llGetObjectName() + \" dancing\"); } } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        return await Heard(name + " ready", mark) ? $"danceball {name} local {box.LocalID} id {box.ID}"
            : $"ERR danceball {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    // Something that puts itself on you and leaves its pose on you (a blind tester's snow sled): touched, it asks
    // to attach; on you, it plays LoopA; "NAME off" on channel 7, anyone's, takes it off, its animation never stopped.
    static async Task<string> Sled(string rest)
    {
        if (NameAndPos(rest, "Access Sled") is not var (name, pos)) return "ERR sled [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.3f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        foreach (var dance in await LoopDances()) client.Inventory.UpdateTaskInventory(box.LocalID, dance, sim, false);
        client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.NextOwner, PermissionMask.All, true);
        await Task.Delay(1000);
        var script = await UploadScript("Access sled", """
            default
            {
                state_entry() { llListen(7, "", NULL_KEY, llGetObjectName() + " off"); llSay(0, llGetObjectName() + " ready"); }
                touch_start(integer n) { if (!llGetAttached()) llRequestPermissions(llDetectedKey(0), PERMISSION_ATTACH); }
                attach(key id) { if (id != NULL_KEY) llRequestPermissions(id, PERMISSION_ATTACH | PERMISSION_TRIGGER_ANIMATION); }
                run_time_permissions(integer p)
                {
                    if (llGetAttached() && (p & PERMISSION_TRIGGER_ANIMATION)) { llStartAnimation("LoopA"); llSay(0, llGetObjectName() + " on"); }
                    else if (p & PERMISSION_ATTACH) llAttachToAvatarTemp(ATTACH_RHAND);
                }
                listen(integer c, string n, key id, string msg) { if (llGetAttached()) { llSay(0, llGetObjectName() + " coming off"); llDetachFromAvatar(); } }
            }
            """);
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        return await Heard(name + " ready", mark) ? $"sled {name} local {box.LocalID} id {box.ID}"
            : $"ERR sled {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    // A walk-in portal (Sojourn Access's walks into portals, 2026-12-04): walking into it sends you to the point in its
    // description, in this region, by llTeleportAgent with PERMISSION_TELEPORT asked of each person the first time, as
    // Second Life's experience portals ask once. Solid at first; its owner's word on channel 7, "portal|NAME|vd" makes it
    // volume detect, "solid" solid again, "off" deaf to walking in, "on" listening again. A touch is said, not acted on.
    const string PortalScript = """
        integer on = TRUE;
        send(key k)
        {
            vector to = (vector)llGetObjectDesc();
            llSay(0, llGetObjectName() + " sending " + llKey2Name(k));
            llTeleportAgent(k, "", to, to + <1, 0, 0>);
        }
        default
        {
            state_entry() { llListen(7, "", llGetOwner(), ""); llSay(0, llGetObjectName() + " ready"); }
            collision_start(integer n)
            {
                key k = llDetectedKey(0);
                if (!on || llGetAgentSize(k) == ZERO_VECTOR) return;
                llSay(0, llGetObjectName() + " met " + llKey2Name(k));
                if (llGetPermissionsKey() == k && (llGetPermissions() & PERMISSION_TELEPORT)) send(k);
                else llRequestPermissions(k, PERMISSION_TELEPORT);
            }
            run_time_permissions(integer p) { if (p & PERMISSION_TELEPORT) send(llGetPermissionsKey()); }
            touch_start(integer n) { llSay(0, llGetObjectName() + " touched by " + llDetectedName(0)); }
            listen(integer c, string n, key id, string msg)
            {
                list w = llParseString2List(msg, ["|"], []);
                if (llList2String(w, 0) != "portal" || llList2String(w, 1) != llGetObjectName()) return;
                string cmd = llList2String(w, 2);
                if (cmd == "vd") llVolumeDetect(TRUE);
                else if (cmd == "solid") llVolumeDetect(FALSE);
                else if (cmd == "off") on = FALSE;
                else if (cmd == "on") on = TRUE;
                llSay(0, llGetObjectName() + " " + cmd);
            }
        }
        """;

    /// <summary>portal NAME X Y Z to TX TY TZ: an upright slab 0.3 m thick (facing east and west), 2 m wide and 3 m
    /// tall, its middle at X Y Z, sending whoever walks into it to TX TY TZ (PortalScript).</summary>
    static async Task<string> Portal(string rest)
    {
        int to = rest.IndexOf(" to ", StringComparison.Ordinal);
        var dest = to < 0 ? Array.Empty<string>() : rest[(to + 4)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (dest.Length != 3 || NameAndPos(rest[..to], "Access Portal") is not var (name, pos)) return "ERR portal [NAME] X Y Z to TX TY TZ";
        var sim = client.Network.CurrentSim;
        var slab = await RezBox(pos, new Vector3(0.3f, 2f, 3f));
        if (slab == null) return "ERR no object came back";
        Named(slab.LocalID, name);
        client.Objects.SetDescription(sim, slab.LocalID, $"<{dest[0]}, {dest[1]}, {dest[2]}>");
        var script = await UploadScript("Access portal", PortalScript);
        int mark = counter;
        client.Inventory.CopyScriptToTask(slab.LocalID, script, true);
        client.Objects.DeselectObject(sim, slab.LocalID);
        return await Heard(name + " ready", mark) ? $"portal {name} local {slab.LocalID} id {slab.ID}"
            : $"ERR portal {name} (local {slab.LocalID}) rezzed but its script didn't say it was ready";
    }

    /// <summary>sit ID: sat on that object, once the region has her on it (10 s at most).</summary>
    static async Task<string> SitOn(string rest)
    {
        if (!UUID.TryParse(rest.Trim(), out var id)) return "ERR sit ID";
        client.Self.RequestSit(id, Vector3.Zero);
        client.Self.Sit();
        for (int i = 0; i < 40 && client.Self.SittingOn == 0; i++) await Task.Delay(250);
        return client.Self.SittingOn != 0 ? $"sitting on {id}" : "ERR not seated after 10 s";
    }

    static async Task<string> Facebox(string rest)
    {
        if (NameAndPos(rest, "Access Facebox") is not var (name, pos)) return "ERR facebox [NAME] X Y Z";
        var sim = client.Network.CurrentSim;
        var box = await RezBox(pos, new Vector3(0.5f));
        if (box == null) return "ERR no object came back";
        Named(box.LocalID, name);
        var script = await UploadScript("Access facebox",
            "default { state_entry() { llSay(0, llGetObjectName() + \" ready\"); } "
            + "touch_start(integer n) { llSay(0, llGetObjectName() + \" touched face \" + (string)llDetectedTouchFace(0) + \" st \" + (string)llDetectedTouchST(0)); } }");
        int mark = counter;
        client.Inventory.CopyScriptToTask(box.LocalID, script, true);
        client.Objects.DeselectObject(sim, box.LocalID);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            lock (heard)
                if (heard.Any(l => l.Contains(name + " ready") && int.Parse(Regex.Match(l, "\"n\":(\\d+)").Groups[1].Value) > mark))
                    return $"facebox {name} local {box.LocalID} id {box.ID}";
        }
        return $"ERR facebox {name} (local {box.LocalID}) rezzed but its script didn't say it was ready";
    }

    // The notecard "Access Card", made once per run: an empty notecard item, then its text through the
    // UpdateNotecardAgentInventory capability (LibreMetaverse has no call for it; it's the script upload's protocol)
    static async Task<InventoryItem> Card()
    {
        if (card != null) return card;
        var folder = client.Inventory.FindFolderForType(FolderType.Notecard);
        var item = await client.Inventory.CreateItemAsync(folder, CardName, "Sojourn Access test notecard", AssetType.Notecard, UUID.Zero,
            InventoryType.Notecard, PermissionMask.All);
        if (item == null) throw new Exception("couldn't create the notecard");
        var body = Encoding.UTF8.GetBytes(CardText);
        var asset = Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + body.Length + "\n")
            .Concat(body).Concat(Encoding.UTF8.GetBytes("}\n")).ToArray();
        await UploadCard(item, asset);
        card = item;
        return item;
    }

    // nocopycard NAME TO: a notecard offered whose next owner may modify and transfer it but not copy it, so the one who
    // keeps it holds a no-copy item (what a test can't make of its own: an owner can't take copy off their own item)
    static async Task<string> NoCopyCard(string rest)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', parts[..^1]);
        var to = UUID.Parse(parts[^1]);
        var item = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.Notecard), name, "no copy for the next owner",
            AssetType.Notecard, UUID.Zero, InventoryType.Notecard, PermissionMask.Modify | PermissionMask.Transfer | PermissionMask.Move)
            ?? throw new Exception("couldn't create the notecard");
        await UploadCard(item, Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 8\nno copy\n}\n"));
        client.Inventory.GiveItem(item.UUID, item.Name, AssetType.Notecard, to, false);
        return "offered " + name;
    }

    // nomodcard NAME TO: the same with copy and transfer for the next owner but not modify, a creator's terms card as
    // bought things carry (the blind tester's in a sound box)
    static async Task<string> NoModCard(string rest)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', parts[..^1]);
        var to = UUID.Parse(parts[^1]);
        var item = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.Notecard), name, "no modify for the next owner",
            AssetType.Notecard, UUID.Zero, InventoryType.Notecard, PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move)
            ?? throw new Exception("couldn't create the notecard");
        await UploadCard(item, Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 9\nno modify\n}\n"));
        client.Inventory.GiveItem(item.UUID, item.Name, AssetType.Notecard, to, false);
        return "offered " + name;
    }

    // A notecard holding two items as the official viewer writes them (LLInventoryItem::exportLegacyStream, by hand:
    // LibreMetaverse's Encode isn't the same text), each in the text at its private-use place character
    static async Task<string> EmbedCard(string rest)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', parts[..^1]);
        var to = UUID.Parse(parts[^1]);
        var landmark = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.Landmark), name + " Landmark", "a place", AssetType.Landmark, UUID.Zero,
            InventoryType.Landmark, PermissionMask.All) ?? throw new Exception("couldn't create the landmark");
        var inner = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.Notecard), name + " Inner", "", AssetType.Notecard, UUID.Zero,
            InventoryType.Notecard, PermissionMask.All) ?? throw new Exception("couldn't create the inner notecard");
        await UploadCard(inner, Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 12\ninner words\n}\n"));
        static string Block(int index, InventoryItem it, string type) =>
            "{\next char index " + index + "\n\tinv_item\t0\n\t{\n\t\titem_id\t" + it.UUID + "\n\t\tparent_id\t" + UUID.Zero + "\n\tpermissions 0\n\t{\n"
            + "\t\tbase_mask\t7fffffff\n\t\towner_mask\t7fffffff\n\t\tgroup_mask\t00000000\n\t\teveryone_mask\t00000000\n\t\tnext_owner_mask\t7fffffff\n"
            + "\t\tcreator_id\t" + client.Self.AgentID + "\n\t\towner_id\t" + client.Self.AgentID + "\n\t\tlast_owner_id\t" + client.Self.AgentID + "\n\t\tgroup_id\t" + UUID.Zero + "\n\t}\n"
            + "\t\tasset_id\t" + it.AssetUUID + "\n\t\ttype\t" + type + "\n\t\tinv_type\t" + type + "\n\t\tflags\t00000000\n"
            + "\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t10\n\t}\n\t\tname\t" + it.Name + "|\n\t\tdesc\t" + it.Description + "|\n\t\tcreation_date\t1700000000\n\t}\n}\n";
        var inv = inner;
        var text = "Welcome to the harbour.\nGo there: " + char.ConvertFromUtf32(0x100000) + " today.\nAnd read this: " + char.ConvertFromUtf32(0x100001) + "\n";
        var asset = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 2\n" + Block(0, landmark, "landmark") + Block(1, inv, "notecard") + "}\nText length "
                    + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n";
        var outer = await client.Inventory.CreateItemAsync(client.Inventory.FindFolderForType(FolderType.Notecard), name, "embeds two", AssetType.Notecard, UUID.Zero,
            InventoryType.Notecard, PermissionMask.All) ?? throw new Exception("couldn't create the notecard");
        await UploadCard(outer, Encoding.UTF8.GetBytes(asset));
        client.Inventory.GiveItem(outer.UUID, outer.Name, AssetType.Notecard, to, false);
        return "offered " + name;
    }

    static async Task UploadCard(InventoryItem item, byte[] asset)
    {
        var cap = client.Network.CurrentSim.Caps.CapabilityURI("UpdateNotecardAgentInventory");
        if (cap != null)
        {
            using var http = new HttpClient();
            var req = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><map><key>item_id</key><uuid>{item.UUID}</uuid></map></llsd>";
            var first = await (await http.PostAsync(cap, new StringContent(req, Encoding.UTF8, "application/llsd+xml"))).Content.ReadAsStringAsync();
            var uploader = Regex.Match(first, "<key>uploader</key>\\s*<(?:uri|string)>([^<]+)<").Groups[1].Value;
            if (uploader.Length > 0)
            {
                var done = await (await http.PostAsync(WebUtility.HtmlDecode(uploader), new ByteArrayContent(asset))).Content.ReadAsStringAsync();
                if (!done.Contains("complete")) Console.WriteLine("notecard text upload: " + done);
                if (Regex.Match(done, "<key>new_asset</key>\\s*<uuid>([^<]+)<") is { Success: true } made) item.AssetUUID = new UUID(made.Groups[1].Value);
            }
            else Console.WriteLine("notecard text upload refused: " + first);
        }
    }

    static string Cleanup()
    {
        var sim = client.Network.CurrentSim;
        var trash = client.Inventory.FindFolderForType(FolderType.Trash);
        List<uint> ids;
        lock (rezzed) { ids = rezzed.ToList(); rezzed.Clear(); }
        foreach (var id in ids)
            client.Inventory.RequestDeRezToInventory(id, DeRezDestination.AgentInventoryTake, trash, UUID.Random());
        return $"took {ids.Count}";
    }

    static void Named(uint localId, string name)
    {
        client.Objects.SetName(client.Network.CurrentSim, localId, name);
        lock (rezzed) { named[localId] = name; namedIn[localId] = client.Network.CurrentSim.Handle; }
    }

    // the region each named thing was rezzed in: a local id means something only there, so derez NAME takes only the
    // current region's (the test road has pieces either side of a border)
    static readonly Dictionary<uint, ulong> namedIn = new();

    // By the name we gave it, not the world's copy: object updates carry no owner and names only come with properties
    // asked for, so matching those found nothing and things meant to be gone stayed out for later steps (a sofa left
    // 10 m behind the sound-as-a-map marks, its seat cue rightly from behind).
    static string Derez(string name)
    {
        var trash = client.Inventory.FindFolderForType(FolderType.Trash);
        List<uint> ids;
        ulong here = client.Network.CurrentSim.Handle;
        lock (rezzed)
        {
            ids = named.Where(kv => kv.Value == name && (!namedIn.TryGetValue(kv.Key, out var h) || h == here)).Select(kv => kv.Key).ToList();
            foreach (var id in ids) { named.Remove(id); rezzed.Remove(id); namedIn.Remove(id); }
        }
        foreach (var id in ids)
            client.Inventory.RequestDeRezToInventory(id, DeRezDestination.AgentInventoryTake, trash, UUID.Random());
        return $"derezzed {ids.Count}";
    }
}
