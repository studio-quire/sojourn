using System.Globalization;
using Sojourn.Core.Agents;
using Vector2 = System.Numerics.Vector2;

namespace Sojourn.Access.Walk;

/// <summary>
/// Coming onto land where she may rez (docs/access-app.md > Walk mode > Land where you can rez; the blind tester, driving
/// a long road, wondered which regions she could rez in, and asked for a sound and words): four times a second,
/// the parcel she's on as the region last described it (RezLand.At); one she's come onto is judged once the region's news
/// of it has come since (it sends it as she steps on: 3 s at most), and once an arrival's own lines have been said (3 s
/// after a region changes or a teleport, 8 after the login, when her groups have come; a seated crossing's line first).
/// RezCue decides whether it's said; with the cue on (walk_rez, both by default), the sound (RezLand) and the line in turn,
/// as an arrival is said, in the nearby chat history too. Said while the app steers a drive as well: it's what she wants
/// to know along a road, it waits for the drive's own lines rather than cutting in, and a string of such land is one line.
/// Every judgement of land she may rez on goes in the session log (`rez land:`).
/// </summary>
public sealed partial class WalkMode
{
    /// <summary>Land where she may rez, as the session knows it, and the region's parcels asked for (`//rezzones`).</summary>
    public RezLand Rez { get; }

    /// <summary>A line of the app's own that comes by itself, said in turn after what's being said (as an arrival is), and
    /// written in the nearby chat history.</summary>
    public Action<string>? InTurnOwn { get; set; }

    /// <summary>The last line said of land where she may rez (or that would have been, its cue off), for the agent API:
    /// one from an incognito spell only while that spell lasts and lets the assistant see, as an IM line from one is
    /// (PrivateMode.ShownSpell), so it doesn't name the spell's parcel or region afterwards (Neon's audit).</summary>
    public string? RezLastLine => Shown(_rezLast);
    volatile SaidIn? _rezLast;

    readonly RezCue _rezCue = new();

    /// <summary>The scripted test's (//rezforget, with SOJOURN_TEST_REZ=1): nothing said of such land remembered, no
    /// description counted as recent (a list asks the region for every parcel), and the parcel she's on judged again as if
    /// arriving.</summary>
    public void RezForget()
    {
        _rezCue.Forget();
        Rez.Forget();
        (_rezOn, _rezComing, _rezFresh) = (null, null, true);
    }

    const long RezEvery = 250, RezSettle = 3000, RezSettleLogin = 8000, RezNewsWait = 3000;
    const float RezJump = 50f;   // metres between two looks a quarter of a second apart: a teleport, never a drive
    long _rezAt, _rezArrivedAt, _rezSettle;
    ulong _rezRegion;
    Vector2? _rezGlobal;
    (ulong Region, int Id)? _rezOn;
    (ulong Region, int Id, long Since)? _rezComing;
    bool _rezFresh = true;   // nothing judged since the login or a teleport: no string carries over

    void RezTick(Body b, long now)
    {
        if (now - _rezAt < RezEvery) return;
        _rezAt = now;
        if (S.Client is not { } c) return;
        var g = Global(b);
        bool first = _rezRegion == 0, jump = _rezGlobal is { } was && Vector2.Distance(g, was) > RezJump;
        if (first || jump) _rezFresh = true;
        if (first || jump || b.Region != _rezRegion)
        {
            _rezArrivedAt = now;
            _rezSettle = first ? RezSettleLogin : RezSettle;
        }
        (_rezRegion, _rezGlobal) = (b.Region, g);
        LibreMetaverse.Simulator? sim = null;
        lock (c.Network.Simulators) sim = c.Network.Simulators.FirstOrDefault(x => x.Handle == b.Region && x.Connected);
        // (not described yet: the region's news of it comes as she steps on. Until then she's on what she was)
        if (sim == null || Rez.At(sim, b.Pos.X, b.Pos.Y) is not { } parcel) return;
        var key = (sim.Handle, parcel.LocalID);
        if (_rezOn == key) { _rezComing = null; return; }
        if (_rezComing is not { } coming || (coming.Region, coming.Id) != key) _rezComing = coming = (key.Handle, key.LocalID, now);
        if (Rez.DescribedAt(key.Handle, key.LocalID) < coming.Since - 500 && now - coming.Since < RezNewsWait) return;
        if (now - _rezArrivedAt < _rezSettle || _crossed != null) return;
        _rezComing = null;
        _rezOn = key;
        var right = Rez.RightOn(c, parcel);
        bool whole = right.May && right.Who != RezRights.Who.Owner && Rez.Whole(c, sim, parcel, right);
        var v = _rezCue.Entered(now, sim.Handle, parcel.LocalID, right, whole, _rezFresh);
        _rezFresh = false;
        if (!right.May) return;
        var group = right.Group != LibreMetaverse.UUID.Zero ? S.Parcels.GroupName(right.Group) : "";
        var name = string.IsNullOrWhiteSpace(parcel.Name) ? "" : parcel.Name.Trim();
        Note(string.Create(CultureInfo.InvariantCulture, $"rez land: {(name.Length > 0 ? name : "unnamed")} ({parcel.LocalID}) in {sim.Name}: {right.Word}"
            + $"{(group.Length > 0 ? $" ({group})" : "")}{(whole ? ", all its region" : "")}; {(v.Say == RezCue.Say.No ? "not said" : "said")}: {v.Why}"
            + $"; she at {b.Pos.X:0},{b.Pos.Y:0},{b.Pos.Z:0}{(b.Sitting ? $" on {b.SeatName ?? "a seat"}" : "")}{(_convoy != null ? ", the app driving" : "")}"));
        if (v.Say == RezCue.Say.No) return;
        var line = RezCue.Line(v.Say, name, sim.Name, right, group);
        _rezLast = new(line, S.Private.Spell);
        if (_set.WalkSound("rez")) Sounds.Play(CueSounds.Cue.RezLand, _set.WalkLevel("rez"), null);
        if (!_set.WalkText("rez")) return;
        if (InTurnOwn is { } say) say(line);
        else ByItself(line);
    }
}
