using System.Globalization;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Does the steps of a routine, for one item or hundreds.</summary>
public class Runner(IAsk ask, TeamsBot teams, Func<string, CancellationToken, Task<string>> ai)
{
    public record Result(int Done, List<string> Skipped, bool NoMore);
    enum Outcome { Ok, Skip, NoMore }

    public static int Total(Routine r) => r.UntilNoMore ? 10000 : r.Columns.Count > 0 ? r.Rows.Count : r.Times;

    static Dictionary<string, string> Vars(Routine r, int i)
    {
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["n"] = (i + 1).ToString(), ["date"] = DateTime.Now.ToString("dd-MM-yyyy"), ["today"] = DateTime.Now.ToString("d MMMM yyyy"), ["time"] = DateTime.Now.ToString("HH:mm"), ["summary"] = Extras.Summary()
        };
        var row = i < r.Rows.Count ? r.Rows[i] : null;
        foreach (var c in r.Columns)
        {
            var x = row?.GetValueOrDefault(c) ?? "";
            v[c] = x == "-" ? "" : x != "" ? x : r.Example.GetValueOrDefault(c) ?? "";
        }
        return v;
    }

    public async Task<Result> Run(Routine r, int from, int total, bool checkFirst, CancellationToken ct, int depth = 0)
    {
        if (depth > 5) throw new InvalidOperationException("These routines keep calling each other.");
        var skipped = new List<string>();
        int done = 0;
        for (int i = from; i < total; i++)
        {
            var vars = Vars(r, i);
            var label = r.Columns.Count > 0 ? vars[r.Columns[0]] : $"item {i + 1}";
            Engine.Status(total >= 10000 ? $"{r.Name}: item {i + 1}" : $"{r.Name}: {i + 1} of {total}");
            var o = await Item(r, i, vars, i > from, depth, ct);
            if (o == Outcome.NoMore) return new(done, skipped, true);
            if (o == Outcome.Skip) { skipped.Add(label); Store.Log($"{r.Name}: skipped {label}"); }
            else { done++; Store.Log($"{r.Name}: done {label}"); }
            if (depth == 0) { r.Done = i + 1; Store.Save(); }
            if (checkFirst && i == from && i + 1 < total &&
                !await ask.Confirm("Please check the first one", $"I finished \"{label}\". Does it look right?", "Yes, do the rest", "Stop")) return new(done, skipped, false);
        }
        return new(done, skipped, false);
    }

    async Task<Outcome> Item(Routine r, int turn, Dictionary<string, string> vars, bool mayEnd, int depth, CancellationToken ct)
    {
        bool followed = false;
        var steps = r.Steps.Where(s => s.On).ToList();
        for (int k = 0; k < steps.Count; k++)
        {
            var s = steps[k];
            while (true)
            {
                await Engine.Ready(ct);
                try
                {
                    if (s.AskFirst)
                    {
                        var a = await ask.Choose("Shall I do this?", $"Item {turn + 1}: {Learner.Fill(s.Describe(), vars)}", "Yes", "Skip this item", "Stop");
                        if (a == 1) return Outcome.Skip;
                        if (a != 0) throw new OperationCanceledException(ct.IsCancellationRequested ? ct : StopNow());
                    }
                    await Do(s, turn, vars, depth, ct);
                    if (s.Follow != Follow.Same) followed = true;
                    break;
                }
                catch (NoMoreItems) when (!followed && mayEnd) { return Outcome.NoMore; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Store.Log($"{r.Name}, item {turn + 1}, step {k + 1}: {e.Message}");
                    var a = await ask.Choose($"I'm stuck on item {turn + 1}", $"{Learner.Fill(s.Describe(), vars)}\n\n{e.Message}", "Try again", "I did it, carry on", "Skip this item", "Stop");
                    if (a == 0) continue;
                    if (a == 1) { if (s.Follow != Follow.Same) followed = true; break; }
                    if (a == 2) return Outcome.Skip;
                    throw new OperationCanceledException(ct.IsCancellationRequested ? ct : StopNow());
                }
            }
            await Task.Delay(Math.Max(0, Store.S.StepDelayMs + s.WaitMs), ct);
        }
        return Outcome.Ok;
    }

    static CancellationToken StopNow() { Engine.Stop(); return new CancellationToken(true); }

    async Task Do(Step s, int turn, Dictionary<string, string> vars, int depth, CancellationToken ct)
    {
        var text = Learner.Fill(s.Text, vars);
        var t = s.Target?.Copy();
        if (t != null) t.Name = Learner.Fill(t.Name, vars);
        Engine.Status(Learner.Fill(s.Describe(), vars));
        int wait = Math.Max(1, Store.S.FindTimeoutSec);
        switch (s.Kind)
        {
            case StepKind.OpenApp: Launcher.Open(text); await Task.Delay(800, ct); break;
            case StepKind.OpenUrl: Launcher.OpenUrl(text); await Task.Delay(800, ct); break;
            case StepKind.Click or StepKind.DoubleClick or StepKind.RightClick:
                if (t == null) throw new InvalidOperationException("This step does not say what to click.");
                await ClickStep(t, s, turn, wait, ct);
                break;
            case StepKind.Type: await TypeInto(t, text, s.Replace, s.Follow, turn, wait, ct); break;
            case StepKind.Key:
                if (t != null) await InFront(t, wait, ct);
                Native.Press(text);
                break;
            case StepKind.Wait: await Task.Delay(TimeSpan.FromSeconds(double.TryParse(text, CultureInfo.InvariantCulture, out var sec) ? Math.Clamp(sec, 0, 3600) : 1), ct); break;
            case StepKind.WaitFor: await WaitFor(text, 60, ct); break;
            case StepKind.Notify: ask.Tell("PC Agent", text); break;
            case StepKind.Speak: Voice.Say(text); break;
            case StepKind.AskMe: if (await ask.Choose("Your turn", text, "Continue", "Stop") != 0) throw new OperationCanceledException(StopNow()); break;
            case StepKind.TeamsMessage:
                var cut = text.IndexOf(':');
                if (cut < 1) throw new InvalidOperationException("Write a Teams step as \"Name: message\".");
                await teams.Send(text[..cut].Trim(), text[(cut + 1)..].Trim(), Store.S.AskBeforeSending, ct);
                break;
            case StepKind.RunRoutine:
                var other = Store.Data.Routines.FirstOrDefault(x => x.Name.Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new NotFound($"a routine called \"{text}\"");
                await Run(other, 0, other.Columns.Count > 0 ? other.Rows.Count : other.Times, false, ct, depth + 1);
                break;
            case StepKind.AskAi: await ai(text, ct); break;
        }
    }

    static async Task ClickStep(Target t, Step s, int turn, int wait, CancellationToken ct)
    {
        var (el, win) = await Ui.Find(t, s.Follow, turn, wait, ct);
        bool right = s.Kind == StepKind.RightClick; int count = s.Kind == StepKind.DoubleClick ? 2 : 1;
        if (el != null) { Ui.ClickOn(el, win, right, count); return; }
        Native.BringToFront(win);
        Native.GetWindowRect(win, out var r);
        Ui.ClickAt(win, r.Left + (int)(t.RelX * (r.Right - r.Left)), r.Top + (int)(t.RelY * (r.Bottom - r.Top)), "that spot", right, count);
    }

    static async Task InFront(Target t, int seconds, CancellationToken ct)
    {
        for (int i = 0; i < seconds * 4; i++)
        {
            var front = Native.GetForegroundWindow();
            if (t.Process == "" || Native.ProcessName(Native.Pid(front)).Equals(t.Process, StringComparison.OrdinalIgnoreCase)) return;
            var w = Ui.WindowsFor(t).FirstOrDefault();
            if (w != 0 && Native.BringToFront(w)) return;
            await Task.Delay(250, ct);
        }
        throw new NotFound($"the {t.Process} window");
    }

    static readonly HashSet<string> ChatApps = new(StringComparer.OrdinalIgnoreCase) { "ms-teams", "WhatsApp", "WhatsApp.Root", "slack", "Telegram", "Discord" };

    public static async Task TypeInto(Target? t, string text, bool replace, Follow follow, int turn, int wait, CancellationToken ct)
    {
        FlaUI.Core.AutomationElements.AutomationElement? el = null; nint win = 0;
        bool box = false;
        if (t is { ByPosition: false } && t.Type is nameof(ControlType.Edit) or nameof(ControlType.ComboBox) or nameof(ControlType.Spinner) or nameof(ControlType.DataItem))
        {
            (el, win) = await Ui.Find(t!, follow, turn, wait, ct);
            if (el != null && Ui.IsPassword(el)) throw new InvalidOperationException("This is a password box. Please type it yourself, then choose \"I did it\".");
            box = t!.Type != nameof(ControlType.DataItem);
            if (el != null) { Ui.ClickOn(el, win); await Task.Delay(120, ct); }
        }
        else if (t != null) await InFront(t, wait, ct);
        bool soft = t != null && ChatApps.Contains(t.Process);
        for (int attempt = 0; ; attempt++)
        {
            if (box && replace) { Native.Press("Ctrl+A"); await Task.Delay(40, ct); if (text == "") Native.Press("Delete"); }
            Native.TypeText(text, soft, ct);
            if (!box || !replace || el == null) return;
            await Task.Delay(150, ct);
            var now = Ui.Value(el);
            if (now == null || Plain(now).Contains(Plain(text))) return;
            if (attempt > 0) throw new InvalidOperationException($"I typed \"{text}\" but the box shows \"{now}\".");
            Ui.ClickOn(el, win); await Task.Delay(200, ct);
        }
    }

    static string Plain(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static async Task WaitFor(string text, int seconds, CancellationToken ct)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(700, ct))
        {
            var root = Ui.FromHandle(Native.GetForegroundWindow());
            if (root != null && Ui.Scan(root).Any(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || i.Value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)) return;
        }
        throw new NotFound($"\"{text}\" on the screen after {seconds} seconds");
    }
}
