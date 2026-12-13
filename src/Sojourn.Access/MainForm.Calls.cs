using LibreMetaverse;
using Sojourn.Session.Voice;

namespace Sojourn.Access;

/// <summary>
/// Starting voice calls (gap 25: a tester's friend, a Radegast user, asked for group calls and conferences): a person's
/// Call in voice (one list, MainForm.PersonActions.cs), a group's Call the group in voice (My groups and its chat tab),
/// a conference tab's Call the conference in voice, a friend's Start a voice conference..., and `//voice call NAME` (a
/// person or a group of hers; alone, in a conversation, that conversation). Each turns into Leave the call while she's in
/// that call; Control+F4's menu and `//voice hangup` leave any. Session's VoiceClient does the protocol, the viewer's way
/// (docs/voice.md > Calls). What she hears: the call asked for, then who answered (one to one), or once the channel is up
/// who's in it (a group's, a conference's), each joining and leaving after that, the other side hanging up, and why one
/// didn't go through. Control+Shift+V says where she is. Written by Claude Opus 5.5, 2026-12-01.
/// </summary>
public sealed partial class MainForm
{
    CallState? _callSeen;
    long _callBegan, _callUpAt;
    bool _callTold, _noAnswerSaid, _leftByHer;
    HashSet<UUID> _callPeople = new();
    readonly Dictionary<UUID, long> _callGone = new();
    readonly Dictionary<UUID, long> _nameAskedAt = new();

    bool CanCall()
    {
        if (Voice is not { } v) { Answer(VoiceOff()); return false; }
        if (!v.Enabled) { Answer("Voice chat is off: Alt+0, the Voice group, turns it on."); return false; }
        if (_ops.Client is null) { Answer("Not in a region yet."); return false; }
        return true;
    }

    /// <summary>A call's words: "the call with Kestrel", "Builders' voice call", "the conference's voice call".</summary>
    static string CallName(string kind, string with) => kind switch
    {
        "group" => $"{Possessive(with)} voice call",
        "conference" => "the conference's voice call",
        _ => $"the call with {with}",
    };

    static string Possessive(string name) => name.EndsWith('s') ? name + "'" : name + "'s";

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Names as a line says them: "Kestrel and Pip"; past five, the first four and how many more.</summary>
    static string PeopleWords(List<string> names) => names.Count switch
    {
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        <= 5 => string.Join(", ", names.Take(names.Count - 1)) + $" and {names[^1]}",
        _ => string.Join(", ", names.Take(4)) + $" and {names.Count - 4} others",
    };

    /// <summary>A new call's line, when it takes the place of the one she's in.</summary>
    string Leaving() => Voice?.CallNow is { } c ? $"Leaving {CallName(c.Kind, c.With)}. " : "";

    bool InCallWith(UUID person) => Voice?.CallNow is { Kind: "p2p" } c && _ops.Client is { } cl
        && c.Session == VoiceClient.P2PSession(cl.Self.AgentID, person);

    /// <summary>In (or joining) the call of this group or conference: its IM session.</summary>
    bool InCallOf(UUID session) => Voice?.CallNow is { Kind: not "p2p" } c && c.Session == session;

    /// <summary>A person's actions' item: Call in voice, or Leave the call while in theirs.</summary>
    InvAction PersonCallItem(UUID id, string name) => InCallWith(id)
        ? new("Leave the call", LeaveCall)
        : new("Call in voice", () => CallPerson(id, name));

    void CallPerson(UUID id, string name)
    {
        if (!CanCall()) return;
        if (id == _ops.Client!.Self.AgentID) { Answer("That's you."); return; }
        if (InCallWith(id)) { Answer($"Already in the call with {name}."); return; }
        var leaving = Leaving();
        _leftByHer = false;
        // (the viewer's own call opens an open mic; only her own press may)
        Voice!.Call(id, name, byPerson: RealInput.Person);
        Answer($"{leaving}Calling {name} in voice. You'll hear when they answer.");
    }

    void CallGroupVoice(UUID group, string name)
    {
        if (!CanCall()) return;
        if (InCallOf(group)) { Answer($"Already in {CallName("group", name)}."); return; }
        var leaving = Leaving();
        _leftByHer = false;
        Voice!.CallGroup(group, name);
        Answer($"{leaving}Calling {name} in voice.");
    }

