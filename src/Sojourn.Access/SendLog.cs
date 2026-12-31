using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Sojourn.Session;
using Sojourn.Session.Assistant;

namespace Sojourn.Access;

/// <summary>
/// Help > Send a log (//sendlog): a session's log sent to Studio Quire through its relay with the person's Studio Quire
/// token, with a note on what happened, other people's words left out and their names made stand-ins
/// (Sojourn.Session/LogShare.cs; sent by LogSend.cs, which the VR client's reports share). A small window of standard
/// controls, opened by the person's own key, the focus in its note; what's sent can be read before sending. Send closes it
/// at once and the log goes on its own, off the window (LogSendJob: filtered, packed and posted, 20 to 45 s on the blind
/// tester's PC), while she goes on; the outcome is said through her reader when it's done, the focus left where it is (her
/// ask: the window held her up to 44 s). One at a time; the note of one that wasn't sent is in the window again.
/// Quitting, logging out or an update's restart waits for it (up to 30 s; MainForm.WaitForLogSendAsync), and an update
/// waits to be started while one is on its way (InTheMiddle). Without a token it says that sending needs one, and where
/// problems can be reported instead. docs/access-app.md > Sending a log. Written by Claude Opus 5.5.
/// </summary>
public sealed partial class MainForm
{
    const string IssuesPage = "github.com/studio-quire/sojourn-access/issues";

    /// <summary>(The logs are listed off the window's thread: each file is opened for its first line, and on the
    /// blind tester's PC, short of memory, that held the window a second and more.)</summary>
    async void SendLog()
    {
        if (_logSend is { IsCompleted: false })
        {
            Answer("Your log is still on its way to Studio Quire. I'll say when it's gone; then you can send another.");
            return;
        }
        if (ProviderKeys.RelayToken() is null)
        {
            Answer("Sending a log needs a token from Studio Quire, pasted into the key row in Alt+0's Assistant group. "
                + $"Without one, problems can be reported on the issues page, {IssuesPage}.");
            return;
        }
        var all = await Task.Run(() => LogShare.Sessions(Path.Combine(_opt.BaseDir, "logs")));
        if (IsDisposed) return;
        var logs = all.Where(s => s.Sendable).ToList();
        if (logs.Count == 0) { Answer("There's no log this version can send yet."); return; }
        var current = Host?.SessionLogPath is { } p ? Path.GetFullPath(p) : null;
        RealInput.Ours(() =>
        {
            using var f = new SendLogForm(logs, current, all.Count - logs.Count, _unsentNote);
            f.ShowDialog(this);
            if (f.Job is { } job) StartLogSend(job);
        });
    }

    /// <summary>The log being sent (its words once it's gone), or the last one; one at a time.</summary>
    Task? _logSend;
    /// <summary>The note of a log that wasn't sent, for the window next time.</summary>
    string? _unsentNote;

    /// <summary>Off the window: said as it starts and as it ends, the focus left alone.</summary>
    void StartLogSend(LogSendJob job)
    {
        Answer("Sending your log. I'll say when it's gone.");
        _unsentNote = null;
        var log = Host?.Log;
        _logSend = Task.Run(async () =>
        {
            var (words, sent) = await job.RunAsync(log);
            if (!sent) _unsentNote = job.Note.Length > 0 ? job.Note : null;
            // (said by the reader, which reads over any window; the window gone, the log has it)
            try { if (!IsDisposed) BeginInvoke(() => Answer(words)); }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { log?.LogInformation("sendlog: done, the window gone: {Words}", words); }
        });
    }

    /// <summary>For quitting, logging out and an update's restart: a log on its way is waited for, up to 30 s, and said
    /// (the window still up to say it), once a send: quitting waits for it, then ends the session, which waits too, and
    /// each had its own 30 s (Neon's audit, 2026-12-30). False if it was still going when the wait ran out.</summary>
    Task<bool> WaitForLogSendAsync()
    {
        if (_logSend is not { IsCompleted: false } sending) return Task.FromResult(true);
        if (_logWaitFor != sending) (_logWaitFor, _logWait) = (sending, WaitForLogAsync(sending));
        return _logWait!;
    }

    Task? _logWaitFor;
    Task<bool>? _logWait;

    async Task<bool> WaitForLogAsync(Task sending)
    {
        Answer("Your log is still on its way to Studio Quire: waiting for it, up to 30 seconds.");
        Host?.Log.LogInformation("sendlog: waiting for the log on its way before the session ends");
        var done = await Task.WhenAny(sending, Task.Delay(30_000)) == sending;
        if (!done) Host?.Log.LogWarning("sendlog: the session ended with the log still on its way: most likely not sent");
        else await Task.Delay(1500);   // (time to hear how it went)
        return done;
    }

    /// <summary>For the quit and log out questions: a sentence on a log on its way, or nothing.</summary>
    string LogSendWords(string doing) =>
        _logSend is { IsCompleted: false } ? $"Your log is still on its way to Studio Quire; {doing} waits for it, up to 30 seconds. " : "";
}

