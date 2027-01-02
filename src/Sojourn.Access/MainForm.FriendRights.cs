using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// A friend's rights beside the Friends list, as Radegast has them (the blind tester's ask: its check boxes
/// are easier to check and set than a menu): for the friend the list is on, three boxes for what she lets them do (see
/// when she's online, find her on the map, edit her objects), a Tab on from the list, Space changing one; then three for
/// what they let her do, which only they can change. A box shows what the grid has set: Space asks for the change, and
/// the box changes once the grid says it's done (or the op's own copy, when the grid sends no word), with a line saying
/// what they may do now; refused, it stays as it was and says why. Radegast's boxes seemed not to take till a relog.
///
/// A permission change waits for the person's own press. A Space or click from her own hand, at the standard a
/// confirmation's answer is held to (RealInput.Confirms: hardware, fresh, after the focus settled), is that press, so it
/// runs at once; anything else (a braille display's key, a UI Automation toggle, a program's key) goes through the gate
/// to her confirmation in Notices. Granting edit rights is confirmed even from her own key, as the official viewer asks
/// before it (GrantModifyRights), its warning in the confirmation; taking them away isn't, nor the other two either
/// way (the coordinator's call: where there are trade-offs, what other viewers do). The menu's What they may
/// do goes the same way.
/// </summary>
public sealed partial class MainForm
{
    FlowLayoutPanel _rightsPanel = null!;
    CheckBox _givesOnline = null!, _givesMap = null!, _givesEdit = null!, _hasOnline = null!, _hasMap = null!, _hasEdit = null!;
    /// <summary>Our own code setting a box (a change made any other way is put back).</summary>
    bool _rightsSetting;
    bool _rightsBusy;

    /// <summary>How a box or a menu item was pressed: her own press (as a confirmation's answer is judged), her own key
    /// refused only for its moment (held down, or just as something changed: a notice's coming or going within 0.7 s moves
    /// what every answer waits for), or anything else.</summary>
    enum RightPress { Own, TooSoon, Other }

    /// <summary>The press being handled, judged now (before any await or window closing).</summary>
    static RightPress HowPressed() => RealInput.Confirms ? RightPress.Own
        : RealInput.Person && RealInput.Refused is Refusal.FocusMoved or Refusal.Held ? RightPress.TooSoon : RightPress.Other;

    /// <summary>One of her boxes: the right, the op's argument for it.</summary>
    sealed record GivenRight(FriendRights Bit, string Arg);

    /// <summary>The panel of boxes, hidden until the list is on a friend.</summary>
    Control BuildFriendRights()
    {
        CheckBox Box(string name, string described, object? tag)
        {
            var b = new CheckBox { Name = name, AutoSize = true, AutoCheck = false, UseMnemonic = false, Tag = tag, Margin = new Padding(3, 2, 3, 2) };
            EditorForm.Describe(b, described);
            b.Click += (_, _) => RightBoxPressed(b, HowPressed());
            b.CheckedChanged += (_, _) =>
            {
                if (_rightsSetting) return;
                // (set some other way than her press: a UI Automation toggle) the grid's state back, and asked as any caller's
                ShowRights();
                RightBoxPressed(b, RightPress.Other);
            };
            return b;
        }
        _givesOnline = Box("friendGivesOnline", "Whether they see you online in their Friends list.", new GivenRight(FriendRights.CanSeeOnline, "online"));
        _givesMap = Box("friendGivesMap", "Only while they may see when you're online.", new GivenRight(FriendRights.CanSeeOnMap, "map"));
        _givesEdit = Box("friendGivesEdit", "Lets them change, delete or take any of your objects in world.", new GivenRight(FriendRights.CanModifyObjects, "modify"));
        _hasOnline = Box("friendHasOnline", "Only they can change this.", null);
        _hasMap = Box("friendHasMap", "Only they can change this.", null);
        _hasEdit = Box("friendHasEdit", "Only they can change this.", null);
        _rightsPanel = new FlowLayoutPanel
        {
            Name = "friendRights", FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoScroll = true,
            Dock = DockStyle.Fill, Visible = false, Margin = new Padding(6, 0, 0, 0),
        };
        var boxes = new[] { _givesOnline, _givesMap, _givesEdit, _hasOnline, _hasMap, _hasEdit };
        for (int i = 0; i < boxes.Length; i++) boxes[i].TabIndex = i;
        _rightsPanel.Controls.AddRange(boxes);
        _friends.SelectedIndexChanged += (_, _) => ShowRights();
        return _rightsPanel;
    }

