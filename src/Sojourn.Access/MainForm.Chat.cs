using System.Text.Json.Nodes;
using LibreMetaverse;
using Microsoft.Extensions.Logging;
using Sojourn.Core;
using Sojourn.Session.Social;

namespace Sojourn.Access;

/// <summary>Nearby chat and the conversations (IMs and group chat as tabs): read-only histories the screen reader can
/// review line by line, and real input lines. New conversations open as tabs that wait; the focus stays where it was.</summary>
public sealed partial class MainForm
{
    TabPage _chatPage = null!;
    TextBox _chatInput = null!, _chatHistory = null!;
    readonly List<string> _chatSent = new();
    int _chatRecall = -1;

    TabPage _conversationsPage = null!;
    TabControl _conversations = null!;
    TextBox _noConversations = null!;
    readonly Dictionary<string, Conversation> _convs = new();

    sealed class Conversation
    {
        public required string SessionId;
        public required string Title;
        public required bool Group;
        /// <summary>The builders' tab (MainForm.Builders.cs): messages to Studio Quire's relay, not an IM.</summary>
        public bool Builders;
        public UUID Other;
        public required TabPage Page;
        public required TextBox Input, History;
        public readonly List<string> Sent = new();
        public int Recall = -1;
    }

    static TextBox HistoryBox(string name, string accessibleName) => new LineBox
    {
        Name = name, AccessibleName = accessibleName, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        WordWrap = true, Dock = DockStyle.Fill, MaxLength = 0, BackColor = SystemColors.Window, TabStop = true,
    };

    /// <summary>No length limit: a line over the grid's goes as several (MainForm.LongLines.cs), where a limit here cut a
    /// pasted one short without a word.</summary>
    static TextBox InputBox(string name, string accessibleName) => new LineBox
    {
        Name = name, AccessibleName = accessibleName, Dock = DockStyle.Fill, MaxLength = 0,
    };

