using LibreMetaverse;

namespace Sojourn.Access;

/// <summary>
/// A touch from a few metres off that nothing comes of. Second Life takes a touch from as far as a thing is seen, but its script
/// can turn away whoever isn't near, mostly without a word, and "Touched" is all she heard: the blind tester's advent
/// calendar (6 m off and overhead) gave its present once another person had got her closer. So where the thing neither
/// says, gives, asks nor changes anything in <see cref="AnswerMs"/>, she hears that it may want her nearer, once a thing a session.
/// Claude Opus 5.6.
/// </summary>
public sealed partial class MainForm
{
    const float AnswerFrom = 3f;
    const int AnswerMs = 5000;
    readonly HashSet<UUID> _silentTouch = new();

    /// <summary>Listens from before the touch: call it, touch, then await what it returns with whether the touch went.</summary>
    Func<bool, Task> AnswerListener(Linkset.Part p)
    {
        if (p.Hud || Host?.Session is not { } s || s.Region is not { } w || _ops.Client is not { } c || w.PrimById(p.Root) is not { } root
            || _silentTouch.Contains(p.Root) || w.PrimById(p.Id) is not { } part || _ops.Me() is not { } me) return _ => Task.CompletedTask;
        float off = Vector3.Distance(w.RegionPosition(part), me.Pos);
        if (off <= AnswerFrom) return _ => Task.CompletedTask;
        var set = s.Objects.Linkset(w, root).Select(x => x.ID).ToHashSet();
        var name = root.Properties?.Name ?? "";
        var others = s.Region.Avatars.Values.Where(a => a.ID != c.Self.AgentID).Select(a => a.FirstName).Where(n => n.Length > 2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hers = new[] { c.Self.FirstName, c.Self.Name };
        bool answered = false;
        // (a line for somebody else who touched it: "Hi Kestrel, please accept this gift!")
        bool ForAnother(string line) => !hers.Any(n => line.Contains(n, StringComparison.OrdinalIgnoreCase))
            && line.Split(' ', ',', '.', '!', '?', ':', '\'').Any(others.Contains);

        void Chat(object? _, ChatEventArgs e) { if (set.Contains(e.SourceID) && e.Type is not (ChatType.StartTyping or ChatType.StopTyping) && !ForAnother(e.Message)) answered = true; }
        void Dialog(object? _, ScriptDialogEventArgs e) { if (set.Contains(e.ObjectID)) answered = true; }
        void Question(object? _, ScriptQuestionEventArgs e) { if (set.Contains(e.ItemID) || set.Contains(e.TaskID)) answered = true; }
        void Url(object? _, LoadUrlEventArgs e) { if (set.Contains(e.ObjectID)) answered = true; }
        void Im(object? _, InstantMessageEventArgs e)
        {
            if (e.IM.Dialog is InstantMessageDialog.TaskInventoryOffered or InstantMessageDialog.MessageFromObject && e.IM.FromAgentName == name) answered = true;
        }
        void Sound(object? _, SoundTriggerEventArgs e) { if (set.Contains(e.ObjectID)) answered = true; }
        void Changed(object? _, PrimEventArgs e) { if (set.Contains(e.Prim.ID)) answered = true; }
        void Moved(object? _, TerseObjectUpdateEventArgs e) { if (set.Contains(e.Prim.ID)) answered = true; }
        c.Self.ChatFromSimulator += Chat;
        c.Self.ScriptDialog += Dialog;
        c.Self.ScriptQuestion += Question;
        c.Self.LoadURL += Url;
        c.Self.IM += Im;
        c.Sound.SoundTrigger += Sound;
        c.Objects.ObjectUpdate += Changed;
        c.Objects.TerseObjectUpdate += Moved;
        return async went =>
        {
            for (int i = 0; went && !answered && i < AnswerMs / 200; i++) await Task.Delay(200);
            c.Self.ChatFromSimulator -= Chat;
            c.Self.ScriptDialog -= Dialog;
            c.Self.ScriptQuestion -= Question;
            c.Self.LoadURL -= Url;
            c.Self.IM -= Im;
            c.Sound.SoundTrigger -= Sound;
            c.Objects.ObjectUpdate -= Changed;
            c.Objects.TerseObjectUpdate -= Moved;
            if (!went || answered || IsDisposed || _ended || !ReferenceEquals(_ops.Client, c) || w.PrimById(p.Root) == null || !_silentTouch.Add(p.Root)) return;
            Answer($"No answer from {(name.Length > 0 ? name : PartName(p))}. It's {Bearings.Metres(off)} away, and some things only answer from closer.");
        };
    }
}