/// <summary>A log chosen to send, with its note and the token, sent off the window: filtered (other people's words left
/// out), packed and posted, returning what to say and whether it went. Lives apart from the window, which is gone by the
/// time it runs.</summary>
sealed record LogSendJob(LogShare.Session Chosen, string Note, string Token, bool Current)
{
    public async Task<(string Words, bool Sent)> RunAsync(ILogger? log)
    {
        const string Again = " Help, Send a log, tries again.";
        try
        {
            var (filtered, why) = SendLogForm.Filtered(Chosen);
            if (filtered is not { } r) return (why!, false);
            var (body, cut) = LogSend.Pack(r.Text, text => new JsonObject
            {
                ["v"] = 1, ["app"] = $"Sojourn Access {AppInfo.Version}", ["commit"] = AppInfo.Commit,
                ["session"] = Chosen.Started.ToString("yyyy-MM-dd HH:mm:ss"), ["current"] = Current,
                ["note"] = Note, ["lines"] = r.Lines, ["left_out"] = r.LeftOutLines, ["log"] = text,
            });
            // (the test's: held a while before it's posted, to act while one's on its way)
            if (int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_SENDLOG_WAIT"), out var wait) && wait > 0)
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(wait, 60)));
            var res = await LogSend.PostAsync(body, Token, $"SojournAccess/{AppInfo.Version}");
            if (res.Unreached is { } unreached)
            {
                log?.LogWarning("sendlog: {Msg}", unreached);
                return ($"Your log wasn't sent: Studio Quire couldn't be reached ({unreached}).{Again}", false);
            }
            if (res.Ok)
            {
                log?.LogInformation("sendlog: {File} sent ({Lines} lines, {Out} with words left out, {Kb} KB{Cut})", Path.GetFileName(Chosen.Path),
                    r.Lines, r.LeftOutLines, body.Length / 1024, cut ? ", cut to fit: its start and as much of its end as fits" : "");
                return ("Log sent to Studio Quire. Thank you." + (cut ? " It was long, so its start and as much of its end as fits were sent, without the part between." : ""), true);
            }
            var told = res.Message;
            log?.LogWarning("sendlog: the relay answered {Status}: {Msg}", res.Status, told ?? "");
            return (res.Status switch
            {
                401 => "Studio Quire didn't accept your token, so your log wasn't sent. The key row in Alt+0's Assistant group takes a new one.",
                429 => told ?? "Too many logs sent today, so this one wasn't. Try again tomorrow.",
                _ => $"Your log wasn't sent: {told ?? $"Studio Quire's server had a problem ({res.Status})"}.{Again}",
            }, false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log?.LogWarning(e, "sendlog: failed");
            return ($"Your log wasn't sent: something went wrong inside Sojourn Access (the log has the details).{Again}", false);
        }
    }
}

sealed class SendLogForm : Form
{
    readonly List<LogShare.Session> _logs;
    readonly string? _current;
    readonly ComboBox _which;
    readonly TextBox _note;
    readonly Button _send, _review, _cancel;

    /// <summary>The log to send, once Send was pressed (the window closed then): sent off the window (MainForm.StartLogSend).</summary>
    public LogSendJob? Job { get; private set; }