    /// <summary>A page holding a history over its input line, with a label for each (the labels' mnemonics move to them):
    /// Tab and Shift+Tab go between the input and the history. `beside`, to their right, comes between them (nearby chat's
    /// People nearby: Say, Tab to the people, Tab again to the history, Tab back to Say, as Radegast goes; the blind tester
    /// had it after the history one day and asked for it back between one day, having typed into the wrong one).</summary>
    static TableLayoutPanel HistoryOverInput(string inputLabel, TextBox input, string historyLabel, TextBox history, Control? beside = null)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = beside == null ? 2 : 3, RowCount = 2 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (beside != null)
        {
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            t.Controls.Add(beside, 2, 0);
            t.SetRowSpan(beside, 2);
            beside.TabIndex = 2;
        }
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var hl = new Label { Text = historyLabel, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top };
        var il = new Label { Text = inputLabel, AutoSize = true, Anchor = AnchorStyles.Left };
        t.Controls.Add(hl, 0, 0);
        t.Controls.Add(history, 1, 0);
        t.Controls.Add(il, 0, 1);
        t.Controls.Add(input, 1, 1);
        il.TabIndex = 0;
        input.TabIndex = 1;
        hl.TabIndex = 3;
        history.TabIndex = 4;
        return t;
    }

    void BuildChat()
    {
        _chatPage = new TabPage("Nearby chat") { Name = "chatPage", AccessibleName = "Nearby chat" };
        _chatInput = InputBox("chatInput", "Say");
        _chatHistory = HistoryBox("chatHistory", "Nearby chat history");
        ((LineBox)_chatHistory).EnterKey = () => OpenLinkOn(_chatHistory);
        (_chatPeople, _chatPersonMenu) = PeopleList("chatPeople", "chatPersonMenu");
        _chatPage.Controls.Add(HistoryOverInput("Say", _chatInput, "History", _chatHistory, _chatPeople));
        _chatInput.KeyDown += (_, e) => ChatKey(e);
    }

    void ChatKey(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = e.Handled = true;
            var text = _chatInput.Text;
            if (text.Trim().Length == 0) { _cmd.RunOffered(); return; }
            if (!Commands.IsCommand(text) && !LongLineReady(text)) return;
            Remember(_chatSent, text);
            _chatRecall = -1;
            _chatInput.Clear();
            NoteTyped(text);
            if (Commands.IsCommand(text)) { _ = _cmd.RunAsync(text, typed: true); return; }
            var type = e.Control ? "shout" : e.Shift ? "whisper" : "normal";
            // a gesture's trigger plays it instead of being said (its replacement text, or the rest of the line, is)
            _ = SayOrPlayAsync(text, type);
        }
        else if (e.Control && e.KeyCode is Keys.Up or Keys.Down)
        {
            e.SuppressKeyPress = e.Handled = true;
            Recall(_chatInput, _chatSent, ref _chatRecall, e.KeyCode == Keys.Up ? +1 : -1);
        }
        else PageKeyWhereTyping(e);
    }

    /// <summary>For a log she sends: which command she typed, or which script's channel she wrote on and its first word,
    /// nothing after it and no number (a door's code). A walk that ended her follow and her train's and bike's
    /// channel commands showed only as what came of them.</summary>
    void NoteTyped(string text)
    {
        var t = text.TrimStart();
        if (Commands.IsCommand(t)) Host?.Log.LogInformation("typed: //{Verb}", t.TrimStart('/').Split(' ', 2)[0]);
        else if (System.Text.RegularExpressions.Regex.Match(t, @"^/(-?\d+)\s*([A-Za-z]*)") is { Success: true } m)
            Host?.Log.LogInformation("typed: on channel {Channel}: {Word}", m.Groups[1].Value, m.Groups[2].Value is { Length: > 0 } w ? w : "(no word)");
    }

    /// <summary>Page Up or Page Down where she types, where they do nothing: they reach the world, and a script that has
    /// taken them, only from walk mode, so that's said. On the blind tester's grid drive a tour's HUD that
    /// teleports on Page Down did nothing from Say, until she tried walk mode.</summary>
    void PageKeyWhereTyping(KeyEventArgs e)
    {
        if (e.Modifiers != Keys.None || e.KeyCode is not (Keys.PageUp or Keys.PageDown)) return;
        e.SuppressKeyPress = e.Handled = true;
        bool down = e.KeyCode == Keys.PageDown;
        string name = down ? "Page Down" : "Page Up";
        bool taken = Host?.Session is { } s && (s.ControlsTaken & (down ? ScriptControlChange.Down : ScriptControlChange.Up)) != 0;
        Answer(taken ? $"A script has taken {name}: in walk mode it gets it. F3, then {name}."
                     : $"{name} moves you {(down ? "down" : "up")} in walk mode: F3, then {name}.");
    }

    /// <summary>A line from Say: a gesture's trigger plays it instead of being said (its replacement text, or the rest
    /// of the line, is), else the line is said.</summary>
    /// <remarks>Trimmed, as the viewer does: a space before "/3 rerail" said it to everyone and not to the blind tester's
    /// train. And one slash typed for two runs the command, where no gesture has those words: eight of hers in
    /// five weeks ("/touch ...", "/follow ...", "/sendlog") were said aloud.</remarks>
    async Task SayOrPlayAsync(string text, string type)
    {
        text = text.Trim();
        if (await TriggeredAsync(text) is { } revised) { if (revised.Length > 0) await SayAsync(revised, type); return; }
        if (Commands.OneSlash(text) is { } command) { NoteTyped(command); await _cmd.RunAsync(command, typed: true); return; }
        await SayAsync(MuEmote(text), type);   // (after the triggers: a gesture's may start with a colon)
    }

    async Task SayAsync(string text, string type)
    {
        var r = await SendInPartsAsync(text, "LLChatBar", "sendChat", new JsonObject { ["message"] = text, ["type"] = type });
        if (PersonOps.Error(r) is { } e) Answer($"Not said: {e}");
    }

    /// <summary>MU*'s ":waves" as "/me waves", as Radegast takes it: two letters at least straight after the colon, so that
    /// :) and :D stay what they are.</summary>
    static string MuEmote(string text) =>
        text.Length > 2 && text[0] == ':' && char.IsLetter(text[1]) && char.IsLetter(text[2]) ? "/me " + text[1..] : text;

    static void Remember(List<string> sent, string text)
    {
        sent.Add(text);
        if (sent.Count > 50) sent.RemoveAt(0);
    }

    /// <summary>Ctrl+Up/Down: earlier lines the person sent, as Radegast's.</summary>
    static void Recall(TextBox box, List<string> sent, ref int at, int dir)
    {
        if (sent.Count == 0) return;
        at = Math.Clamp(at + dir, -1, sent.Count - 1);
        box.Text = at < 0 ? "" : sent[sent.Count - 1 - at];
        box.SelectionStart = box.TextLength;
    }

    void BuildConversations()
    {
        _conversationsPage = new TabPage("Conversations") { Name = "conversationsPage", AccessibleName = "Conversations" };
        _conversations = new TabControl { Name = "conversations", AccessibleName = "Conversations", Dock = DockStyle.Fill, TabStop = false };   // (Control+Tab switches)
        _noConversations = new TextBox
        {
            Name = "noConversations", AccessibleName = "Conversations", ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, BackColor = SystemColors.Window,
            Text = NoConversationsText,
        };
        _conversationsPage.Controls.Add(_conversations);
        _conversationsPage.Controls.Add(_noConversations);
        _conversations.Visible = false;
        _conversations.SelectedIndexChanged += (_, _) => FocusChanged();
        // kept while the person is on it when the first conversation opens (hiding it would throw the focus elsewhere)
        _noConversations.Leave += (_, _) => { if (_conversations.Visible) BeginInvoke(() => { if (!_noConversations.Focused) _noConversations.Visible = false; }); };
    }

    const string NoConversationsText = "No conversations yet. An IM from someone opens one here; in People nearby, the Applications key then Send IM starts one.";

    /// <summary>The conversation's tab, made if new: it waits; nothing moves the focus.</summary>
    Conversation Open(string sessionId, string title, bool group, UUID other, bool conference = false)
    {
        if (_convs.TryGetValue(sessionId, out var cv)) return cv;
        var label = group ? $"{title} (group)" : title;
        if (conference && !title.Contains("conference", StringComparison.OrdinalIgnoreCase)) label = $"{title} (conference)";
        var page = new TabPage(label) { Name = "conv:" + sessionId, AccessibleName = label };
        var input = InputBox("convInput", $"Message to {label}");
        var history = HistoryBox("convHistory", $"Conversation with {label}");
        ((LineBox)history).EnterKey = () => OpenLinkOn(history);
        page.Controls.Add(HistoryOverInput("Message", input, "History", history));
        cv = new Conversation { SessionId = sessionId, Title = label, Group = group, Other = other, Page = page, Input = input, History = history };
        page.Tag = cv;
        input.KeyDown += (_, e) => ConversationKey(cv, e);
        ConversationMenu(cv);
        FillEarlier(cv);
        AddConversation(cv);
        return cv;
    }

    /// <summary>A new conversation's tab added: it waits, the focus wherever it is.</summary>
    void AddConversation(Conversation cv)
    {
        _convs[cv.SessionId] = cv;
        // adding a tab keeps the one selected (and the focus wherever it is); the first one becomes the selected tab
        // of a control the person isn't in
        _conversations.TabPages.Add(cv.Page);
        if (!_conversations.Visible)
        {
            _conversations.Visible = true;
            // the person is reading the "no conversations" line: it stays, and says what came, until they leave it
            if (_noConversations.Focused)
            {
                _noConversations.Dock = DockStyle.Top;
                _noConversations.Height = 40;
                _noConversations.Text = $"A conversation opened: {cv.Title}. Control+Tab goes to it.";
            }
            else _noConversations.Visible = false;
        }
    }

    /// <summary>The last conversation closed: the "no conversations" line again.</summary>
    void NoConversationsShown()
    {
        _conversations.Visible = false;
        _noConversations.Text = NoConversationsText;
        _noConversations.Dock = DockStyle.Fill;
        _noConversations.Visible = true;
    }

    void ConversationKey(Conversation cv, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = e.Handled = true;
            var text = cv.Input.Text;
            if (text.Trim().Length == 0) { _cmd.RunOffered(); return; }
            if (!cv.Builders && !Commands.IsCommand(text) && !LongLineReady(text)) return;
            Remember(cv.Sent, text);
            cv.Recall = -1;
            cv.Input.Clear();
            bool command = Commands.IsCommand(text) && !(cv.Builders && PastedForBuilders(text));
            if (command) NoteTyped(text);
            if (command) { _ = _cmd.RunAsync(text, typed: true); return; }
            _ = cv.Builders ? SendToBuildersAsync(cv, text) : SendImAsync(cv, text);
        }
        else if (e.Control && e.KeyCode is Keys.Up or Keys.Down)
        {
            e.SuppressKeyPress = e.Handled = true;
            Recall(cv.Input, cv.Sent, ref cv.Recall, e.KeyCode == Keys.Up ? +1 : -1);
        }
        else PageKeyWhereTyping(e);
    }

    /// <summary>Text for the builders that only looks like a command: a route, a notecard or a script pasted for them to see (a
    /// tester's: a drive HUD's instructions began with slashes, so they were taken for a command and never sent; one beginning
    /// `//go` would have been run). Longer than a command is, or slashes with no word on them.</summary>
    static bool PastedForBuilders(string text)
    {
        var t = text.TrimStart();
        return t.Length > 200 || t.Length > 2 && !char.IsLetterOrDigit(t[2]);
    }

    async Task SendImAsync(Conversation cv, string text)
    {
        text = MuEmote(text);
        var args = new JsonObject { ["message"] = text };
        if (cv.Group) args["group_id"] = cv.SessionId;   // (a conference is neither this nor to someone: it goes by its session)
        else if (cv.Other != UUID.Zero) args["to"] = cv.Other.ToString();
        else args["session_id"] = cv.SessionId;
        var r = await SendInPartsAsync(text, "TesselIM", "send", args);
        if (PersonOps.Error(r) is { } e) Answer($"Not sent: {e}");
    }

    /// <summary>Starts (or goes to) an IM with someone: the person asked, so the focus goes to its input.</summary>
    void StartIm(UUID who, string name)
    {
        if (_ops.Client is not { } c) return;
        var session = (c.Self.AgentID ^ who).ToString();
        var cv = Open(session, name, group: false, who);
        _conversations.SelectedTab = cv.Page;
        GoArea(_conversationsPage);
    }

    /// <summary>A conference with friends picked in a list (Space marks, Enter starts), the focused friend marked to begin
    /// with: the focus goes to its input, as with an IM started. voice: its call too, once it has started, as the
    /// viewer's startAdhocCall (MainForm.Calls.cs).</summary>
    async Task StartConferenceAsync(Friend first, bool voice = false)
    {
        if (voice && !CanCall()) return;
        var all = _ops.Client?.Friends.FriendList.Values
            .Select(f => new Friend(f.UUID, Host!.Session.Names.Complete(f.UUID, string.IsNullOrEmpty(f.Name) ? "a friend" : f.Name), f.IsOnline))
            .Where(f => f.Online || f.Id == first.Id)
            .OrderByDescending(f => f.Id == first.Id).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList() ?? new();
        var chosen = Dialogs.PickMany(this, voice ? "Start a voice conference with" : "Start a conference with", "Friends online", all.Select(f => new Dialogs.Someone(f.Id, f.Name, "")).ToList(), first.Id);
        if (chosen == null) { Reader?.Answer("No conference started.", keep: false); return; }
        if (chosen.Count < 2) { Reader?.Answer($"A conference needs two people or more: Space marks each; for one, {(voice ? "Call in voice" : "Send IM")}.", keep: false); return; }
        var r = await _ops.DoAsync("TesselIM", "conference", new JsonObject { ["ids"] = new JsonArray(chosen.Select(c => (JsonNode)c.Id.ToString()).ToArray()) });
        if (PersonOps.Error(r) is { } e || r.Str("session_id") is not { } session) { Answer($"No conference started: {PersonOps.Error(r) ?? "the grid sent nothing back"}"); return; }
        var names = PeopleWords(chosen.Select(c => c.Name).ToList());   // (Join's "6 items" past five)
        var cv = Open(session, $"Conference with {names}", group: false, UUID.Zero, conference: true);
        _conversations.SelectedTab = cv.Page;
        GoArea(_conversationsPage);
        if (!voice || Voice is not { } v || !UUID.TryParse(session, out var sid)) { Answer($"Conference started with {names}. What you type here goes to them all."); return; }
        var leaving = Leaving();
        _leftByHer = false;
        v.CallConference(sid, names);
        Answer($"{leaving}Conference started with {names}; calling them in voice. What you type here goes to them all.");
    }

    /// <summary>Control+W: the conversation she's in is closed. In any other area it goes back to Say: every area is a tab in
    /// Radegast, which Control+W closes, and the blind tester's friend pressed it some 170 times in December on finishing
    /// with the settings, the inventory or a person, each answered "Not in a conversation." where he was. Not away from
    /// a confirmation waiting in Notices, whose Enter would then go to Say.</summary>
    void CloseConversation()
    {
        if (_areas.SelectedTab != _conversationsPage || _conversations.SelectedTab?.Tag is not Conversation cv)
        {
            if (_areas.SelectedTab == _chatPage) Reader?.Answer("Not in a conversation.");
            else if (_areas.SelectedTab == _noticesPage && Host?.Assistant.Panel.Read(p => p.Confirm) != null) Reader?.Answer("A confirmation is waiting here: Enter confirms, Escape cancels.", keep: false);
            else GoArea(_chatPage);
            return;
        }
        if (cv.Builders) CloseBuildersTab();
        else
        {
            _convs.Remove(cv.SessionId);
            _conversations.TabPages.Remove(cv.Page);
            cv.Page.Dispose();
            _ = _ops.DoAsync("TesselIM", "leave", new JsonObject { ["session_id"] = cv.SessionId });
            if (_conversations.TabCount == 0) NoConversationsShown();
        }
        Reader?.Answer($"Closed {cv.Title}.");
        GoArea(_conversations.TabCount > 0 ? _conversationsPage : _chatPage);
    }

    // --- what arrives -----------------------------------------------------------------------------------------------

    /// <summary>A line or notice joined the feed (on the UI thread): into its history. An object's IM is a nearby line
    /// (the feed has it so, as the viewer and Radegast show one), a chat relay's line the speaker's own. Notices still
    /// waiting go to the notices area by themselves (PollNotices); one-off notices (alerts, friends online, a teleport
    /// that failed) are status lines in nearby chat, as in Radegast.</summary>
    /// <param name="spell">Incognito was on as it arrived: on screen, as anything is, and kept nowhere.</param>
    void Joined(FeedEntry e, bool spell)
    {
        NoteLinks(e.Text, e.Name);
        switch (e.Kind)
        {
            case FeedKind.Nearby:
                AppendChat(HistoryLine(e, _set.Timestamps));
                Keep(ChatLogs.NearbyKey, "Nearby chat", HistoryLine(e, stamp: false), spell);
                break;
            case FeedKind.Im or FeedKind.Group when e.Session != null:
                var cv = Open(e.Session, e.SessionName ?? e.Name, e.Kind == FeedKind.Group && !e.Conference, e.Kind == FeedKind.Im && !e.Mine ? e.From : UUID.Zero, e.Conference);
                if (cv.Other == UUID.Zero && e.Kind == FeedKind.Im && !e.Mine) cv.Other = e.From;
                Append(cv.History, HistoryLine(e, _set.Timestamps));
                Keep(e.Session, cv.Title, HistoryLine(e, stamp: false), spell, im: e.Kind == FeedKind.Im, other: cv.Other);
                break;
            case FeedKind.Notice when e.NoticeId == Guid.Empty && !InFriendsBurst(e):
                AppendChat(e.Name.Length > 0 ? (e.Text.Length > 0 && char.IsLower(e.Text[0]) ? $"{e.Name} {e.Text}" : $"{e.Name}: {e.Text}") : e.Text);
                break;
        }
    }

    /// <summary>A line as the histories show it (and as a conversation in focus is read): who, how, the words.</summary>
    static string HistoryLine(FeedEntry e, bool stamp)
    {
        var name = e.Name.Length > 0 ? e.Name : "someone";
        var line = e.Style switch
        {
            FeedStyle.Emote => $"{name} {e.Text}",
            FeedStyle.Whisper => $"{name} whispers: {e.Text}",
            FeedStyle.Shout => $"{name} shouts: {e.Text}",
            _ => $"{name}: {e.Text}",
        };
        return stamp ? $"[{DateTime.Now:HH:mm}] {line}" : line;
    }

    void AppendChat(string line) => Append(_chatHistory, line);

    /// <summary>Adds a line at the end without moving the person's place: while they're reviewing the history, the
    /// caret and selection stay where they are (Radegast's history jumped to the bottom on every line).</summary>
    void Append(TextBox box, string line)
    {
        if (box.IsDisposed) return;
        line = FriendlyLinks(line);
        bool reviewing = box.Focused;
        int start = box.SelectionStart, length = box.SelectionLength;
        // keep the history to its last ~200,000 characters
        if (box.TextLength > 200_000)
        {
            var text = box.Text;
            int cut = text.IndexOf('\n', text.Length - 150_000) + 1;
            box.Text = text[cut..];
            start = Math.Max(0, start - cut);
        }
        // a line's own line breaks as Windows' edit control shows them (a bare \n isn't one there, so an answer of
        // several paragraphs ran together as one line; the blind tester's copy of a long one took only part)
        box.AppendText((box.TextLength > 0 ? "\r\n" : "") + line.ReplaceLineEndings("\r\n"));
        if (reviewing) box.Select(start, length);
    }

    void RefreshHistories() { }   // timestamps apply to new lines; the old ones stay as they were said
}
