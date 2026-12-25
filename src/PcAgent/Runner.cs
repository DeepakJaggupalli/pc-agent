using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Does the steps of a routine, for one item or hundreds.</summary>
public class Runner(IAsk ask, TeamsBot teams, Func<string, CancellationToken, Task<string>> ai)
{
    public record Result(int Done, List<string> Skipped, bool NoMore);
    enum Outcome { Ok, Skip, NoMore }

    /// <summary>A page that loads late, or a form that empties itself after saving, can wipe what was just typed.</summary>
    sealed class PageCleared() : Exception("The page keeps clearing what I fill in.");
    /// <summary>A box or drop-down filled in for this item, to look at once more before a button is pressed.</summary>
    sealed record Filled(Step Step, Target Target, Place? Place, AutomationElement El, string Text, string Before);

    /// <summary>What is remembered during one run.</summary>
    sealed class Memory
    {
        readonly Dictionary<string, Place> _places = [];
        public readonly List<Filled> Boxes = [];
        /// <summary>The drop-down opened by the last step.</summary>
        public Filled? Opened;
        /// <summary>The button pressed by the last step.</summary>
        public string Pressed = "";
        /// <summary>The last step was a single click.</summary>
        public bool Clicked;
        /// <summary>What was filled in for the item before this one.</summary>
        public Dictionary<string, string>? Last;
        /// <summary>Whether the page empties this box after an item is done.</summary>
        public readonly Dictionary<Step, bool> Empties = [];
        /// <summary>Boxes that showed something else than what was typed, and boxes where that is simply how the page writes it.</summary>
        public readonly Dictionary<Step, string> Odd = [];
        public readonly HashSet<Step> OwnWay = [];

