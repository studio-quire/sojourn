using System.Text.Json.Nodes;
using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>The assistant: a typed request in a real edit control, feeding the session's assistant host (the same as the
/// VR client's), its replies read out by the announcer (A1) and kept in a history here, its choices as buttons. It
/// needs a provider that works (Alt+0); everything else in the app works without one.</summary>
public sealed partial class MainForm
{
    TabPage _assistantPage = null!;
    TextBox _assistantInput = null!, _assistantHistory = null!;
    FlowLayoutPanel _assistantChoices = null!;
    long _repliesVersion = -1;
    int _repliesShown;
    string _choicesShown = "";
    string? _statusSaid;

    void BuildAssistant()
    {
        _assistantPage = new TabPage("Assistant") { Name = "assistantPage", AccessibleName = "Assistant" };
        _assistantInput = InputBox("assistantInput", AccessOptions.AssistantInBuild ? "Ask the assistant" : "Ask the assistant (not in this build)");
        _assistantHistory = HistoryBox("assistantHistory", "The assistant's replies");
        _assistantChoices = new FlowLayoutPanel { Name = "assistantChoices", AccessibleName = "Choices", AutoSize = true, Dock = DockStyle.Bottom };
        var t = HistoryOverInput("Ask", _assistantInput, "Replies", _assistantHistory);
        _assistantPage.Controls.Add(t);
        _assistantPage.Controls.Add(_assistantChoices);
        _assistantInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = e.SuppressKeyPress = true;
            var text = _assistantInput.Text.Trim();
            if (text.Length == 0) return;
            _assistantInput.Clear();
            Ask(text);
        };
    }

    // what she last had selected in Objects (or its parts and faces) or People, and when she left that list: "this" and
    // "the board" to the assistant, which is typed to in another tab. Kept as she leaves: the lists refresh behind her
    (object Tag, long At)? _picked;

    void WirePicked()
    {
        foreach (var list in new[] { _objects, _parts, _faces, _people, _chatPeople })
            list.Leave += (_, _) => { if (list.FocusedItem?.Tag is { } tag) _picked = (tag, Environment.TickCount64); };
    }

    /// <summary>The assistant's target for a request (AssistantHost.Picked): what's selected now, else last, within ten
    /// minutes and still here.</summary>
    JsonObject? PickedJson()
    {
        if (InvokeRequired) return null;
        var focused = new[] { _objects, _parts, _faces, _people, _chatPeople }.FirstOrDefault(l => l.Focused);
        var (tag, at) = focused?.FocusedItem?.Tag is { } now ? (now, Environment.TickCount64) : _picked ?? (null, 0);
        long ago = Environment.TickCount64 - at;
        if (tag == null || ago > 600_000 || Host?.Session.Region is not { } w || _ops.Me() is not { } me) return null;
        // (a HUD's faces, and read buttons: what they're on)
        (UUID Id, UUID Root, string Name, bool Person)? t = tag switch
        {
            PersonOps.Person p => (p.Id, p.Id, p.Name, true),
            PersonOps.Thing o => (o.Id, o.Id, o.Name, false),
            Linkset.Part p => (p.Id, p.Root, PartName(p), false),
            FaceItem f => (f.Part.Id, f.Part.Root, PartName(f.Part), false),
            HudFaceItem f => (f.Part.Id, f.Part.Root, PartName(f.Part), false),
            ReadButton b => (b.Thing, b.Thing, b.ThingName, false),
            ReadButtonsItem r => (r.Thing, r.Thing, r.ThingName, false),
            _ => null,
        };
        if (t is not { } x) return null;
        var o2 = new JsonObject { ["kind"] = x.Person ? "avatar" : "object", ["name"] = x.Name, ["id"] = x.Id.ToString(), ["picked"] = true, ["ago_s"] = ago / 1000 };
        if (x.Root != x.Id) o2["root_id"] = x.Root.ToString();
        if ((x.Person ? w.AvatarById(x.Id) : w.PrimById(x.Id)) is not { } prim) return null;   // (gone, or a region behind)
        if (!x.Person && Host.Session.Objects.IsAttachment(w, prim, out var wearer, out _))
        {
            if (wearer != null) o2["worn_by"] = wearer.ID.ToString();
            return o2;
        }
        var pos = w.RegionPosition(prim);
        o2["position"] = new JsonArray(Math.Round(pos.X, 2), Math.Round(pos.Y, 2), Math.Round(pos.Z, 2));
        o2["distance"] = Math.Round(Vector3.Distance(pos, me.Pos), 1);
        return o2;
    }

    /// <param name="shown">the request's words in the history, when they differ from what the model is sent</param>
    /// <param name="said">what's read out as it goes</param>
    void Ask(string text, string? shown = null, string? said = null)
    {
        if (Host is not { } h) return;
        Append(_assistantHistory, $"You: {shown ?? text}");
        Keep(ChatLogs.AssistantKey, "Assistant", $"You: {shown ?? text}", spell: false);
        if (!_opt.Assistant || (!h.Assistant.SidecarAlive && h.Sidecar == null))
        {
            var none = AccessOptions.AssistantInBuild
                ? "The assistant couldn't start on this PC. Everything else works without it."
                : "The assistant isn't in this build. Everything else works without it.";
            Append(_assistantHistory, none);
            Reader?.Answer(none);
            return;
        }
        if (!h.Assistant.SidecarAlive && h.Sidecar is { Running: false })
        {
            // its process ended (an error: the session's log has it), so nothing would ever answer
            const string stopped = "The assistant has stopped, so it can't answer. Quitting and starting Sojourn Access again starts it again. Everything else works without it.";
            Append(_assistantHistory, stopped);
            Reader?.Answer(stopped);
            return;
        }
        h.Assistant.Request(text);
        Reader?.Answer(h.Assistant.SidecarAlive ? said ?? "Asked." : $"{said ?? "Asked."} The assistant is still starting.", keep: false);
    }

    /// <summary>The assistant's last answer, whole; null with none this session.</summary>
    string? LastAssistantAnswer()
    {
        var replies = Host!.Assistant.Panel.Replies;
        if (replies.Count == 0) return null;
        var last = replies[^1];
        var parts = new List<string>();
        for (int i = replies.Count - 1; i >= 0 && (i == replies.Count - 1 || (last.Asked != null && replies[i].Asked == last.Asked)); i--)
            parts.Insert(0, replies[i].Text.Trim());
        return string.Join("\r\n\r\n", parts).ReplaceLineEndings("\r\n");
    }

    /// <summary>Control+Shift+L (Read-out > Copy the assistant's last answer): the last answer, whole, onto the clipboard,
    /// to paste to a friend (the blind tester's copy from Alt+9's history took only part of a long one). An
    /// answer given in several replies to the same request is all of them. SOJOURN_TEST_NO_CLIPBOARD leaves the clipboard
    /// alone, as Control+Shift+C does.</summary>
    void CopyLastAnswer()
    {
        if (Host is not { } h || Reader is not { } r) return;
        if (LastAssistantAnswer() is not { } text) { r.Answer("The assistant hasn't answered anything yet.", keep: false); return; }
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        bool test = Environment.GetEnvironmentVariable("SOJOURN_TEST_NO_CLIPBOARD") == "1";
        if (!test)
            try { Clipboard.SetText(text); }
            catch (Exception e) { r.Answer($"Couldn't copy: {e.Message}", keep: false); return; }
        bool still = h.Assistant.Panel.Read(p => p.Working);
        r.Answer($"Copied the assistant's last answer, {words} {(words == 1 ? "word" : "words")}{(still ? ", as far as it's got: it's still answering" : "")}"
                 + $"{(test ? " (not onto the clipboard: a test)" : "")}.", keep: false);
    }

    /// <summary>Alt+9's history starts with the last of the assistant's log (descriptions kept from earlier sessions, the blind
    /// tester's ask), as a conversation opened again does (FillEarlier).</summary>
    void FillAssistantEarlier()
    {
        if (_logs == null || _set.ChatLogs == "off") return;
        _logs.TailThen(ChatLogs.AssistantKey, EarlierInTab, lines => BeginInvoke(() => PutEarlier(_assistantHistory, lines)));
    }

    void PollAssistant()
    {
        var a = Host!.Assistant;
        var panel = a.Panel;
        // a reply joins the history once it's whole: streamed answers grow in place until the assistant is done, but one
        // whose request another has followed (typed while it worked, which waits its turn) is whole already
        var (working, heard) = panel.Read(p => (p.Working, p.Heard));
        long version = panel.RepliesVersion;
        if (version != _repliesVersion)
        {
            var replies = panel.Replies;
            int whole = working && replies.Count > 0 && replies[^1].Asked == heard ? replies.Count - 1 : replies.Count;
            for (int i = Math.Min(_repliesShown, replies.Count); i < whole; i++)
            {
                Append(_assistantHistory, $"Assistant: {replies[i].Text}");
                Keep(ChatLogs.AssistantKey, "Assistant", $"Assistant: {replies[i].Text}", spell: false);
            }
            _repliesShown = Math.Max(Math.Min(_repliesShown, replies.Count), whole);
            if (whole == replies.Count) _repliesVersion = version;
        }
        var (choices, status, notice) = panel.Read(p => (p.Choices.Select(c => c.Label).ToList(), p.Status, p.Notice));
        var key = string.Join("\n", choices);
        if (key != _choicesShown)
        {
            _choicesShown = key;
            _assistantChoices.SuspendLayout();
            foreach (Control c in _assistantChoices.Controls.Cast<Control>().ToList()) { _assistantChoices.Controls.Remove(c); c.Dispose(); }
            for (int i = 0; i < choices.Count; i++)
            {
                int n = i + 1;
                var b = new Button { Name = $"assistantChoice{n}", Text = $"{n}: {choices[i]}", AutoSize = true, UseMnemonic = false };
                b.Click += (_, _) =>
                {
                    // a request to the assistant, not a confirmation (what it leads to that needs one asks): the person's input
                    if (!RealInput.Person && !_set.ConfirmByHello) { Reader?.Answer(RealInput.Why, keep: false); return; }
                    Host?.Assistant.PickNumber(n);
                };
                _assistantChoices.Controls.Add(b);
            }
            _assistantChoices.ResumeLayout();
        }
        // the assistant's own state when it can't work (not running, no microphone...): said once
        var say = notice ?? (status == "the assistant isn't running" ? status : null);
        if (say != null && say != _statusSaid && _opt.Assistant) Append(_assistantHistory, say);
        _statusSaid = say;
    }
}
