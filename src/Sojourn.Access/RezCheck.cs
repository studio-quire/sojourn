using System.Globalization;
using LibreMetaverse;
using Sojourn.Access.Walk;
using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access;

/// <summary>
/// Land where she may rez, checked without a grid (`SojournAccess --rez-check`; exit code: the number failed): her right
/// on a parcel as the viewer decides it (RezRights), the region's land in pieces from made-up overlays, a description
/// fitting them, when coming onto such land is said (RezCue) and in what words, the list's places and their order, how
/// many asks a list of a made-up busy region takes and about how long, the SLurl's form, and the sound's loudness.
/// What they can't show: what Second Life's regions send, and how fast (the scripted step, "land where she may rez",
/// on the local grid; her logs' `rez zones:` lines on Second Life). Claude Opus 5.5.
/// </summary>
static class RezCheck
{
    internal const string Arg = "--rez-check";

    internal static int Run()
    {
        int failed = 0;
        void Check(string what, bool ok, string detail)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: {detail}");
            if (!ok) failed++;
        }

        // --- her right, as the viewer decides -------------------------------------------------------------------------------
        var me = UUID.Random();
        var other = UUID.Random();
        var builders = UUID.Random();   // a group she's in, with no special powers
        var club = UUID.Random();       // a group she's in whose role lets her rez on its land
        var strangers = UUID.Random();  // a group she isn't in
        GroupPowers? Powers(UUID g) => g == builders ? GroupPowers.None : g == club ? GroupPowers.AllowRez : null;
        RezRights.Right R(UUID owner, UUID group, ParcelFlags flags, UUID active) => RezRights.Of(owner, group, flags, me, active, Powers);
        string W(RezRights.Right r) => $"{r.Word}{(r.Group != UUID.Zero ? $" ({Name(r.Group)})" : "")}, may {r.May}, now {r.Now}";
        string Name(UUID g) => g == builders ? "Builders" : g == club ? "Club" : g == strangers ? "Strangers" : g.ToString();
        var open = R(other, UUID.Zero, ParcelFlags.CreateObjects, UUID.Zero);
        Check("open to everyone: anyone may", open is { Who: RezRights.Who.Everyone, Now: true }, W(open));
        var shut = R(other, builders, ParcelFlags.AllowFly, builders);
        Check("someone's land, nobody else may build, whatever her tag", !shut.May, W(shut));
        var tagOn = R(other, builders, ParcelFlags.CreateGroupObjects, builders);
        Check("its group may, and she wears its tag: now", tagOn is { Who: RezRights.Who.Group, Now: true, TagNeeded: false } && tagOn.Group == builders, W(tagOn));
        var tagOff = R(other, builders, ParcelFlags.CreateGroupObjects, club);
        Check("its group may, she's in it, another tag on: once she wears its tag", tagOff is { Who: RezRights.Who.Group, May: true, Now: false, TagNeeded: true }, W(tagOff));
        var noTag = R(other, builders, ParcelFlags.CreateGroupObjects, UUID.Zero);
        Check("... no tag at all: the same", noTag.TagNeeded && noTag.May, W(noTag));
        var notIn = R(other, strangers, ParcelFlags.CreateGroupObjects, UUID.Zero);
        Check("its group may, she isn't in it: not", !notIn.May, W(notIn));
        var power = R(club, club, ParcelFlags.None, UUID.Zero);
        Check("a group's land, her role there lets her: now, no tag needed", power is { Who: RezRights.Who.GroupPower, Now: true } && power.Group == club, W(power));
        var noPower = R(builders, builders, ParcelFlags.None, builders);
        Check("a group's land, her role doesn't let her, nor its flags: not, even with its tag", !noPower.May, W(noPower));
        var hers = R(me, UUID.Zero, ParcelFlags.None, UUID.Zero);
        Check("her own: hers", hers is { Who: RezRights.Who.Owner, Now: true }, W(hers));
        var publicLand = R(UUID.Zero, UUID.Zero, ParcelFlags.None, UUID.Zero);
        Check("public land (no owner): anyone may", publicLand.Who == RezRights.Who.Everyone, W(publicLand));
        Check("not logged in: nothing", !RezRights.Of(other, UUID.Zero, ParcelFlags.CreateObjects, UUID.Zero, UUID.Zero, Powers).May, "");

