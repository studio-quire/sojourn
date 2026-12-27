using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>Small modal dialogs from standard controls, each opened by the person's own key (so the focus going into
/// them is theirs): a line of text asked for, a person picked, a sound chosen by ear.</summary>
public static class Dialogs
{
    /// <summary>A labelled edit box with OK and Cancel; the text, or null when cancelled or left empty (allowEmpty: ""
    /// for OK on an empty box). secret: a password box (screen readers say each character as a star; paste and typing
    /// work as usual).</summary>
    public static string? Ask(IWin32Window owner, string title, string label, string text = "", bool secret = false, bool allowEmpty = false)
    {
        using var f = Frame(title);
        var box = new LineBox { Name = "answer", AccessibleName = label, Text = text, Width = 360, UseSystemPasswordChar = secret };
        var t = Table(f, 2);
        t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(box, 1, 0);
        t.Controls.Add(Buttons(f), 1, 1);
        box.SelectAll();
        f.ActiveControl = box;
        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return box.Text.Trim().Length > 0 || allowEmpty ? box.Text.Trim() : null;
    }

    /// <summary>Text of several lines (a group's charter): Enter starts a new line, Control+Enter or OK takes it, Escape
    /// cancels. The text (empty allowed), or null when cancelled.</summary>
    public static string? AskLines(IWin32Window owner, string title, string label, string text = "")
    {
        using var f = Frame(title);
        var box = new LineBox
        {
            Name = "answer", AccessibleName = label, Text = text.ReplaceLineEndings("\r\n"), Width = 420, Height = 180,
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 0,
        };
        var t = Table(f, 2);
        t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, MaximumSize = new Size(200, 0) }, 0, 0);
        t.Controls.Add(box, 1, 0);
        t.Controls.Add(Buttons(f), 1, 1);
        f.AcceptButton = null;   // (Enter is the box's new line)
        box.KeyDown += (_, e) => { if (e.KeyData == (Keys.Control | Keys.Enter)) { e.Handled = e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; } };
        box.SelectionStart = box.Text.Length;
        f.ActiveControl = box;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text.ReplaceLineEndings("\n").TrimEnd() : null;
    }

    public sealed record Someone(UUID Id, string Name, string Where);

    /// <summary>
    /// Someone picked: the people listed (nearby, friends), narrowed as a name is typed; Enter on the list or in the
    /// box takes the one selected (in the box: the only match, or a full name the grid knows, by find). describe: what
    /// Control+D does with the one selected.
    /// </summary>
    public static Someone? Pick(IWin32Window owner, string title, List<Someone> people, Func<string, Task<Someone?>> find, string listName = "People", Action<Someone>? describe = null)
    {
        using var f = Frame(title);
        var box = new LineBox { Name = "pickName", AccessibleName = "Name", Width = 360 };
        var list = new ListBox { Name = "pickList", AccessibleName = listName, Width = 360, Height = 220, IntegralHeight = false };
        var t = Table(f, 3);
        t.Controls.Add(new Label { Text = "&Name", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(box, 1, 0);
        t.Controls.Add(new Label { Text = "&" + listName, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 1);
        t.Controls.Add(list, 1, 1);
        t.Controls.Add(Buttons(f), 1, 2);
        Someone? chosen = null;
        void Fill()
        {
            var w = box.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var p in people.Where(p => w.Length == 0 || p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                list.Items.Add(new Shown(p));
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            list.EndUpdate();
        }
        Fill();
        box.TextChanged += (_, _) => Fill();
        async void Take(bool fromBox)
        {
            if (list.SelectedItem is Shown s && (!fromBox || list.Items.Count == 1 || s.P.Name.Equals(box.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                chosen = s.P;
            else if (fromBox && box.Text.Trim().Length > 0)
            {
                box.Enabled = false;
                chosen = await find(box.Text.Trim());
                box.Enabled = true;
                if (chosen == null) { box.Focus(); return; }
            }
            if (chosen == null) return;
            f.DialogResult = DialogResult.OK;
        }
        if (describe != null)
            f.KeyDown += (_, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.D) || list.SelectedItem is not Shown s) return;
                e.Handled = e.SuppressKeyPress = true;
                describe(s.P);
            };
        f.AcceptButton = null;
        var ok = (Button)f.Tag!;
        ok.DialogResult = DialogResult.None;
        ok.Click += (_, _) => Take(f.ActiveControl == box);
        box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Take(true); } };
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Take(false); } };
        list.DoubleClick += (_, _) => Take(false);
        f.ActiveControl = list.Items.Count > 0 ? list : box;
        return f.ShowDialog(owner) == DialogResult.OK ? chosen : null;
    }

    /// <summary>
    /// Several people picked from a list of check boxes: Space marks one, a first letter finds one, Enter takes those
    /// marked (and the one selected if none is). `first` starts marked. Null when cancelled.
    /// </summary>
    public static List<Someone>? PickMany(IWin32Window owner, string title, string listName, List<Someone> people, UUID first)
    {
        using var f = Frame(title);
        var list = new CheckedListBox { Name = "pickMany", AccessibleName = listName, Width = 360, Height = 220, IntegralHeight = false, CheckOnClick = false };
        foreach (var p in people) list.Items.Add(new Shown(p), p.Id == first);
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        var t = Table(f, 2);
        t.Controls.Add(new Label { Text = "&" + listName, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 0);
        t.Controls.Add(list, 1, 0);
        t.Controls.Add(Buttons(f), 1, 1);
        f.ActiveControl = list;
        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        var chosen = list.CheckedItems.OfType<Shown>().Select(s => s.P).ToList();
        if (chosen.Count == 0 && list.SelectedItem is Shown one) chosen.Add(one.P);
        return chosen;
    }

    /// <summary>One of a list of words: the arrows or a first letter, Enter takes it, Escape leaves it. Its index, or null.</summary>
    public static int? Choose(IWin32Window owner, string title, string listName, IReadOnlyList<string> words, int current)
    {
        using var f = Frame(title);
        var list = new ListBox { Name = "chooseList", AccessibleName = listName, Width = 360, Height = 260, IntegralHeight = false };
        foreach (var w in words) list.Items.Add(w);
        list.SelectedIndex = Math.Clamp(current, 0, words.Count - 1);
        var t = Table(f, 2);
        t.Controls.Add(new Label { Text = "&" + listName, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 0);
        t.Controls.Add(list, 1, 0);
        t.Controls.Add(Buttons(f), 1, 1);
        f.ActiveControl = list;
        return f.ShowDialog(owner) == DialogResult.OK && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
    }

    /// <summary>
    /// One of a list of sounds chosen by ear: each played as the selection reaches it (the arrows, a first letter), the
    /// one in use selected and said so; Enter takes the one selected, Escape leaves it as it was. Above the list, Find
    /// (Alt+F, or Shift+Tab from the list) narrows it to the sounds with all the words typed, how many said once typing
    /// pauses; Down or Enter there goes to them, playing the first. Its index in sounds, or null.
    /// </summary>
    public static int? ChooseSound(IWin32Window owner, string title, IReadOnlyList<string> sounds, int current, Action<int> play, Action<string>? say = null)
    {
        using var f = Frame(title);
        var box = new LineBox { Name = "soundFind", AccessibleName = "Find", Width = 300 };
        var list = new ListBox { Name = "soundList", AccessibleName = "Sounds", Width = 300, Height = 220, IntegralHeight = false };
        var shown = new List<int>();   // the rows: indices into sounds
        bool filling = false;
        void Fill()
        {
            var words = box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int keep = list.SelectedIndex >= 0 ? shown[list.SelectedIndex] : current;
            filling = true;
            list.BeginUpdate();
            list.Items.Clear();
            shown.Clear();
            for (int i = 0; i < sounds.Count; i++)
                if (words.All(w => sounds[i].Contains(w, StringComparison.OrdinalIgnoreCase)))
                {
                    shown.Add(i);
                    list.Items.Add(i == current ? $"{sounds[i]}, in use" : sounds[i]);
                }
            list.SelectedIndex = shown.IndexOf(keep) is >= 0 and var at ? at : shown.Count > 0 ? 0 : -1;
            list.EndUpdate();
            filling = false;
        }
        Fill();
        list.SelectedIndexChanged += (_, _) => { if (!filling && list.SelectedIndex >= 0) play(shown[list.SelectedIndex]); };
        using var pause = new System.Windows.Forms.Timer { Interval = 600 };
        pause.Tick += (_, _) =>
        {
            pause.Stop();
            say?.Invoke(shown.Count == 0 ? "No sound has those words." : shown.Count == 1 ? "1 sound." : $"{shown.Count} sounds.");
        };
        box.TextChanged += (_, _) => { Fill(); pause.Stop(); pause.Start(); };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Down or Keys.Enter) || e.Modifiers != Keys.None) return;
            e.Handled = e.SuppressKeyPress = true;
            pause.Stop();
            if (shown.Count == 0) { say?.Invoke("No sound has those words."); return; }
            if (list.SelectedIndex < 0) { filling = true; list.SelectedIndex = 0; filling = false; }
            list.Focus();
            play(shown[list.SelectedIndex]);
        };
        var t = Table(f, 3);
        t.Controls.Add(new Label { Text = "&Find", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(box, 1, 0);
        t.Controls.Add(new Label { Text = "&Sounds", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 1);
        t.Controls.Add(list, 1, 1);
        t.Controls.Add(Buttons(f), 1, 2);
        f.ActiveControl = list;
        return f.ShowDialog(owner) == DialogResult.OK && list.SelectedIndex >= 0 ? shown[list.SelectedIndex] : null;
    }

    sealed record Shown(Someone P)
    {
        public override string ToString() => P.Where.Length > 0 ? $"{P.Name}, {P.Where}" : P.Name;
    }

    /// <summary>An abuse report as she fills it in: a line that sums it up, which kind (its place in the list), what happened, and whether a
    /// picture goes with it.</summary>
    public sealed record Report(string Summary, int Kind, string Details, bool Picture);

    /// <summary>The report's window, with what was in it before where it came back; null when cancelled. OK goes on only with a kind picked
    /// and a line written, the focus on what's missing, which its description says.</summary>
    public static Report? AskReport(IWin32Window owner, string about, IReadOnlyList<string> kinds, Report was)
    {
        using var f = Frame(about.Length > 0 ? $"Report {about} to Linden Lab" : "Report abuse to Linden Lab");
        f.Name = "report";
        var kind = new ComboBox { Name = "reportKind", AccessibleName = "What kind of abuse", DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
        kind.Items.Add("(choose one)");
        foreach (var k in kinds) kind.Items.Add(k);
        kind.SelectedIndex = was.Summary.Length > 0 ? was.Kind + 1 : 0;
        var line = new LineBox { Name = "reportSummary", AccessibleName = "In one line", AccessibleDescription = "up to 100 characters", Text = was.Summary, Width = 420, MaxLength = 100 };
        var details = new LineBox
        {
            Name = "reportDetails", AccessibleName = "What happened", AccessibleDescription = about.Length > 0 ? "up to 280 characters" : "up to 280 characters; say who or what it's about",
            Text = was.Details.ReplaceLineEndings("\r\n"), Width = 420, Height = 90, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 280,
        };
        var picture = new CheckBox { Name = "reportPicture", Text = "Send a &picture of what's around you now", AutoSize = true, Checked = was.Picture };
        var t = Table(f, 6);
        void Row(int i, string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, i);
            t.Controls.Add(c, 1, i);
        }
        Row(0, "&What kind of abuse", kind);
        Row(1, "In one &line", line);
        Row(2, "What &happened", details);
        t.Controls.Add(picture, 1, 3);
        t.Controls.Add(new Label { Text = "Nothing is sent yet: OK shows you the whole report in Notices first.", AutoSize = true }, 1, 4);
        var row = Buttons(f);
        t.Controls.Add(row, 1, 5);
        var ok = (Button)f.Tag!;
        ok.AccessibleDescription = "shows you the whole report in Notices; nothing is sent until you confirm it there";
        ok.DialogResult = DialogResult.None;
        ok.Click += (_, _) =>
        {
            if (kind.SelectedIndex < 1) kind.Focus();
            else if (line.Text.Trim().Length == 0) line.Focus();
            else f.DialogResult = DialogResult.OK;
        };
        f.ActiveControl = kind;
        return f.ShowDialog(owner) == DialogResult.OK
            ? new Report(line.Text.Trim(), kind.SelectedIndex - 1, details.Text.ReplaceLineEndings("\n").Trim(), picture.Checked) : null;
    }

    static Form Frame(string title) => new()
    {
        Text = title, AccessibleName = title, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
        StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ShowInTaskbar = false,
        KeyPreview = true,
    };

    static TableLayoutPanel Table(Form f, int rows)
    {
        var t = new TableLayoutPanel { ColumnCount = 2, RowCount = rows, AutoSize = true, Padding = new Padding(10), Dock = DockStyle.Fill };
        f.Controls.Add(t);
        return t;
    }

    /// <summary>OK and Cancel (Escape); OK is kept in the form's Tag for dialogs that take it over.</summary>
    static FlowLayoutPanel Buttons(Form f)
    {
        var ok = new Button { Name = "ok", Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Name = "cancel", Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        f.Tag = ok;
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        row.Controls.Add(ok);
        row.Controls.Add(cancel);
        return row;
    }
}

/// <summary>Quitting while in world: "Log out and quit?", Quit (Enter) or Stay (Escape), the focus on Quit.</summary>
static class QuitDialog
{
    public static bool Ask(IWin32Window owner, string question = "Log out and quit?", string title = "Quit Sojourn Access?", string yes = "&Quit")
    {
        using var f = new Form
        {
            Name = "quit", Text = title, AccessibleName = title, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ShowInTaskbar = false, Padding = new Padding(10),
        };
        var quit = new Button { Name = "quitYes", Text = yes, AutoSize = true, DialogResult = DialogResult.OK };
        var stay = new Button { Name = "quitNo", Text = "&Stay", AutoSize = true, DialogResult = DialogResult.Cancel };
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        row.Controls.Add(new Label { Text = question, AutoSize = true, Anchor = AnchorStyles.Left });
        row.Controls.Add(quit);
        row.Controls.Add(stay);
        f.Controls.Add(row);
        f.AcceptButton = quit;
        f.CancelButton = stay;
        f.ActiveControl = quit;
        return f.ShowDialog(owner) == DialogResult.OK;
    }
}