        /// <summary>Steps that use the same row of the same list share one place.</summary>
        public Place Of(Target t)
        {
            var id = t.RowType != "" ? $"{t.Process}|{t.RowType}|{t.ListType}|{t.ListId}|{t.ListName}|{t.ListIndex}|{t.RowIndex}" : $"{t.Process}|{t.Type}|{t.AutomationId}|{t.Name}|{t.Index}";
            if (!_places.TryGetValue(id, out var p)) _places[id] = p = t.Place ?? Place.Shown(t);
            t.Place = p;
            return p;
        }
        public string? RowName(int turn) => _places.Values.FirstOrDefault(p => p.Turn == turn && p.Key != "" && p.Text != "")?.Text.Split('\n')[0];
    }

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
        var skipped = new List<string>(); var mem = new Memory();
        int done = 0;
        for (int i = from; i < total; i++)
        {
            var vars = Vars(r, i);
            mem.Last = i > 0 ? Vars(r, i - 1) : null;
            Engine.Status(total >= 10000 ? $"{r.Name}: item {i + 1}" : $"{r.Name}: {i + 1} of {total}");
            var o = await One(r, i, vars, i > from || r.UntilNoMore, depth, mem, ct);
            if (o == Outcome.NoMore) return new(done, skipped, true);
            var label = r.Columns.Count > 0 ? vars[r.Columns[0]] : mem.RowName(i) ?? $"item {i + 1}";
            if (o == Outcome.Skip) { skipped.Add(label); Store.Log($"{r.Name}: skipped {label}"); }
            else { done++; Store.Log($"{r.Name}: done {label}"); }
            if (depth == 0) { r.Done = i + 1; Store.Save(); }
            if (checkFirst && i == from && i + 1 < total &&
                !await ask.Confirm("Please check the first one", $"I finished \"{label}\". Does it look right?", "Yes, do the rest", "Stop")) return new(done, skipped, false);
        }
        return new(done, skipped, false);
    }

    async Task<Outcome> One(Routine r, int turn, Dictionary<string, string> vars, bool mayEnd, int depth, Memory mem, CancellationToken ct)
    {
        bool followed = false;
        var steps = r.Steps.Where(s => s.On).ToList();
        int page = 0, again = 0; // the first step of the page being filled in, and how often it had to be filled in again
        mem.Boxes.Clear(); mem.Opened = null;
        for (int k = 0; k < steps.Count; k++)
        {
            var s = steps[k]; bool cleared = false;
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
                    await Do(s, turn, vars, depth, mem, ct);
                    if (s.Follow != Follow.Same) followed = true;
                    break;
                }
                catch (PageCleared) when (again < 2) { again++; cleared = true; break; }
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
            if (cleared)
            {
                Store.Log($"{r.Name}, item {turn + 1}: the page was cleared while I was filling it in, so I fill it in again");
                Engine.Status("The page was cleared, so I fill it in again");
                mem.Boxes.Clear(); mem.Opened = null; k = page - 1;
                await Task.Delay(600, ct);
                continue;
            }
            if (Submits(s)) { page = k + 1; mem.Boxes.Clear(); }
            await Task.Delay(Math.Max(0, Store.S.StepDelayMs + s.WaitMs), ct);
        }
        return Outcome.Ok;
    }

    static CancellationToken StopNow() { Engine.Stop(); return new CancellationToken(true); }

    static bool IsClick(Step s) => s.Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick;
    /// <summary>Presses a button or link, or Enter: after this the page may change.</summary>
    static bool Submits(Step s) => IsClick(s) && s.Target?.Type is nameof(ControlType.Button) or nameof(ControlType.Hyperlink) or nameof(ControlType.SplitButton) or nameof(ControlType.Image)
        || s.Kind == StepKind.Key && Regex.IsMatch(s.Text, @"(^|\+)\s*enter\s*$", RegexOptions.IgnoreCase);

    /// <summary>Stops a half-empty form from being sent.</summary>
    static void StillFilled(Memory mem, int turn)
    {
        foreach (var f in mem.Boxes)
        {
            var now = Ui.Value(f.El) ?? (Ui.Now(f.Target, f.Step.Follow, turn, f.Place) is { } el ? Ui.Value(el) : null);
            if (now == null || Shows(f.Target, now, f.Text)) continue;
            if (Plain(now) == "" || now == f.Before) throw new PageCleared();
            // Something else is in the box. Fill it in once more; if the page then shows the same again, that is its own way of writing it.
            if (mem.OwnWay.Contains(f.Step)) continue;
            if (mem.Odd.TryGetValue(f.Step, out var was) && was == now) { mem.OwnWay.Add(f.Step); continue; }
            mem.Odd[f.Step] = now;
            throw new PageCleared();
        }
    }

    async Task Do(Step s, int turn, Dictionary<string, string> vars, int depth, Memory mem, CancellationToken ct)
    {
        var text = Learner.Fill(s.Text, vars);
        var place = s.Target == null || s.Follow == Follow.Same ? null : mem.Of(s.Target);
        var t = s.Target?.Copy();
        if (t != null) t.Name = Learner.Fill(t.Name, vars);
        Engine.Status(Learner.Fill(s.Describe(), vars));
        int wait = Math.Max(1, Store.S.FindTimeoutSec);
        // A question such as "Are you sure?" ignores clicks for its first half second, so that nobody confirms it by accident.
        var button = Submits(s) ? t == null || s.Kind == StepKind.Key ? "key" : $"{t.Type}|{t.AutomationId}|{t.Name}" : "";
        bool rest = button != "" && mem.Pressed != "" && mem.Pressed != button;
        mem.Pressed = button;
        bool clicked = mem.Clicked; mem.Clicked = false;
        await Ui.Loaded(ct);
        switch (s.Kind)
        {
            case StepKind.OpenApp: Launcher.Open(text); await Task.Delay(800, ct); break;
            case StepKind.OpenUrl: Launcher.OpenUrl(text); await Task.Delay(800, ct); break;
            case StepKind.Click or StepKind.DoubleClick or StepKind.RightClick:
                if (t == null) throw new InvalidOperationException("This step does not say what to click.");
                await ClickStep(t, s, turn, wait, rest, place, mem, ct);
                mem.Clicked = s.Kind == StepKind.Click;
                break;
            case StepKind.Type:
                if (await TypeInto(t, s, text, turn, wait, place, clicked, mem, ct) is { } filled && s.Holds) mem.Boxes.Add(filled);
                break;
            case StepKind.Key:
                if (t != null) await InFront(t, wait, ct);
                if (rest) await Task.Delay(600, ct);
                if (Submits(s)) StillFilled(mem, turn);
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

    static Task ClickStep(Target t, Step s, int turn, int wait, bool rest, Place? place, Memory mem, CancellationToken ct) => Ui.WhenFree(() => ClickOnce(t, s, turn, wait, rest, place, mem, ct), ct);

    static async Task ClickOnce(Target t, Step s, int turn, int wait, bool rest, Place? place, Memory mem, CancellationToken ct)
    {
        var (el, win) = await Ui.Find(t, s.Follow, turn, wait, ct, place);
        // Two quick clicks on one spot count as a double click, which opens a row instead of choosing it.
        if (el != null && t.Type is nameof(ControlType.ListItem) or nameof(ControlType.DataItem) or nameof(ControlType.TreeItem) && Native.SoonAgain(Ui.Centre(el!)) is > 0 and var ms)
        {
            await Task.Delay(ms, ct);
            (el, win) = await Ui.Find(t, s.Follow, turn, wait, ct, place);
        }
        if (rest) await Task.Delay(600, ct);
        bool right = s.Kind == StepKind.RightClick; int count = s.Kind == StepKind.DoubleClick ? 2 : 1;
        if (el == null)
        {
            Native.BringToFront(win);
            Native.GetWindowRect(win, out var r);
            Ui.ClickAt(win, r.Left + (int)(t.RelX * (r.Right - r.Left)), r.Top + (int)(t.RelY * (r.Bottom - r.Top)), "that spot", right, count);
            return;
        }
        var opened = t.Type == nameof(ControlType.ComboBox) ? new Filled(s, t, place, el, "", Ui.Value(el) ?? "") : null;
        Ui.ClickOn(el, win, right, count, Submits(s) ? () => StillFilled(mem, turn) : null);
        if (mem.Opened != null && t.Type is nameof(ControlType.ListItem) or nameof(ControlType.MenuItem)) mem.Boxes.Add(mem.Opened with { Text = t.Name });
        mem.Opened = opened;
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

    /// <summary>A date box shows the day, month and year separately, so each part has only some of what was typed.</summary>
    static bool Shows(Target t, string now, string typed) => Plain(now).Contains(Plain(typed)) || t.Type == nameof(ControlType.Spinner) && Plain(now) != "" && Plain(typed).Contains(Plain(now));

    /// <summary>A page that is still saving the last item may empty its boxes a moment later. Wait for that, or it would wipe the new text too.</summary>
    static async Task<bool> Emptied(Step s, Target t, AutomationElement el, Memory mem, CancellationToken ct)
    {
        var old = mem.Last == null ? "" : Learner.Fill(s.Text, mem.Last);
        bool known = mem.Empties.TryGetValue(s, out var empties);
        if (old == "" || known && !empties) return false;
        bool Holds() => Ui.Value(el) is { Length: > 0 } v && Shows(t, v, old);
        if (!Holds()) { mem.Empties[s] = true; return false; }
        for (var until = Environment.TickCount64 + (known ? 8000 : 2500); Environment.TickCount64 < until;)
        {
            await Task.Delay(100, ct);
            if (!Holds()) { mem.Empties[s] = true; return true; }
        }
        mem.Empties.TryAdd(s, false);
        return false;
    }

    static async Task<Filled?> TypeInto(Target? t, Step s, string text, int turn, int wait, Place? place, bool clicked, Memory mem, CancellationToken ct)
    {
        AutomationElement? el = null; nint win = 0;
        bool box = false; string before = "";
        if (t is { ByPosition: false } && t.Type is nameof(ControlType.Edit) or nameof(ControlType.ComboBox) or nameof(ControlType.Spinner) or nameof(ControlType.DataItem))
        {
            (el, win) = await Ui.Find(t!, s.Follow, turn, wait, ct, place);
            if (el != null && Ui.IsPassword(el)) throw new InvalidOperationException("This is a password box. Please type it yourself, then choose \"I did it\".");
            box = t!.Type != nameof(ControlType.DataItem);
            if (box && el != null && await Emptied(s, t, el, mem, ct)) { await Ui.Loaded(ct); (el, win) = await Ui.Find(t, s.Follow, turn, wait, ct, place); }
            if (el != null && box) { before = Ui.Value(el) ?? ""; await Ui.ClickInto(el, win, ct); }
            // A cell that was just clicked stays as it is: a second click would open it, and Excel would add to the old text instead of replacing it.
            else if (el != null && !(clicked && Native.GetForegroundWindow() == win && Native.LastSet == Ui.Centre(el))) { await Ui.WhenFree(() => { Ui.ClickOn(el, win); return Task.CompletedTask; }, ct); await Task.Delay(120, ct); }
        }
        else if (t != null) await InFront(t, wait, ct);
        bool soft = t != null && ChatApps.Contains(t.Process);
        for (int attempt = 0; ; attempt++)
        {
            if (box && s.Replace) { Native.Press("Ctrl+A"); await Task.Delay(40, ct); if (text == "") Native.Press("Delete"); }
            Native.TypeText(text, soft, ct);
            if (!box || el == null) return null;
            var filled = new Filled(s, t!, place, el, text, before);
            if (!s.Replace) return filled;
            await Task.Delay(150, ct);
            var now = Ui.Value(el);
            // Some boxes always show something else than what was typed. Then it was so when the job was shown, too.
            if (now == null || Shows(t!, now, text) || attempt > 0 && !s.Holds) return filled;
            if (attempt > 0) throw new InvalidOperationException($"I typed \"{text}\" but the box shows \"{now}\".");
            await Ui.ClickInto(el, win, ct); await Task.Delay(100, ct);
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