        // --- the region's land in pieces, from its overlay --------------------------------------------------------------------
        const int per = RezLand.Per;
        var parcelAt = new int[per * per];   // a made-up region: parcel 1 everywhere, 2 a block in the south-west, 3 in two places
        void Block(int id, int x0, int y0, int x1, int y1) { for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) parcelAt[y * per + x] = id; }
        Block(1, 0, 0, per, per);
        Block(2, 4, 4, 12, 10);
        Block(3, 30, 30, 34, 34);
        Block(3, 50, 10, 52, 12);
        var overlay = Overlay(parcelAt);
        var pieces = RezRights.Pieces(overlay, per, out int n);
        Check("the overlay's pieces: the big parcel, a block, and a parcel in two places as two", pieces != null && n == 4, $"{n} pieces");
        Check("... a piece is one parcel's cells, all of them", pieces != null && Enumerable.Range(0, per * per).GroupBy(i => pieces[i]).All(g => g.Select(i => parcelAt[i]).Distinct().Count() == 1), "");
        Check("no overlay yet (all 0): none", RezRights.Pieces(new byte[per * per], per, out _) == null, "");
        var sizes = new int[n];
        foreach (var k in pieces!) sizes[k]++;
        var covers = new HashSet<int>();
        Check("a description of the block fits its piece", RezRights.Fits(Bitmap(parcelAt, 2), pieces, sizes, covers) && covers.Count == 1, $"covers {covers.Count}");
        Check("the parcel in two places fits both its pieces", RezRights.Fits(Bitmap(parcelAt, 3), pieces, sizes, covers) && covers.Count == 2, $"covers {covers.Count}");
        var half = (int[])parcelAt.Clone();
        for (int y = 4; y < 10; y++) for (int x = 8; x < 12; x++) half[y * per + x] = 1;
        Check("a description from before the block was divided doesn't fit it", !RezRights.Fits(Bitmap(half, 2), pieces, sizes, covers), "");
        var grown = (int[])parcelAt.Clone();
        for (int x = 12; x < 14; x++) grown[4 * per + x] = 2;
        Check("... nor one from before it grew", !RezRights.Fits(Bitmap(grown, 2), pieces, sizes, covers), "");
        Check("a point in the block is in its bitmap, one beside it isn't", RezRights.Has(Bitmap(parcelAt, 2), 20, 20) && !RezRights.Has(Bitmap(parcelAt, 2), 50, 20), "");

        // --- asking about a busy region's parcels ---------------------------------------------------------------------------
        var usual = MadeUpRegion(new Random(3), new[] { 8, 12, 16 }, out int usualParcels);
        var usualPieces = RezRights.Pieces(Overlay(usual), per, out int usualN)!;
        var (usualAsks, usualRounds) = Asked(usual, usualPieces, usualN, answered: _ => true);
        Check("a made-up region of lots 32 to 64 m a side: one ask a piece", usualAsks == usualN,
            Inv($"{usualParcels} parcels: {usualAsks} asks in {usualRounds} rounds of {RezLand.InFlight}, {usualRounds * 0.25:0} to {usualRounds * 1.0:0} s at a quarter to a whole second a round trip"));
        var busy = MadeUpRegion(new Random(7), new[] { 4, 8 }, out int parcels);
        var busyPieces = RezRights.Pieces(Overlay(busy), per, out int busyN)!;
        var (asks, rounds) = Asked(busy, busyPieces, busyN, answered: _ => true);
        Check("a busy made-up region: one ask a piece, every one answered", asks == busyN, Inv($"{parcels} parcels in {busyN} pieces: {asks} asks in {rounds} rounds of {RezLand.InFlight}"));
        Console.WriteLine(Inv($"     (at a quarter to a whole second a round trip, as a region's event queue answers: {rounds * 0.25:0} to {rounds * 1.0:0} s)"));
        var (slowAsks, _) = Asked(busy, busyPieces, busyN, answered: k => k % 5 != 0);
        int silent = busyPieces.Distinct().Count(k => k % 5 == 0);
        Check("... a fifth never answered: those asked once more at most, then given up", slowAsks > busyN && slowAsks <= busyN + silent, Inv($"{slowAsks} asks, {silent} silent"));
        var cells = Enumerable.Range(0, per * per).ToArray();
        var (cellAsks, _) = Asked(busy, cells, per * per, answered: _ => true);
        Check("no overlay: cells asked in turn, nearest first, each answer covering its parcel", cellAsks < parcels * 4, Inv($"{cellAsks} asks for {parcels} parcels"));
        var plan = new RezLand.Plan(busyPieces, busyN, new Vector2(128, 128));
        var first = plan.Next(0, RezLand.InFlight, 5000);
        Check("the nearest asked first", first.Count == RezLand.InFlight && first.Contains(busyPieces[32 * per + 32]), string.Join(", ", first));

        // --- when it's said ---------------------------------------------------------------------------------------------------
        const ulong bay = 1, isle = 2;
        var cue = new RezCue();
        long t = 1_000_000;
        var said = new List<string>();
        void On(string what, ulong region, int id, RezRights.Right r, bool whole, bool arrived, RezCue.Say expect, long at)
        {
            var v = cue.Entered(at, region, id, r, whole, arrived);
            said.Add($"{what}: {v.Say} ({v.Why})");
            Check(what, v.Say == expect, $"{v.Say}: {v.Why}");
        }
        On("arriving on land open to everyone: said", bay, 10, open, false, true, RezCue.Say.Here, t);
        On("onto land nobody may build on: not", bay, 11, shut, false, false, RezCue.Say.No, t + 5_000);
        On("back onto the first, a minute on: not again within 10 minutes", bay, 10, open, false, false, RezCue.Say.No, t + 60_000);
        On("... 10 minutes on: said again", bay, 10, open, false, false, RezCue.Say.Here, t + RezCue.Again + 1);
        t += RezCue.Again + 1;
        On("a string: straight onto another open to everyone, 8 s later: not", bay, 12, open, false, false, RezCue.Say.No, t + 8_000);
        On("... and another, 8 s on: not", bay, 13, open, false, false, RezCue.Say.No, t + 16_000);
        On("... onto its group's land, with its tag on: another right, said", bay, 14, tagOn, false, false, RezCue.Say.Here, t + 24_000);
        On("... then open land again, just after: said (another right than the last)", bay, 15, open, false, false, RezCue.Say.Here, t + 30_000);
        On("... and open land on, 20 s later: a string, not", bay, 16, open, false, false, RezCue.Say.No, t + 50_000);
        On("... and more of it, over a minute after the last said: said", bay, 17, open, false, false, RezCue.Say.Here, t + 91_000);
        On("over the border onto the next region's open land: a new region, said", isle, 20, open, false, false, RezCue.Say.Here, t + 95_000);
        On("her own land: not", isle, 21, hers, false, false, RezCue.Say.No, t + 100_000);
        On("a teleport onto land open to everyone, from such land: arrived, said", bay, 18, open, false, true, RezCue.Say.Here, t + 102_000);
        var sandbox = new RezCue();
        On2(sandbox, "a sandbox region, all of it open: said once, arriving", 3, 1, open, true, true, RezCue.Say.Region, t);
        On2(sandbox, "... its other parcels, walked onto: not", 3, 2, open, true, false, RezCue.Say.No, t + 30_000);
        On2(sandbox, "... back there by teleport 5 minutes on: not", 3, 1, open, true, true, RezCue.Say.No, t + 300_000);
        On2(sandbox, "... 11 minutes on: said", 3, 2, open, true, true, RezCue.Say.Region, t + 660_000);
        void On2(RezCue c, string what, ulong region, int id, RezRights.Right r, bool whole, bool arrived, RezCue.Say expect, long at)
        {
            var v = c.Entered(at, region, id, r, whole, arrived);
            Check(what, v.Say == expect, $"{v.Say}: {v.Why}");
        }
        sandbox.Forget();
        On2(sandbox, "forgotten (the scripted test's //rezforget): said again", 3, 2, open, true, true, RezCue.Say.Region, t + 661_000);

        // --- the words ------------------------------------------------------------------------------------------------------
        void Words(string what, string got, string want) => Check(what, got == want, got);
        Words("everyone", RezCue.Line(RezCue.Say.Here, "Rez Zone North", "Bay City", open, ""), "You can rez here: Rez Zone North.");
        Words("its group, tag on", RezCue.Line(RezCue.Say.Here, "Corner Lot", "Bay City", tagOn, "Builders"), "You can rez here as a member of Builders: Corner Lot.");
        Words("its group, tag needed", RezCue.Line(RezCue.Say.Here, "Corner Lot", "Bay City", tagOff, "Builders"), "You can rez here once you wear the Builders tag: Corner Lot.");
        Words("a group's land by her role", RezCue.Line(RezCue.Say.Here, " Club House ", "Bay City", power, "Club"), "You can rez here as a member of Club: Club House.");
        Words("no name", RezCue.Line(RezCue.Say.Here, "", "Bay City", open, ""), "You can rez here.");
        Words("all the region", RezCue.Line(RezCue.Say.Region, "Sandbox", "Sandbox Island", open, ""), "You can rez anywhere in Sandbox Island.");
        Words("the list's who: anyone", RezCue.Who(open, "") + RezCue.Returned(10), "for anyone, objects returned after 10 minutes");
        Words("... the group's, tag needed", RezCue.Who(tagOff, "Builders"), "for the group Builders, once you wear its tag");
        Words("... two hours' return", RezCue.Returned(120), ", objects returned after 2 hours");
        Words("... an hour's", RezCue.Returned(60), ", objects returned after an hour");
        Words("... none", RezCue.Returned(0), "");
        Words("an SLurl, as a route writes it", Places.Slurl("Bay City", 128.4, 40.6, 22.4), "http://maps.secondlife.com/secondlife/Bay%20City/128/41/22");
        Words("... without a height", Places.Slurl("Bay City", 10, 20, null), "http://maps.secondlife.com/secondlife/Bay%20City/10/20");
        var back = Places.Parse(Places.Slurl("Bay City", 128, 40, 22));
        Check("... read back by //tp", back is { Region: "Bay City", X: 128, Y: 40, Z: 22 }, back?.ToString() ?? "not read");

        // --- the list's places ----------------------------------------------------------------------------------------------
        var a = new Parcel(2) { Name = "Block", Bitmap = Bitmap(parcelAt, 2), OwnerID = other, Flags = ParcelFlags.CreateObjects, OtherCleanTime = 10 };
        var b = new Parcel(3) { Name = "Split", Bitmap = Bitmap(parcelAt, 3), OwnerID = other, GroupID = builders, Flags = ParcelFlags.CreateGroupObjects,
            Landing = LandingType.LandingPoint, UserLocation = new LibreMetaverse.Vector3(202, 42, 30) };
        var big = new Parcel(1) { Name = "Main", Bitmap = Bitmap(parcelAt, 1), OwnerID = other };
        // (she at 190, 42: the split one's small piece 10 m east, the block 140 m west; its landing point in the small piece)
        var zones = RezLand.Zones(new[] { big, a, b }, p => R(p.OwnerID, p.GroupID, p.Flags, UUID.Zero), new Vector2(190, 42));
        Check("the places to rez, nearest first: the split one, then the block, not the shut main parcel", zones.Select(z => z.Id).SequenceEqual(new[] { 3, 2 }),
            string.Join(", ", zones.Select(z => Inv($"{z.Name} {z.Distance:0} m"))));
        var split = zones.First(z => z.Id == 3);
        Check("... the split one by its piece near her, 10 m off, walked to the middle of its cell nearest her", split.Distance is > 9.9f and < 10.1f && split.Walk == new Vector2(202, 42),
            Inv($"{split.Distance:0.0} m, walk to {split.Walk.X:0},{split.Walk.Y:0}"));
        Check("... its place is its landing point, there in its cells", split.Place.X == 202 && split.Place.Y == 42 && split.Place.Z == 30, Inv($"{split.Place}"));
        var block = zones.First(z => z.Id == 2);
        Check("... the block's place is in its middle, its height not known", block.Place.X is > 28 and < 36 && block.Place.Y is > 24 and < 32 && float.IsNaN(block.Place.Z),
            Inv($"{block.Place}"));
        var inside = RezLand.Zones(new[] { a }, p => open, new Vector2(30, 30));
        Check("standing in it: here", inside[0].Distance == 0, Inv($"{inside[0].Distance}"));

        // --- the sound ------------------------------------------------------------------------------------------------------
        var rez = CueSounds.Render(CueSounds.Cue.RezLand);
        double loud = Sound.Loudness.Of(rez, 48000) - Sound.Loudness.Of(CueSounds.Render(CueSounds.Cue.EarIm), 48000);
        Check("the sound as loud as the IM's bells, within a decibel", Math.Abs(loud) <= 1, Inv($"{loud:+0.0;-0.0} dB"));
        Check("... half a second or so, not clipping", rez.Length <= 48000 * 0.6 && rez.Max(Math.Abs) < 0.9f, Inv($"{rez.Length / 48} ms, peak {rez.Max(Math.Abs):0.00}"));

        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }

    /// <summary>An overlay from each cell's parcel: a line on a cell's west or south edge where the land beside it is another's
    /// (and along the region's own edges), as a region draws it.</summary>
    static byte[] Overlay(int[] parcelAt)
    {
        const int per = RezLand.Per;
        var o = new byte[per * per];
        for (int i = 0; i < o.Length; i++)
        {
            int x = i % per, y = i / per;
            if (x == 0 || parcelAt[i - 1] != parcelAt[i]) o[i] |= 0x40;
            if (y == 0 || parcelAt[i - per] != parcelAt[i]) o[i] |= 0x80;
            o[i] |= 0x01;
        }
        return o;
    }

    static byte[] Bitmap(int[] parcelAt, int id)
    {
        var bm = new byte[parcelAt.Length / 8];
        for (int i = 0; i < parcelAt.Length; i++) if (parcelAt[i] == id) bm[i / 8] |= (byte)(1 << (i % 8));
        return bm;
    }

    /// <summary>A made-up region: lots of these sizes (cells a side, 4 m each) tiled over it, the later ones in what's left; how
    /// many parcels. Of 16 and 32 m, busier than most of the mainland.</summary>
    static int[] MadeUpRegion(Random rnd, int[] sizes, out int parcels)
    {
        const int per = RezLand.Per;
        var at = new int[per * per];
        int id = 1;
        for (int y = 0; y < per; y += 4)
            for (int x = 0; x < per; x += 4)
            {
                int w = sizes[rnd.Next(sizes.Length)], h = sizes[rnd.Next(sizes.Length)];
                if (at[y * per + x] != 0) continue;
                id++;
                for (int yy = y; yy < Math.Min(per, y + h); yy++)
                    for (int xx = x; xx < Math.Min(per, x + w); xx++)
                        if (at[yy * per + xx] == 0) at[yy * per + xx] = id;
            }
        parcels = at.Distinct().Count();
        return at;
    }

    /// <summary>A survey's asks and rounds over a made-up region, each round answering at once what was asked (where
    /// <paramref name="answered"/> says so, by the piece), as RezLand.SurveyAsync asks.</summary>
    static (int Asks, int Rounds) Asked(int[] parcelAt, int[] pieces, int n, Func<int, bool> answered)
    {
        var plan = new RezLand.Plan(pieces, n, new Vector2(128, 128));
        int asks = 0, rounds = 0;
        long now = 0;
        while (rounds < 10_000)
        {
            var ask = plan.Next(now, RezLand.InFlight, 5000);
            if (ask.Count == 0 && plan.Waiting(now, 5000) == 0) break;
            rounds++;
            asks += ask.Count;
            foreach (var k in ask)
            {
                if (!answered(k)) continue;
                var (x, y) = plan.Cell(k);
                int parcel = parcelAt[y * RezLand.Per + x];
                for (int i = 0; i < parcelAt.Length; i++) if (parcelAt[i] == parcel) plan.Covered[pieces[i]] = true;
            }
            now += ask.Count > 0 && ask.All(answered) ? 300 : 1000;
        }
        return (asks, rounds);
    }

    static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