    /// <param name="note">The note of a log that wasn't sent, to send again.</param>
    public SendLogForm(List<LogShare.Session> logs, string? current, int older, string? note = null)
    {
        _logs = logs;
        _current = current;
        Name = "sendLog";
        Text = AccessibleName = "Send a log to Studio Quire";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ShowInTaskbar = false;

        _note = new TextBox
        {
            Name = "sendLogNote", AccessibleName = "What happened", Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            Width = 440, Height = 110, MaxLength = 4000, Text = note ?? "",
            AccessibleDescription = "Optional: what you were doing and what went wrong. Other people's words are left out of the log.",
        };
        _which = new ComboBox { Name = "sendLogSession", AccessibleName = "Session", DropDownStyle = ComboBoxStyle.DropDownList, Width = 440 };
        foreach (var s in logs) _which.Items.Add(Words(s));
        _which.SelectedIndex = 0;
        var what = new TextBox
        {
            Name = "sendLogWhat", AccessibleName = "What's sent", Multiline = true, ReadOnly = true, Width = 440, Height = 120,
            BackColor = SystemColors.Window, ScrollBars = ScrollBars.Vertical,
            Text = "Sent to Studio Quire's server, with your token: the session's log and your note. "
                + "The log keeps what Sojourn Access did and read out to you, your own chat, what objects said, the assistant's replies, "
                + "errors and timings. It leaves out everything other people said or wrote, and their names become person 1, "
                + "person 2 and so on; yours becomes me. Studio Quire keeps it for 30 days."
                + (older > 0 ? " Logs from before this version can't be sent." : ""),
        };
        _review = new Button { Name = "sendLogReview", Text = "&Review what's sent", AutoSize = true };
        _send = new Button { Name = "sendLogSend", Text = "Se&nd", AutoSize = true };
        _cancel = new Button { Name = "sendLogCancel", Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = _cancel;
        AcceptButton = _send;   // Enter in the note stays a new line (AcceptsReturn)

        var t =new TableLayoutPanel { ColumnCount = 2, RowCount = 4, AutoSize = true, Padding = new Padding(10), Dock = DockStyle.Fill };
        t.Controls.Add(new Label { Text = "&What happened", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 0);
        t.Controls.Add(_note, 1, 0);
        t.Controls.Add(new Label { Text = "&Session", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        t.Controls.Add(_which, 1, 1);
        t.Controls.Add(new Label { Text = "What's sent", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top }, 0, 2);
        t.Controls.Add(what, 1, 2);
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        row.Controls.AddRange(new Control[] { _send, _review, _cancel });
        t.Controls.Add(row, 1, 3);
        Controls.Add(t);
        ActiveControl = _note;

        _review.Click += async (_, _) => await ReviewAsync();
        _send.Click += (_, _) => Send();
        // (the note kept from one that wasn't sent: the caret at its end, to add to it)
        Shown += (_, _) => { _note.SelectionStart = _note.TextLength; _note.SelectionLength = 0; };
    }

    string Words(LogShare.Session s) =>
        _current != null && string.Equals(Path.GetFullPath(s.Path), _current, StringComparison.OrdinalIgnoreCase)
            ? $"This session, started at {s.Started:HH:mm}"
            : (s.Started.Date == DateTime.Today ? "Today" : s.Started.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : $"{s.Started:dddd d MMMM}")
                + $", {s.Started:HH:mm} to {Ended(s):HH:mm}";

    /// <summary>When a session ended, by its log's last write: with only when each began, the blind tester sent the one before the one she
    /// meant.</summary>
    static DateTime Ended(LogShare.Session s)
    {
        try { return File.GetLastWriteTime(s.Path) is var at && at > s.Started ? at : s.Started; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return s.Started; }
    }

    LogShare.Session Chosen => _logs[Math.Max(0, _which.SelectedIndex)];

    /// <summary>The chosen log with other people's words left out, worked out off the window's thread: on the blind
    /// tester's PC the filter held the window over 2 s, with nothing read meanwhile.</summary>
    static Task<(LogShare.Result? Result, string? Why)> FilteredAsync(LogShare.Session chosen) => Task.Run(() => Filtered(chosen));

    /// <summary>The filter itself (the sending job runs it off the window too), or why not.</summary>
    internal static (LogShare.Result? Result, string? Why) Filtered(LogShare.Session chosen)
    {
        try
        {
            var r = LogShare.Filter(LogShare.Read(chosen.Path), chosen.Started);
            return (r, r is null ? "That log is from an older version and can't be sent." : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"That log couldn't be read ({e.Message}).");
        }
    }

    /// <summary>The filtered text in a read-only window, as F1's keys are shown; Escape closes it.</summary>
    async Task ReviewAsync()
    {
        // (the buttons left as they are: one disabled under the focus would move it, and the reader with it)
        if (_reviewing) return;
        _reviewing = true;
        (LogShare.Result? Result, string? Why) got;
        try { got = await FilteredAsync(Chosen); }
        finally { _reviewing = false; }
        if (IsDisposed || Job != null) return;
        if (got.Result is not { } r) { Speak(got.Why!); return; }
        using var f = new Form
        {
            Name = "sendLogText", Text = "What's sent", AccessibleName = "What's sent", Size = new Size(720, 560),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
        };
        var text = new TextBox
        {
            Name = "sendLogTextBox", AccessibleName = $"What's sent: {r.Lines} lines, {r.LeftOutLines} with words left out",
            // one log line a line (no wrapping), so the arrows read it line by line; no length limit (MaxLength 0)
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, MaxLength = 0,
            BackColor = SystemColors.Window, Text = r.Text.Replace("\n", "\r\n"),
        };
        var close = new Button { Name = "sendLogTextClose", Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        f.CancelButton = close;
        var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom };
        row.Controls.Add(close);
        f.Controls.Add(text);
        f.Controls.Add(row);
        f.ActiveControl = text;
        f.Shown += (_, _) => { text.SelectionStart = 0; text.SelectionLength = 0; };
        f.ShowDialog(this);
    }

    bool _reviewing;

    /// <summary>Send: the log as chosen and the note as written at the press, handed over, and the window closed at once.
    /// Review still getting it ready: Send waits for it.</summary>
    void Send()
    {
        if (_reviewing) { Speak("Still getting the log ready to review: press Send after."); return; }
        if (Job != null) return;
        if (ProviderKeys.RelayToken() is not { } token) { Speak("The Studio Quire token isn't kept any more: the key row in Alt+0's Assistant group takes it."); return; }
        var chosen = Chosen;
        Job = new LogSendJob(chosen, _note.Text.Trim(), token, Words(chosen).StartsWith("This session", StringComparison.Ordinal));
        DialogResult = DialogResult.OK;
    }

    /// <summary>Said through the person's screen reader (the main window's announcer, which reads over any window).</summary>
    void Speak(string text) => (Owner as MainForm)?.Answer(text);
}