    /// <summary>A conversation's call: the person's, the group's, or the conference's (its session).</summary>
    void CallConversation(Conversation cv)
    {
        if (cv.Group && UUID.TryParse(cv.SessionId, out var group)) { CallGroupVoice(group, GroupTitle(cv)); return; }
        if (cv.Other != UUID.Zero) { CallPerson(cv.Other, cv.Title); return; }
        if (!UUID.TryParse(cv.SessionId, out var session)) return;
        if (Host?.Session.State.Ims.TryGetValue(session, out var im) == true && im.Type == "p2p") return;
        if (!CanCall()) return;
        if (InCallOf(session)) { Answer($"Already in {CallName("conference", "")}."); return; }
        var leaving = Leaving();
        _leftByHer = false;
        Voice!.CallConference(session, cv.Title.EndsWith(" (conference)") ? cv.Title[..^13] : cv.Title);
        Answer($"{leaving}Calling the conference in voice.");
    }

    static string GroupTitle(Conversation cv) => cv.Title.EndsWith(" (group)") ? cv.Title[..^8] : cv.Title;

    /// <summary>A group's or conference's tab: Call the group (or conference) in voice, or Leave the voice call while in
    /// it; null for a person's (their own actions have it) or the builders'.</summary>
    ToolStripMenuItem? ConversationCallItem(Conversation cv)
    {
        if (cv.Builders || cv.Other != UUID.Zero || !UUID.TryParse(cv.SessionId, out var session)) return null;
        if (!cv.Group && Host?.Session.State.Ims.TryGetValue(session, out var im) == true && im.Type == "p2p") return null;
        bool inIt = InCallOf(session);
        return new ToolStripMenuItem(inIt ? "Leave the &voice call" : cv.Group ? "Call the group in &voice" : "Call the conference in &voice", null,
            (_, _) => { if (inIt) LeaveCall(); else CallConversation(cv); }) { Name = "conversationCall" };
    }

    void LeaveCall()
    {
        if (Voice?.CallNow is not { } call) { Answer("Not in a call."); return; }
        _leftByHer = true;
        Voice.Hangup();
        Answer($"Left {CallName(call.Kind, call.With)}.");
    }

    /// <summary>Said as it happens, unless F6 has muted what arrives (then into the history only, as a call ringing).</summary>
    void CallSay(string line)
    {
        if (_set.MuteAll) AppendChat(line);
        else Announce(line);
    }

