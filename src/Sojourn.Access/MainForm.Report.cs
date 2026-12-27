using System.Text.Json.Nodes;
using LibreMetaverse;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// Report abuse, as the official viewer's (its Report Abuse window; Session's SojournReport does the sending): Report abuse... on a person's menu
/// and on an object's, in the Help menu, and `//report NAME`. A window for what kind it is, a line that sums it up and what
/// happened; then the whole report waits in Notices, and only her own Enter there sends it to Linden Lab. Until now only the assistant
/// could, and nothing said so (the blind tester asked for it). Claude Opus 5.6.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>//report: about someone near or anyone on the grid by name, a thing near by its name, or about nobody named.</summary>
    async Task ReportWordsAsync(string words)
    {
        words = Typed.Name(words);
        if (words.Length == 0) { await ReportAsync(null, null, ""); return; }
        if (await _ops.FindPersonAsync(words) is { } p) { await ReportAsync(p.Id, null, p.Name); return; }
        if (await FindForSoundAsync(words) is { Group: false } known) { await ReportAsync(known.Id, null, known.Name); return; }
        if ((await _ops.ObjectsAsync(96, 5, words)).FirstOrDefault() is { } t) { await ReportAsync(null, t.Id, t.Name); return; }
        if (await FindSomeoneAsync(words) is { } grid) { await ReportAsync(grid.Id, null, grid.Name); return; }
        Answer($"Nobody and nothing called {words} found. //report alone reports something without a name: say who or what in the details.");
    }

    async Task ReportAsync(UUID? person, UUID? thing, string name)
    {
        if (_ops.Client == null) { Answer("Not in world yet."); return; }
        var r = await _ops.ReadAsync("SojournReport", "categories", new JsonObject());
        if (PersonOps.Error(r) is { } none) { Answer($"Can't report just now: {none}"); return; }
        var kinds = (r["categories"] as JsonArray ?? new()).OfType<JsonObject>().Select(k => (Value: k.Int("value", 0), Label: k.Str("label") ?? "")).Where(k => k.Label.Length > 0).ToList();
        string about = name.Length == 0 ? "" : thing != null ? $"{name}, an object" : name;
        var said = new Dialogs.Report("", 0, "", false);
        while (true)
        {
            if (Dialogs.AskReport(this, about, kinds.Select(k => k.Label.Replace(" > ", ": ")).ToList(), said) is not { } filled) { Answer("Nothing sent."); return; }
            said = filled;
            var args = new JsonObject { ["category"] = kinds[said.Kind].Value, ["summary"] = said.Summary, ["details"] = said.Details, ["picture"] = said.Picture };
            if (person is { } who) args["about"] = who.ToString();
            if (thing is { } what) args["object"] = what.ToString();
            var back = SaySlow(said.Picture ? "Taking the picture. That can take a while." : "Getting the report ready.");
            var draft = await _ops.DoAsync("SojournReport", "draft", args);
            back();
            if (PersonOps.Error(draft) is { } wrong)
            {
                // (Linden Lab takes these another way: said whole, and nothing of hers lost)
                Answer(wrong.Contains("copyright", StringComparison.OrdinalIgnoreCase)
                    ? "Linden Lab doesn't take copyright complaints as abuse reports. They have a page for them: secondlife.com/corporate/dmca. Nothing was sent."
                    : $"Not ready to send: {wrong}");
                if (wrong.Contains("copyright", StringComparison.OrdinalIgnoreCase)) return;
                continue;
            }
            if (await ConfirmedAsync("SojournReport", "send", new JsonObject { ["draft"] = draft.Str("draft") }) is not { } sent) return;
            if (PersonOps.Error(sent) is { } e) { Answer($"Not sent: {e}"); return; }
            Answer("Sent to Linden Lab. They don't usually write back about what they do."
                + (person != null && !IsBlocked(person.Value) ? $" //block {name} stops anything more from them reaching you." : ""));
            return;
        }
    }

    bool IsBlocked(UUID id) => _ops.Client?.Self.MuteList.Values.Any(m => m.ID == id) == true;
}
