using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LibreMetaverse;
using Sojourn.Core;

namespace Sojourn.Access;

/// <summary>
/// Scripts past the editor's own keys (docs/access-app.md > Scripts): how a save's errors are worded, so the editor can go to
/// them (EditorForm's F8), and a script or notecard inside an object opened and saved through the same editor, the save waiting
/// for her confirmation as the gate has it. Claude Opus 5.5.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>What a new script starts as: the official viewer's own.</summary>
    const string NewScriptText = "default\n{\n    state_entry()\n    {\n        llSay(0, \"Hello, Avatar!\");\n    }\n\n    touch_start(integer total_number)\n    {\n        llSay(0, \"Touched.\");\n    }\n}\n";

    // "(3, 5) : ERROR : Syntax error" (Second Life's), "(0,35): Error: undefined name" (OpenSim's): both count from nought
    static readonly Regex CompilerLine = new(@"^\s*\((\d+),\s*(\d+)\)\s*:?\s*(?:error\s*:\s*)?(.+)$", RegexOptions.IgnoreCase);

    /// <summary>A compiler's lines as "Line 3, column 5: Syntax error" where they say where, as they came otherwise.</summary>
    static List<string> ScriptErrorLines(IEnumerable<string>? raw)
    {
        var lines = new List<string>();
        foreach (var e in raw ?? Array.Empty<string>())
        {
            var m = CompilerLine.Match(e);
            lines.Add(m.Success ? $"Line {int.Parse(m.Groups[1].Value) + 1}, column {int.Parse(m.Groups[2].Value) + 1}: {m.Groups[3].Value.Trim()}" : e.Trim());
        }
        return lines;
    }

    /// <summary>What a script's save says, and what goes in the editor's errors box.</summary>
    static (string Said, string? Errors, string? Now) ScriptSaved(List<string> errors) => errors.Count == 0
        ? ("Saved and compiled.", null, null)
        : ($"Saved; {errors.Count} {(errors.Count == 1 ? "error" : "errors")}, F8 goes to each: {string.Join(" ", errors.Take(3))}", string.Join("\r\n", errors), null);

    /// <summary>Said on opening something read only for want of modify rights.</summary>
    static string NoModifyWords(string name, CardHeld? card) =>
        $"{name} is no-modify: you can read it{(card is { Any: true } ? " and copy what it holds" : "")}, but not change it.";

    static string? Joined(string? a, string? b) => a == null ? b : b == null ? a : $"{a} {b}";

    static string RpcError(JsonNode? r) => r?["rpc_error"]?["message"]?.ToString() ?? r?["error"]?.ToString() ?? "no answer";

    async Task<JsonObject> ContentRpcAsync(string method, JsonObject args)
    {
        var (_, r) = await Host!.Session.Scripts.RpcAsync(method, args, TimeSpan.FromSeconds(60), CancellationToken.None);
        return r as JsonObject ?? new JsonObject();
    }

    /// <summary>Enter on a script or notecard inside what's being edited: read from the object (a script needs copy and modify
    /// on it, as the viewer's editor asks) into the editor; a save goes back into the object. A script has the viewer's Mono
    /// and Running boxes and Reset; a card, what it holds.</summary>
    async Task OpenContentAsync(ContentItem c)
    {
        var prim = _buildId;
        bool script = c.Running != null;
        var read = await ContentRpcAsync("object.content.get", new JsonObject { ["prim_id"] = prim.ToString(), ["item_id"] = c.Id.ToString() });
        if (read["result"] is not JsonObject got)
        {
            var why = RpcError(read);
            Answer($"Couldn't open {c.Name}: {(why.Contains("Insufficient permissions") ? "that takes copy and modify rights on it."
                : why.StartsWith("Timeout", StringComparison.Ordinal) ? "Second Life didn't send its text." : why)}");
            return;
        }
        // (a blank window says nothing to a screen reader: the blind tester's train script opened so)
        bool empty = string.IsNullOrWhiteSpace(got.Str("content")) && got["embedded"] is not JsonArray { Count: > 0 };
        // a Lua script stays Lua; otherwise Mono unless the grid says it's LSL2 (Mono is Second Life's default)
        var vm = got.Str("vm");
        var card = script ? null : new CardHeld(this, _pane, c.Name, c.Id, prim, got);
        // read only without modify on it or on the object, as the viewer's editors open it (LLPreview::canModify): a
        // creator's no-modify card in the blind tester's sound box was saved and failed with "Upload failed: failure"
        // after she copied what it held
        bool canModify = got["can_modify"]?.GetValue<bool>() ?? true;
        EditorForm? editor = null;
        editor = new EditorForm(script ? "Script" : "Notecard", c.Name, got.Str("content") ?? "", async text =>
        {
            var args = new JsonObject { ["prim_id"] = prim.ToString(), ["item_id"] = c.Id.ToString(), ["content"] = text };
            // a save that doesn't compile leaves a script stopped; Running checked, it runs once a save compiles
            if (script) { args["running"] = editor!.Running; args["vm"] = vm == "luau" ? "luau" : editor.Mono ? "mono" : "lsl2"; }
            card?.AddTo(args);
            if (await ConfirmedCallAsync(ContentRpcAsync("object.content.save", args), args, editor) is not { } saved) return ("Not saved.", null, null);
            if (saved["result"] is not JsonObject done) return ($"Not saved: {RpcError(saved)}", null, null);
            if (card != null) return await card.SavedAsync(done);
            var diags = (done["diagnostics"] as JsonArray)?.OfType<JsonObject>().Select(d => d.Int("row", 0) is > 0 and var row
                ? $"Line {row}, column {d.Int("column", 0)}: {d.Str("message")}" : d.Str("message") ?? "").Where(x => x.Length > 0).ToList() ?? new();
            if (diags.Count == 0 && done["compiled"]?.GetValue<bool>() == false) return ("Saved, but it didn't compile, and nothing said why.", null, null);
            return ScriptSaved(ScriptErrorLines(diags));
        }, text => Reader?.Answer(text, keep: false), readOnly: !canModify, caretAtEnd: false);
        if (script)
            editor.UseScriptSwitches(mono: vm != "lsl2", monoShown: vm != "luau", running: got["running"]?.GetValue<bool>() ?? c.Running ?? true,   // (the region slow to say: as the list had it; not known at all, a save mustn't stop it)
                setRunning: want => SetRunningAsync(prim, c, want), reset: () => ResetScriptAsync(prim, c));
        card?.Opened(editor);
        if (Joined(canModify ? null : NoModifyWords(c.Name, card), card?.Said) is { } heldSaid) editor.Shown += (_, _) => Reader?.Answer(heldSaid, keep: false);
        else if (empty) editor.Shown += (_, _) => Reader?.Answer($"{c.Name} came with no text: it's empty there, or Second Life sent none.", keep: false);
        editor.OpenFirstLink = OpenFirstLink;
        editor.FormClosed += (_, _) =>
        {
            if (IsDisposed) return;
            Activate();
            _buildRows.Focus();
            _ = ShowBuildRowsAsync();
        };
        editor.Show(this);
    }

    /// <summary>The editor's Running box: the script run or stopped at once, as the viewer's box does; the grid's answer.</summary>
    async Task<bool?> SetRunningAsync(UUID prim, ContentItem c, bool want)
    {
        var r = await _ops.DoAsync("TesselBuild", "script", new JsonObject { ["id"] = prim.ToString(), ["item_id"] = c.Id.ToString(), ["running"] = want });
        if (PersonOps.Error(r) is { } e) { Answer($"Not changed: {e}"); return null; }
        bool now = r["running"]?.GetValue<bool>() ?? want;
        Answer(now == want ? (now ? "Running." : "Stopped.")
            : want ? "Not running: Second Life didn't start it. A script that doesn't compile can't run: Control+S shows its errors." : "Still running: Second Life didn't stop it.");
        return now;
    }

    /// <summary>The editor's Reset: the script starts over, as the viewer's button does.</summary>
    async Task ResetScriptAsync(UUID prim, ContentItem c)
    {
        var r = await _ops.DoAsync("TesselBuild", "script", new JsonObject { ["id"] = prim.ToString(), ["item_id"] = c.Id.ToString(), ["reset"] = true });
        Answer(PersonOps.Error(r) is { } e ? $"Not reset: {e}" : $"Reset {c.Name}: it starts over.");
    }
}