    /// <summary>What VoiceClient tells of a call: why one didn't go through, and how one ended (her own leaving and a
    /// call left for another are already said). Who's in it is the slow tick's (WatchCall).</summary>
    void CallNews(CallNews n)
    {
        switch (n.What)
        {
            case "failed":
                CallSay($"Couldn't {(n.Kind != "p2p" ? $"join {CallName(n.Kind, n.With)}" : n.Outgoing ? $"call {n.With}" : $"answer {n.With}'s call")}: {n.Why}.");
                break;
            case "ended" when n.Why == "another call":
                break;
            case "ended" when n.Why == "hung up" && _leftByHer:
                _leftByHer = false;
                break;
            case "ended":
                CallSay(n.Why switch
                {
                    "they hung up" => $"{n.With} hung up.",
                    "hung up" => $"Left {CallName(n.Kind, n.With)}.",   // (the assistant's leaving)
                    _ => $"{Capital(CallName(n.Kind, n.With))} ended: {n.Why}.",
                });
                break;
        }
    }

    /// <summary>The mic as a call has left it, for an open mic (a group's or conference's call mutes it, her own call to
    /// someone opens it, as the viewer's do); push to talk is as it was.</summary>
    string MicNote() => Voice is { Mode: VoiceMode.OpenMic } v ? v.Muted ? $" Your mic is muted: {KeyName} unmutes." : " Your mic is live." : "";

    /// <summary>Whether these people's names are known, or have been asked of the grid for three seconds (someone in a call
    /// is often nowhere near, so not yet known by name): asked for here the first time.</summary>
    bool NamesReady(IEnumerable<UUID> ids, long now)
    {
        if (Host?.Session.Names is not { } names || _ops.Client is not { } c) return true;
        var unknown = ids.Where(id => !names.Has(id)).ToList();
        var fresh = unknown.Where(id => !_nameAskedAt.ContainsKey(id)).ToList();
        foreach (var id in fresh) _nameAskedAt[id] = now;
        if (fresh.Count > 0) _ = names.ResolveAsync(c, fresh, TimeSpan.FromSeconds(3));
        return unknown.All(id => now - _nameAskedAt[id] >= 3000);
    }

    /// <summary>The slow tick: who's in the call she's in. One she called: said when they answer (and once, after the minute
    /// a call rings for, that they haven't). A group's or conference's, and one she answered: who's in it, a moment after
    /// the channel is up (they arrive just after); then each joining, and each leaving who stays gone for two seconds (a
    /// connection starting over drops and brings back everyone it carried). Names not yet known are asked for first.</summary>
    void WatchCall()
    {
        if (Voice is not { } v || v.CallNow is not { } call) { _callSeen = null; return; }
        long now = Environment.TickCount64;
        if (_callSeen is not { } was || was.Session != call.Session || was.Kind != call.Kind)
        {
            _callBegan = now;
            _callUpAt = 0;
            _callTold = _noAnswerSaid = false;
            _callPeople = new();
            _callGone.Clear();
            _nameAskedAt.Clear();
        }
        _callSeen = call;
        if (call is { Kind: "p2p", Outgoing: true, Answered: false } && !_noAnswerSaid && now - _callBegan > 60_000)
        {
            _noAnswerSaid = true;
            CallSay($"{call.With} hasn't answered. //voice hangup ends the call.");
        }
        if (!call.Up) return;
        if (_callUpAt == 0) _callUpAt = now;
        var me = _ops.Client?.Self.AgentID ?? UUID.Zero;
        var here = v.Peers.Where(p => p.Id != me).Select(p => p.Id).ToHashSet();
        List<string> Names(IEnumerable<UUID> ids) => ids.Select(VoiceName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (!_callTold)
        {
            if (call is { Kind: "p2p", Outgoing: true })
            {
                if (here.Count == 0) return;
                _callTold = true;
                _callPeople = here;
                CallSay($"{call.With} answered.{MicNote()}");
                return;
            }
            if (now - _callUpAt < 1500 || !NamesReady(here, now)) return;
            _callTold = true;
            _callPeople = here;
            var who = call.Kind == "p2p" ? "" : here.Count == 0 ? "; nobody else is in it yet" : $" with {PeopleWords(Names(here))}";
            CallSay($"In {CallName(call.Kind, call.With)}{who}.{MicNote()}");
            return;
        }
        // one to one, the other side leaving ends it (said as they hang up)
        if (call.Kind == "p2p") { _callPeople = here; return; }
        foreach (var id in here) _callGone.Remove(id);
        foreach (var id in _callPeople.Where(id => !here.Contains(id))) _callGone.TryAdd(id, now);
        var left = _callGone.Where(kv => now - kv.Value >= 2000).Select(kv => kv.Key).ToList();
        var joined = here.Where(id => !_callPeople.Contains(id)).ToList();
        if (!NamesReady(joined, now)) joined.Clear();   // (said next time round, named)
        foreach (var id in left) { _callGone.Remove(id); _callPeople.Remove(id); }
        foreach (var id in joined) _callPeople.Add(id);
        if (joined.Count > 0) CallSay($"{PeopleWords(Names(joined))} joined the call.");
        if (left.Count > 0) CallSay($"{PeopleWords(Names(left))} left the call.");
    }

    /// <summary>Control+Shift+V's first words while in a call, or calling.</summary>
    static string CallWhere(CallState c) =>
        c is { Kind: "p2p", Outgoing: true, Answered: false } ? $"Calling {c.With}; they haven't answered."
        : !c.Up ? $"Joining {CallName(c.Kind, c.With)}."
        : $"In {CallName(c.Kind, c.With)}.";

    /// <summary>`//voice call NAME`: a person (conversations, friends, people nearby, then the grid) or a group of hers by
    /// name; `//voice call` alone in a conversation calls it.</summary>
    async Task CallWordsAsync(string name)
    {
        if (!CanCall()) return;
        name = name.Trim();
        if (name.Length == 0)
        {
            if (_areas.SelectedTab == _conversationsPage && _conversations.SelectedTab?.Tag is Conversation { Builders: false } cv) CallConversation(cv);
            else Answer("//voice call NAME calls someone, or a group of yours, in voice. In a conversation, //voice call calls it.");
            return;
        }
        if (await FindForSoundAsync(name) is { } known)
        {
            if (known.Group) CallGroupVoice(known.Id, known.Name);
            else CallPerson(known.Id, known.Name);
            return;
        }
        if (await FindSomeoneAsync(name) is { } grid) CallPerson(grid.Id, grid.Name);
    }
}