    /// <summary>On the session: the boxes follow the grid's word on a friend's rights, whichever way and whoever changed them.</summary>
    void StartFriendRights()
    {
        Host!.Session.People.RightsChanged += id =>
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (FriendOn()?.UUID == id) ShowRights(); });
        };
    }

    /// <summary>The friend the list is on, as the grid has them (their rights current), or null.</summary>
    FriendInfo? FriendOn()
    {
        var item = _friends.FocusedItem ?? (_friends.SelectedItems.Count > 0 ? _friends.SelectedItems[0] : null);
        return item?.Tag is Friend f && _ops?.Client is { } c && c.Friends.FriendList.TryGetValue(f.Id, out var info) ? info : null;
    }

    string FriendNameOn(FriendInfo f) =>
        (_friends.FocusedItem ?? (_friends.SelectedItems.Count > 0 ? _friends.SelectedItems[0] : null))?.Tag is Friend row && row.Id == f.UUID ? row.Name
        : Host!.Session.People.NameOf(f.UUID);

    /// <summary>The boxes as the grid has the rights of the friend the list is on (words only changed where they differ, so a
    /// box she's on isn't read again for nothing).</summary>
    void ShowRights()
    {
        if (_rightsPanel == null) return;
        var f = FriendOn();
        if (f == null) { _rightsPanel.Visible = false; return; }
        var name = FriendNameOn(f);
        _rightsSetting = true;
        try
        {
            static void Set(CheckBox b, string text, bool on)
            {
                if (b.Text != text) { b.Text = text; b.AccessibleName = text; }
                if (b.Checked != on) b.Checked = on;
            }
            var gives = f.TheirFriendRights;
            var has = f.MyFriendRights;
            Set(_givesOnline, $"{name} may see when you're online", (gives & FriendRights.CanSeeOnline) != 0);
            Set(_givesMap, $"{name} may find you on the map", (gives & FriendRights.CanSeeOnMap) != 0);
            Set(_givesEdit, $"{name} may edit your objects", (gives & FriendRights.CanModifyObjects) != 0);
            Set(_hasOnline, $"You may see when {name} is online", (has & FriendRights.CanSeeOnline) != 0);
            Set(_hasMap, $"You may find {name} on the map", (has & FriendRights.CanSeeOnMap) != 0);
            Set(_hasEdit, $"You may edit {name}'s objects", (has & FriendRights.CanModifyObjects) != 0);
        }
        finally { _rightsSetting = false; }
        _rightsPanel.Visible = true;
    }

    /// <summary>Space or a click on a box.</summary>
    void RightBoxPressed(CheckBox box, RightPress how)
    {
        if (FriendOn() is not { } f) return;
        var name = FriendNameOn(f);
        if (box.Tag is not GivenRight right) { Answer($"That's {name}'s to give: only they can change it."); return; }
        _ = SetGivenRightAsync(f, name, right, how);
    }

    /// <summary>Her own press changes it at once, but for granting edit rights; her key refused for its moment is said, as a
    /// confirmation's would be ("That changed just as you pressed..."), and does nothing (it once went to a confirmation in
    /// Notices instead, the one just answered leaving the list within a second before: the test's menu step);
    /// anything else goes through the gate.</summary>
    async Task SetGivenRightAsync(FriendInfo f, string name, GivenRight right, RightPress how)
    {
        if (how == RightPress.TooSoon) { Answer(RealInput.Why); return; }
        bool own = how == RightPress.Own;
        var before = f.TheirFriendRights;
        bool want = (before & right.Bit) == 0;
        if (right.Bit == FriendRights.CanSeeOnMap && want && (before & FriendRights.CanSeeOnline) == 0)
        {
            Answer($"Not changed: {name} can find you on the map only while they may see when you're online.");
            return;
        }
        if (_rightsBusy) { Answer("Just a moment: the last change is still on its way to the grid."); return; }
        _rightsBusy = true;
        JsonObject? r;
        try
        {
            var args = new JsonObject { ["to"] = f.UUID.ToString(), [right.Arg] = want };
            bool asked = !own || (right.Bit == FriendRights.CanModifyObjects && want);
            r = asked ? await ConfirmedAsync("SojournPeople", "friendRights", args) : await _ops.DoAsync("SojournPeople", "friendRights", args);
        }
        finally { _rightsBusy = false; }
        ShowRights();
        var now = f.TheirFriendRights;
        Host?.Log.LogInformation("friend rights: {Right} {Want} asked by {How}: {Outcome}, giving {Rights} now", right.Arg, want ? "on" : "off",
            own ? "her own press" : "another way", r == null ? "cancelled" : r["error"] != null ? "refused" : r.Bool("sent", false) ? "sent, no word from the grid" : "done", now);
        if (r == null) return;   // (cancelled in Notices: "Cancelled." said there)
        if (PersonOps.Error(r) is { } e) { Answer($"Not changed: {e}"); return; }
        var words = RightsWords(name, before, now, right.Bit);
        Answer(r.Bool("sent", false) ? $"{words} The grid hasn't confirmed it yet." : words);
    }

    /// <summary>What changed, or the one right as it stands if nothing did: "Kestrel may now edit your objects.", "Kestrel
    /// may no longer see when you're online, nor find you on the map."</summary>
    static string RightsWords(string name, FriendRights before, FriendRights now, FriendRights asked)
    {
        static string What(FriendRights bit) => bit switch
        {
            FriendRights.CanSeeOnline => "see when you're online",
            FriendRights.CanSeeOnMap => "find you on the map",
            _ => "edit your objects",
        };
        var bits = new[] { FriendRights.CanSeeOnline, FriendRights.CanSeeOnMap, FriendRights.CanModifyObjects };
        var gained = bits.Where(b => (now & b) != 0 && (before & b) == 0).Select(What).ToList();
        var lost = bits.Where(b => (now & b) == 0 && (before & b) != 0).Select(What).ToList();
        var parts = new List<string>();
        if (gained.Count > 0) parts.Add($"may now {string.Join(" and ", gained)}");
        if (lost.Count > 0) parts.Add($"may no longer {string.Join(", nor ", lost)}");
        if (parts.Count == 0) parts.Add((now & asked) != 0 ? $"may {What(asked)}" : $"may not {What(asked)}");
        return $"{name} {string.Join("; and ", parts)}.";
    }
}
