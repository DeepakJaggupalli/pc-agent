using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Plays the part of a real user on GitHub's test computer: shows jobs, then checks they are repeated correctly.</summary>
public static class SelfTest
{
    sealed class FakeAsk : IAsk
    {
        public Func<string, string, string[], int> Pick = (_, _, _) => 0;
        public readonly List<string> Said = [];
        public Task<int> Choose(string title, string text, params string[] options)
        {
            var where = title.StartsWith("I'm stuck") && Said.Count < 20 ? Where() : "";
            lock (Said) { Said.Add($"ASKED {title}: {text.Replace('\n', ' ')} [{string.Join("/", options)}]"); if (where != "") Said.Add("   " + where); }
            return Task.FromResult(Pick(title, text, options));
        }
        public Task<string?> Text(string title, string text) { lock (Said) Said.Add($"ASKED {title}: {text}"); return Task.FromResult<string?>("typed answer"); }
        public void Tell(string title, string text) { lock (Said) Said.Add($"TOLD {title}: {text}"); }
    }

    static readonly FakeAsk Ask = new();
    static readonly List<Process> Started = [];
    static string _out = "", _group = ""; static int _failed; static int _no;

    /// <summary>What has the keyboard and what lies under the pointer, to see later why a job got stuck.</summary>
    static string Where()
    {
        static string Say(nint h) { Native.GetWindowRect(h, out var r); return $"\"{Native.Title(h)}\" {Native.Class(h)} of {Native.Pid(h)} at {r.Left},{r.Top} to {r.Right},{r.Bottom}"; }
        Native.GetCursorPos(out var p); var f = Ui.Focused(); var bar = App.TheBar.Window;
        return $"in front: {Say(Native.GetForegroundWindow())}; keyboard: {(f == null ? "unknown" : $"{Ui.TypeOf(f)} \"{Ui.NameOf(f)}\"")}; pointer {p.X},{p.Y} (set to {Native.LastSet.x},{Native.LastSet.y}) over {Say(Native.GetAncestor(Native.WindowFromPoint(p), 2))}; strip: "
            + bar.Dispatcher.Invoke(() => $"{bar.Left},{bar.Top} {bar.ActualWidth}x{bar.ActualHeight} {(bar.IsVisible ? "shown" : "hidden")}");
    }

    static void Line(string s) => File.AppendAllText(Path.Combine(_out, "results.txt"), s + "\n");
    static void Is(bool ok, string what) { if (!ok) throw new Exception(what); }
    static void Same(string want, string got) { if (want != got) throw new Exception($"wanted: {want}\n      got:    {got}"); }

    static async Task Test(string group, string name, Func<Task> body)
    {
        if (_group != "" && _group != group) return;
        lock (Ask.Said) Ask.Said.Clear();
        Ask.Pick = (_, _, _) => 0;
        var t = Stopwatch.StartNew();
        try { await Task.Run(body).WaitAsync(TimeSpan.FromSeconds(150)); Line($"PASS  {name}  ({t.Elapsed.TotalSeconds:0.0}s)"); }
        catch (Exception e)
        {
            _failed++;
            Line($"FAIL  {name}: {e.Message}\n      {(e.StackTrace ?? "").Split('\n').FirstOrDefault(l => l.Contains("SelfTest") || l.Contains("PcAgent"))?.Trim()}");
            lock (Ask.Said) foreach (var s in Ask.Said.GroupBy(s => s)) Line("      " + s.Key + (s.Count() > 1 ? $"  ({s.Count()} times)" : ""));
            Shot($"fail-{_failed}.png", 0);
            foreach (var w in Native.Windows().Where(w => Started.Any(p => !p.HasExited && p.Id == Native.Pid(w))))
                if (Ui.FromHandle(w) is { } root) foreach (var i in Ui.Scan(root).Take(45)) Line($"      | {i.Type} id={i.Id} \"{i.Name}\"{(i.Offscreen ? " hidden" : "")}");
            Engine.Stop(); await Task.Delay(500);
        }
        foreach (var p in Started) try { p.Kill(true); p.Dispose(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        Started.Clear();
        await Task.Delay(400);
    }

    static void Shot(string file, nint h)
    {
        var r = new Rectangle(0, 0, Native.GetSystemMetrics(0), Native.GetSystemMetrics(1));
        if (h != 0) { Native.GetWindowRect(h, out var q); r = Rectangle.Intersect(r, Rectangle.FromLTRB(q.Left, q.Top, q.Right, q.Bottom)); }
        using var b = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, System.Drawing.Point.Empty, r.Size);
        b.Save(Path.Combine(_out, file), ImageFormat.Png);
    }

    static async Task<string> Open(string mode, string title)
    {
        var log = Path.Combine(_out, $"log-{++_no}-{mode}.txt");
        File.WriteAllText(log, "");
        Started.Add(Process.Start(Environment.ProcessPath!, ["--testwindow", mode, log]));
        await Window(title);
        return log;
    }

    static async Task<nint> Window(string title)
    {
        for (int i = 0; i < 80; i++) { var h = Native.Windows().FirstOrDefault(w => Native.Title(w).Contains(title)); if (h != 0) { await Task.Delay(900); Native.BringToFront(h); return h; } await Task.Delay(250); }
        throw new Exception($"the window {title} did not open");
    }

    // ---- the pretend user ----

    static async Task UserClick(string window, string name, ControlType type, int nth = 0)
    {
        for (int i = 0; i < 25; i++)
        {
            // Some boxes with suggestions call themselves a combo box.
            ControlType[] types = type == ControlType.Edit ? [ControlType.Edit, ControlType.ComboBox] : [type];
            var hits = Native.Windows().Where(w => window != "" ? Native.Title(w).Contains(window) : Native.ProcessName(Native.Pid(w)) == "chrome")
                .Select(w => (w, all: Ui.Scan(Ui.FromHandle(w)!, types).Where(x => x.Name == name).ToList())).FirstOrDefault(x => x.all.Count > nth);
            if (hits.w != 0)
            {
                var (x, y) = Ui.Centre(hits.all[nth].El);
                // A person closes a list of suggestions that hangs over the next box, also when it opens while the pointer is on its way.
                for (int look = 0; look < 3; look++)
                {
                    var top = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
                    bool list = top != hits.w && Native.Pid(top) == Native.Pid(hits.w);
                    if (list) { Native.Press("Esc"); await Task.Delay(400); }
                    else if (look > 0) break;
                    Native.MoveTo(x, y); await Task.Delay(900);
                }
                Native.Click(x, y); await Task.Delay(450);
                return;
            }
            await Task.Delay(300);
        }
        throw new Exception($"the pretend user could not see {type} \"{name}\"");
    }
    static async Task UserTypes(string s) { Native.TypeText(s, false, default); await Task.Delay(250); }

    /// <summary>What was shown on the screen during the lesson.</summary>
    static readonly System.Collections.Concurrent.ConcurrentBag<string> Shown = [];

    static async Task<List<Step>> Lesson(Func<Task> job)
    {
        using var r = new Recorder(); Shown.Clear(); r.Learned += (_, s) => Shown.Add(s);
        await Task.Delay(300);
        await job();
        await Task.Delay(300);
        var steps = r.Finish();
        Line("      learned: " + string.Join(" > ", steps.Select(s => s.Describe())));
        return steps;
    }

    static string Read(string log) => string.Join(",", File.ReadAllLines(log).Where(l => l != ""));

    /// <summary>Runs one group of tests, or all of them, so GitHub can run the groups at the same time.</summary>
    public static async Task<int> Run(string folder, string group = "")
    {
        _group = group;
        _out = Path.GetFullPath(folder); Directory.CreateDirectory(_out);
        Store.Dir = Path.Combine(_out, "data"); Store.Load();
        Hub.Setup(Ask);
        App.TheBar = new Bar();
        Store.S.StepDelayMs = 120;
        Line($"screen {Native.GetSystemMetrics(0)}x{Native.GetSystemMetrics(1)}");

        await Test("basics", "simple instructions are understood", () => { Words(); return Task.CompletedTask; });
        await Test("basics", "lists from Excel are read", () => { Tables(); return Task.CompletedTask; });

        await Test("learn", "show a form once, then do the rest of the list", async () =>
        {
            var log = await Open("form", "Order form");
            var steps = await Lesson(async () =>
            {
                await UserClick("Order form", "Full name", ControlType.Edit); await UserTypes("Asha Rao");
                await UserClick("Order form", "Amount", ControlType.Edit); await UserTypes("1500");
                await UserClick("Order form", "Save entry", ControlType.Button);
            });
            var r = Learner.Build("Orders", steps);
            Same("Full name,Amount", string.Join(",", r.Columns));
            Same("Type,Type,Click", string.Join(",", r.Steps.Select(s => s.Kind)));
            Learner.AddRows(r, "Bala Iyer\t20\nChitra, D\t30.50\n\u0930\u0935\u093f\t40");
            await Hub.RunRoutine(r, r.Done);
            Same("Asha Rao|1500,Bala Iyer|20,Chitra, D|30.50,\u0930\u0935\u093f|40", Read(log));
            Is(Ask.Said.Any(s => s.Contains("Please check the first one")), "it should ask to check the first one");
            Is(r.Done == 4, "all four should be marked done");
        });

        foreach (var tab in new[] { false, true }) await Test("learn", "a program that tells late where the cursor is" + (tab ? ", with Tab" : ""), async () =>
        {
            // Such as Chrome on a slow PC: for a moment it still names the box before.
            FlaUI.Core.AutomationElements.AutomationElement? told = null, real = null; long moved = 0; var one = new object();
            Recorder.Focus = () =>
            {
                lock (one)
                {
                    if (Ui.Focused() is not { } f) return told;
                    if (real == null || Ui.KeyOf(f) != Ui.KeyOf(real)) { real = f; moved = Environment.TickCount64; }
                    if (Environment.TickCount64 - moved > 600) told = real;
                    return told;
                }
            };
            try
            {
                await Open("form", "Order form");
                var steps = await Lesson(async () =>
                {
                    async Task Next(string box) { if (tab) { Native.Press("Tab"); await Task.Delay(150); } else await UserClick("Order form", box, ControlType.Edit); }
                    await UserClick("Order form", "Full name", ControlType.Edit); await UserTypes("Asha Rao");
                    await Next("Amount"); await UserTypes("1500"); if (tab) await Task.Delay(700);
                    await Next("PIN"); await UserTypes("hunter77");
                    await UserClick("Order form", "Save entry", ControlType.Button);
                });
                Same("Asha Rao in Full name, 1500 in Amount, " + (tab ? "" : "PIN, ") + "AskMe, Save entry", string.Join(", ", steps.Where(s => s.Kind != StepKind.Key).Select(s => s.Kind == StepKind.Type ? $"{s.Text} in {s.Target?.Name}" : s.Kind == StepKind.Click ? s.Target!.Name : s.Kind.ToString())));
                Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved");
            }
            finally { Recorder.Focus = Ui.Focused; }
        });

        await Test("learn", "the box before was a password, and the program never tells that the cursor has moved", async () =>
        {
            await Open("form", "Order form"); var h = await Window("Order form");
            var pin = Ui.Scan(Ui.FromHandle(h)!, ControlType.Edit).First(b => b.Name == "PIN").El; Recorder.Focus = () => pin;
            try
            {
                var steps = await Lesson(async () =>
                {
                    await UserClick("Order form", "Full name", ControlType.Edit); await UserTypes("Asha Rao");
                    await UserClick("Order form", "PIN", ControlType.Edit); await UserTypes("hunter77");
                    await UserClick("Order form", "Save entry", ControlType.Button);
                });
                Same("Type,Click,AskMe,Click", string.Join(",", steps.Select(s => s.Kind))); Same("Asha Rao in Full name", $"{steps[0].Text} in {steps[0].Target?.Name}");
                Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved");
            }
            finally { Recorder.Focus = Ui.Focused; }
        });

        await Test("learn", "the cursor starts in the password box, and the program tells it after the typing", async () =>
        {
            await Open("form", "Order form"); var h = await Window("Order form"); long typed = long.MaxValue;
            var all = Ui.Scan(Ui.FromHandle(h)!, ControlType.Edit); var name = all.First(b => b.Name == "Full name").El; var pin = all.First(b => b.Name == "PIN").El;
            Recorder.Focus = () => Environment.TickCount64 - typed > 500 ? pin : name;
            try
            {
                var steps = await Lesson(async () =>
                {
                    pin.Focus(); await Task.Delay(300);
                    Native.TypeText("hunter77", false, default); typed = Environment.TickCount64;
                    await Task.Delay(50); Native.Press("Enter");
                });
                Same("AskMe,Key", string.Join(",", steps.Select(s => s.Kind)));
                Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved"); Is(!Shown.Any(s => s.Contains("hunter77")), "the password was shown");
            }
            finally { Recorder.Focus = Ui.Focused; }
        });

        await Test("learn", "a box that changes what was typed, and then a password", async () =>
        {
            await Open("form", "Order form"); var h = await Window("Order form");
            var amount = Ui.Scan(Ui.FromHandle(h)!, ControlType.Edit).First(b => b.Name == "Amount").El;
            var steps = await Lesson(async () =>
            {
                await UserClick("Order form", "Amount", ControlType.Edit); Native.TypeText("1500", false, default); await Task.Delay(100);
                amount.Patterns.Value.Pattern.SetValue("1,500.00"); Native.Press("Tab"); await UserTypes("hunter77");
                await UserClick("Order form", "Save entry", ControlType.Button);
            });
            Same("Type,Key,AskMe,Click", string.Join(",", steps.Select(s => s.Kind))); Same("1500 in Amount", $"{steps[0].Text} in {steps[0].Target?.Name}");
            Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved");
        });

        await Test("learn", "messages that pop up over the buttons", async () =>
        {
            var log = await Open("form", "Order form"); var h = await Window("Order form");
            var steps = await Lesson(async () =>
            {
                await UserClick("Order form", "Full name", ControlType.Edit); await UserTypes("Asha Rao");
                await UserClick("Order form", "Amount", ControlType.Edit); await UserTypes("1500");
                await UserClick("Order form", "Save entry", ControlType.Button);
            });
            var r = Learner.Build("Orders", steps); Learner.AddRows(r, "Bala Iyer\t20\nDev Nair\t30\nEsha Jain\t40\nFarah Khan\t50");
            var (x, y) = Ui.Centre(Ui.Scan(Ui.FromHandle(h)!, ControlType.Button).First(b => b.Name == "Save entry").El);
            var opened = Path.Combine(_out, $"log-{++_no}-message.txt"); File.WriteAllText(opened, "");
            using var over = new CancellationTokenSource(); int count = 0;
            async Task Chat()
            {
                while (!over.IsCancellationRequested)
                {
                    Started.Add(Process.Start(Environment.ProcessPath!, ["--testwindow", $"message {x - 180} {y - 55}", opened])); count++;
                    try { await Task.Delay(6000, over.Token); } catch (OperationCanceledException) { }
                }
            }
            var chat = Chat(); for (int i = 0; i < 60 && !Native.Windows().Any(w => Native.Title(w) == "New message"); i++) await Task.Delay(100);
            await Task.Delay(300); Shot("message.png", 0);
            await Hub.RunRoutine(r, r.Done); over.Cancel(); await chat;
            Line($"      {count} messages popped up");
            Same("Asha Rao|1500,Bala Iyer|20,Dev Nair|30,Esha Jain|40,Farah Khan|50", Read(log));
            Same("", Read(opened));
            Is(!Ask.Said.Any(s => s.Contains("I'm stuck")), "it should wait for the message to go instead of asking");
        });

        await Test("learn", "show a list once, then approve all the others", async () =>
        {
            var log = await Open("list", "Task list");
            var steps = await Lesson(() => UserClick("Task list", "Approve", ControlType.Button));
            var r = Learner.Build("Approvals", steps); r.UntilNoMore = true;
            Is(r.Steps[0].Follow == Follow.Next, "the click should move to the next row");
            await Hub.RunRoutine(r, r.Done);
            Same("Invoice 1,Invoice 2,Invoice 3,Invoice 4,Invoice 5,Invoice 6", Read(log));
            Is(Ask.Said.Any(s => s.Contains("5 done") && s.Contains("no more items")), "it should say 5 done and no more items");
        });

        await Test("learn", "show twice when finished rows disappear", async () =>
        {
            var log = await Open("vanish", "Task list");
            var one = await Lesson(() => UserClick("Task list", "Approve", ControlType.Button));
            var two = await Lesson(() => UserClick("Task list", "Approve", ControlType.Button));
            var r = Learner.Build("Vanishing", one); Line("      " + Learner.Merge(r, two)); r.UntilNoMore = true;
            Is(r.Steps[0].Follow == Follow.SamePlace, $"should use the same place, not {r.Steps[0].Follow}");
            await Hub.RunRoutine(r, r.Done);
            Same("Invoice 1,Invoice 2,Invoice 3,Invoice 4,Invoice 5,Invoice 6", Read(log));
        });

        await Test("learn", "show once when finished rows disappear late", async () =>
        {
            var log = await Open("slow", "Task list");
            var r = Learner.Build("Slow", await Lesson(() => UserClick("Task list", "Approve", ControlType.Button))); r.UntilNoMore = true;
            await Hub.RunRoutine(r, r.Done);
            Same("Invoice 1,Invoice 2,Invoice 3,Invoice 4,Invoice 5,Invoice 6", Read(log));
        });

        await Test("learn", "showing twice finds what changes and what stays", async () =>
        {
            var log = await Open("form", "Order form");
            async Task Job(string name) { await UserClick("Order form", "Full name", ControlType.Edit); await UserTypes(name); await UserClick("Order form", "Amount", ControlType.Edit); await UserTypes("99"); await UserClick("Order form", "Save entry", ControlType.Button); }
            var one = await Lesson(() => Job("First")); var two = await Lesson(() => Job("Second"));
            var r = Learner.Build("Same amount", one); Line("      " + Learner.Merge(r, two));
            Same("Full name", string.Join(",", r.Columns));
            Learner.AddRows(r, "Third"); await Hub.RunRoutine(r, r.Done);
            Same("First|99,Second|99,Third|99", Read(log));
        });

        await Test("basics", "passwords are never saved", async () =>
        {
            await Open("form", "Order form");
            var steps = await Lesson(async () => { await UserClick("Order form", "PIN", ControlType.Edit); await UserTypes("hunter77"); await UserClick("Order form", "Save entry", ControlType.Button); });
            Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved");
            Is(steps.Any(s => s.Kind == StepKind.AskMe), "it should ask the user to type the password");
        });

        await Test("basics", "a missing button stops and asks", async () =>
        {
            var log = await Open("form", "Order form");
            Store.S.FindTimeoutSec = 2;
            Ask.Pick = (t, _, o) => t.StartsWith("I'm stuck") ? Array.IndexOf(o, "Skip this item") : 0;
            var r = new Routine { Name = "Missing", Times = 2, Steps = [new Step { Kind = StepKind.Click, Target = new Target { Process = "PcAgent", WindowTitle = "Order form", Type = "Button", Name = "Not there" } }] };
            await Hub.RunRoutine(r, 0);
            Store.S.FindTimeoutSec = 12;
            Is(Ask.Said.Count(s => s.Contains("I'm stuck")) == 2, "it should ask twice"); Same("", Read(log));
        });

        await Test("basics", "stop works in the middle", async () =>
        {
            var log = await Open("form", "Order form");
            var r = new Routine { Name = "Long", Times = 200, CheckFirst = false, Steps = [new Step { Kind = StepKind.Click, Target = new Target { Process = "PcAgent", WindowTitle = "Order form", Type = "Button", Name = "Save entry" } }] };
            var run = Hub.RunRoutine(r, 0);
            await Task.Delay(4000); Engine.Stop();
            var t = Stopwatch.StartNew(); await run; Is(t.ElapsedMilliseconds < 3000, "stopping took too long");
            var n = File.ReadAllLines(log).Length; await Task.Delay(1200); Is(n > 1 && n < 200 && File.ReadAllLines(log).Length == n, $"it went on after stop ({n})");
        });

        await Test("teams", "Teams stand-in: send, notice the reply", async () =>
        {
            TeamsBot.ProcessName = "PcAgent";
            var log = await Open("teams", "Microsoft Teams");
            Reply? got = null; void Got(Reply x) => got = x;
            Hub.Watcher.Got += Got;
            Store.Data.Contacts.Clear();
            await Engine.Run("test", async ct => { Same("Asha Rao", await Hub.Teams.Send("Asha", "Hello, can we meet at 5?", true, ct)); ReplyWatcher.Watch("Asha Rao"); });
            Same("SENT Asha Rao: Hello, can we meet at 5?", string.Join("~", File.ReadAllLines(log)));
            Is(Ask.Said.Any(s => s.Contains("Send this on Teams?")), "it should ask before sending");
            for (int i = 0; i < 20 && got == null; i++) { await Task.Delay(500); Hub.Watcher.FromTeams(); }
            Hub.Watcher.Got -= Got;
            Is(got is { From: "Asha Rao", Text: "Sure, see you at 5" }, $"the reply was not noticed ({got})");
        });

        await Test("teams", "Teams stand-in: same names, search, drafts, and saying no", async () =>
        {
            var log = await Open("teams", "Microsoft Teams");
            Store.Data.Contacts.Clear();
            async Task Try(string who, string msg) => await Engine.Run("test", ct => Hub.Teams.Send(who, msg, true, ct));
            Ask.Pick = (t, _, o) => t == "Which person?" ? Array.IndexOf(o, "Ravi Shah") : 0;
            Reply? got = null; void Got(Reply x) => got = x;
            Hub.Watcher.Got += Got; ReplyWatcher.Watch("Ravi Shah"); Hub.Watcher.FromTeams();
            await Try("Ravi", "one");
            await Try("Meera Iyer", "two");
            for (int i = 0; i < 12 && got == null; i++) { await Task.Delay(400); Hub.Watcher.FromTeams(); }
            Hub.Watcher.Got -= Got;
            Is(got is { From: "Ravi Shah", Text: "" }, $"the unread mark in the list was not noticed ({got})");
            await Try("Zubin Nobody", "three");
            Ask.Pick = (t, _, _) => t == "Send this on Teams?" ? 1 : 0;
            await Try("Asha Rao", "four");
            Ask.Pick = (t, _, _) => t == "There is an unsent draft" ? 1 : 0;
            await Try("Ravi Kumar", "five");
            Same("SENT Ravi Shah: one~SENT Meera Iyer: two", string.Join("~", File.ReadAllLines(log)));
        });
        await Test("teams", "Teams stand-in: a pop-up while the Teams window is closed", async () =>
        {
            await Task.Delay(1000); Store.Data.Contacts.Clear(); ReplyWatcher.Watch("Asha Rao");
            await Open("popup", "Microsoft Teams");
            Reply? got = null; void Got(Reply x) => got = x;
            Hub.Watcher.Got += Got; Hub.Watcher.FromTeams(); Hub.Watcher.Got -= Got;
            Is(got is { From: "Asha Rao", Text: "Are you free now?" }, $"the pop-up was not read ({got})");
            Is(TeamsBot.Window() == 0, "a pop-up must not be taken for the Teams window");
        });
        TeamsBot.ProcessName = "ms-teams";

        await Test("ai", "AI instructions: uses the tools, asks before Delete, keeps to the rules", Ai);
        await Test("ai", "reaches the real AI service", async () =>
        {
            // With a made-up key it gets no further than the door, so this costs nothing and does nothing.
            Store.ApiKey = "sk-ant-made-up";
            try { await Hub.Instruct("Fill in the form for Zed with 77 and tidy up"); } finally { Store.ApiKey = null; }
            Is(Ask.Said.Any(s => s.Contains("The AI key was not accepted")), "it should say that the key is wrong");
        });
        await Test("chrome", "Chrome: show a web form once, then do the rest", () => Chrome(false));
        await Test("chrome", "Chrome: show twice with a drop-down that changes", () => Chrome(true));

        await Test("chrome", "a page behind another window can still be read", async () =>
        {
            var exe = Launcher.ChromePath(); if (exe == null) return;
            var page = Path.Combine(_out, "tick.html"); File.WriteAllText(page, "<!doctype html><title>Ticking page</title><p id=t>tick 0</p><script>let n=0;setInterval(()=>t.textContent=\u0027tick \u0027+(++n),500)</script>");
            Started.Add(Process.Start(exe, [$"--user-data-dir={Path.Combine(Path.GetTempPath(), "pcagent-tick-" + Guid.NewGuid().ToString("N"))}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--window-position=100,60", "--window-size=700,500", new Uri(page).AbsoluteUri]));
            var h = await Window("Ticking page"); await Task.Delay(2500);
            int Tick() => Ui.Scan(Ui.FromHandle(h)!, ControlType.Text).Select(i => Regex.Match(i.Name, @"^tick (\d+)$")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(-1).Max();
            async Task<int> Moves(bool nudge = false)
            {
                async Task Nudge() { if (nudge && Ui.Scan(Ui.FromHandle(h)!, ControlType.Text).FirstOrDefault(i => i.Name.StartsWith("tick")) is { } t) { Ui.Nudge(t.El); await Task.Delay(500); } }
                await Nudge(); var a = Tick(); await Task.Delay(3500); await Nudge(); return Tick() - a;
            }
            var open = await Moves();
            Launcher.Open("notepad"); var n = await Window("Notepad"); Native.PutAt(n, 0, 0, 1600, 860, true); await Task.Delay(3000);
            var covered = await Moves(); var coveredNudged = await Moves(true);
            Native.ShowWindow(h, 6); await Task.Delay(1500); var small = await Moves(); var smallNudged = await Moves(true);
            foreach (var p in Process.GetProcessesByName(Native.ProcessName(Native.Pid(n)))) p.Kill();
            Line($"NOTE  Chrome page changes seen in 4 seconds: open {open}, covered {covered} (with a nudge {coveredNudged}), minimised {small} (with a nudge {smallNudged})");
            Is(open > 0 && coveredNudged > 0, "a covered page should be readable after a nudge");
        });

        await Test("web", "a page that empties its boxes late: they are filled in again", async () =>
        {
            using var site = new TestSite();
            await Browse("ajax", "Quick entry");
            var r = Learner.Build("Quick", await Lesson(async () =>
            {
                await UserClick("Quick entry", "Full name", ControlType.Edit); await UserTypes("Asha");
                await UserClick("Quick entry", "Amount", ControlType.Edit); await UserTypes("10");
                await UserClick("Quick entry", "Add entry", ControlType.Button);
            }));
            Learner.AddRows(r, "Bala\t20\nChitra\t30\nDev\t40");
            await Hub.RunRoutine(r, r.Done); await Task.Delay(500);
            Same("Asha/10 ; Bala/20 ; Chitra/30 ; Dev/40", site.Saved);
        });

        await Test("web", "a password typed in Chrome is never saved", async () =>
        {
            using var site = new TestSite(slow: 300);
            await Browse("logon", "Customer portal");
            foreach (var tab in new[] { true, false })
            {
                var steps = await Lesson(async () =>
                {
                    await UserClick("Customer portal", "User name", ControlType.Edit); await UserTypes("asha");
                    if (tab) { Native.Press("Tab"); await Task.Delay(60); } else await UserClick("Customer portal", "Password", ControlType.Edit);
                    await UserTypes("hunter77");
                    await UserClick("Customer portal", "Log on", ControlType.Button);
                });
                Is(!Store.ToJson(steps).Contains("hunter77"), "the password was saved");
                Is(steps.Any(s => s.Kind == StepKind.AskMe), "it should ask the user to type the password");
                Is(steps.Any(s => s.Kind == StepKind.Type && s.Text == "asha" && s.Target!.Name == "User name"), "the user name should be learned");
                await Task.Delay(1500);
            }
            Same("asha/hunter77 ; asha/hunter77", site.Saved);
        });

        await Test("web", "a slow website with suggestions: nothing typed is lost", async () =>
        {
            using var site = new TestSite();
            await Browse("customers", "Customers");
            var r = Learner.Build("Customers", await Lesson(async () =>
            {
                await UserClick("Customers", "Full name", ControlType.Edit); await UserTypes("Asha");
                await UserClick("Customers", "City", ControlType.ComboBox); await PickOption("Delhi");
                await UserClick("Customers", "Amount", ControlType.Edit); await UserTypes("10");
                await UserClick("Customers", "Add customer", ControlType.Button);
            }));
            Same("Full name,City,Amount", string.Join(",", r.Columns));
            Learner.AddRows(r, "Bala\tDelhi\t20\nChitra\tChennai\t30\nDev\tPune\t40");
            await Hub.RunRoutine(r, r.Done); await Task.Delay(500);
            Same("Asha/Delhi/10 ; Bala/Delhi/20 ; Chitra/Chennai/30 ; Dev/Pune/40", site.Saved);
        });

        await Test("web", "dates in a web form", async () =>
        {
            using var site = new TestSite(slow: 300);
            var h = await Browse("dates", "Leave requests");
            var first = Ui.Scan(Ui.FromHandle(h)!, ControlType.Spinner).FirstOrDefault()?.Name ?? throw new Exception("no date box");
            var r = Learner.Build("Leave", await Lesson(async () =>
            {
                await UserClick("Leave requests", first, ControlType.Spinner); await UserTypes("12252026");
                await UserClick("Leave requests", "Reason", ControlType.Edit); await UserTypes("Christmas");
                await UserClick("Leave requests", "Save", ControlType.Button);
            }));
            Line("      columns: " + string.Join(", ", r.Columns));
            Learner.AddRows(r, "01152027\tPongal\n03222027\tHoli");
            await Hub.RunRoutine(r, r.Done); await Task.Delay(500);
            Same("2026-12-25/Christmas ; 2027-01-15/Pongal ; 2027-03-22/Holi", site.Saved);
        });

        foreach (var (page, what) in new[] { ("orders", "finished rows leave slowly"), ("ask", "each one asks to confirm"), ("stay", "finished rows stay"), ("cards", "boxes on a page instead of a table") })
            await Test("lists", $"a slow web list shown once: {what}", async () =>
            {
                using var site = new TestSite(5);
                var title = page == "cards" ? "Requests to approve" : "Orders to approve";
                await Browse(page, title);
                var r = Learner.Build("Approve", await Lesson(async () =>
                {
                    await UserClick(title, "Approve", ControlType.Button);
                    if (page == "ask") await UserClick("", "OK", ControlType.Button);
                }));
                r.UntilNoMore = true;
                await Hub.RunRoutine(r, r.Done); await Task.Delay(500);
                Same("Order 1 ; Order 2 ; Order 3 ; Order 4 ; Order 5", site.Saved);
            });

        await Test("lists", "two browser windows come back in their places", async () =>
        {
            using var site = new TestSite();
            var exe = Launcher.ChromePath() ?? throw new Exception("Chrome is not installed here");
            var first = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data");
            Directory.CreateDirectory(first); File.WriteAllText(Path.Combine(first, "First Run"), "");
            Process.Start(exe, ["--new-window", TestSite.Home + "one"]).Dispose(); var a = await Window("Page one"); Native.PutAt(a, 40, 30, 640, 480, false);
            Process.Start(exe, ["--new-window", TestSite.Home + "two"]).Dispose(); var b = await Window("Page two"); Native.PutAt(b, 720, 120, 660, 500, false);
            await Task.Delay(1500);
            var items = Workspace.Capture().Where(i => i.Process == "chrome").ToList();
            foreach (var i in items) Line($"      saved {i.Name} = {i.Open}");
            foreach (var w in new[] { a, b }) Ui.FromHandle(w)!.Patterns.Window.Pattern.Close();
            await Task.Delay(2500);
            var t = Stopwatch.StartNew();
            await Engine.Run("test", ct => Workspace.Restore(items, ct));
            string Where(string title) { var w = Native.Windows().FirstOrDefault(x => Native.Title(x).Contains(title)); var p = Native.Place(w); return w == 0 ? "missing" : $"{p.x},{p.y},{p.w},{p.h}"; }
            Line($"      took {t.Elapsed.TotalSeconds:0.0}s");
            Same("40,30,640,480 and 720,120,660,500", $"{Where("Page one")} and {Where("Page two")}");
            foreach (var w in Native.Windows().Where(x => Native.Title(x).Contains("Page "))) Ui.FromHandle(w)!.Patterns.Window.Pattern.Close();
        });

        await Test("ai", "open an app, remember its place, open it again", async () =>
        {
            Launcher.Open("notepad");
            var h = await Window("Notepad");
            Native.PutAt(h, 120, 90, 520, 380, false); await Task.Delay(500);
            var item = Workspace.Capture().FirstOrDefault(i => i.Name.Contains("Notepad")) ?? throw new Exception("Notepad was not remembered");
            foreach (var p in Process.GetProcessesByName(item.Process)) p.Kill();
            await Task.Delay(1200);
            await Engine.Run("test", ct => Workspace.Restore([item], ct));
            h = Native.Windows().First(w => Native.Title(w).Contains("Notepad"));
            var at = Native.Place(h); Same("120,90,520,380", $"{at.x},{at.y},{at.w},{at.h}");
            foreach (var p in Process.GetProcessesByName(item.Process)) p.Kill();
        });

        await Test("basics", "tidy a folder and undo it", () =>
        {
            var d = Path.Combine(_out, "tidy"); Directory.CreateDirectory(d);
            foreach (var f in new[] { "a.jpg", "b.pdf", "c.zip", "keep.xyz" }) { File.WriteAllText(Path.Combine(d, f), "x"); File.SetLastWriteTime(Path.Combine(d, f), DateTime.Now.AddDays(-1)); }
            Is(Extras.Tidy(Extras.Plan(d)) == 3, "three files should move"); Is(File.Exists(Path.Combine(d, "Pictures", "a.jpg")) && File.Exists(Path.Combine(d, "keep.xyz")), "wrong places");
            Is(Extras.Undo() == 3 && File.Exists(Path.Combine(d, "a.jpg")), "undo failed");
            Directory.Delete(d, true);
            return Task.CompletedTask;
        });

        await Test("phone", "Google's phone tools can be fetched", async () =>
        {
            var d = Path.Combine(_out, "tools"); Directory.CreateDirectory(d);
            using var p = Process.Start(new ProcessStartInfo(await PhoneSetup.GetTools(d, default), "version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var said = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync();
            Is(said.Contains("Android Debug Bridge"), "the tools said: " + said);
            await PhoneSetup.Remove(d); Is(!Directory.Exists(d), "the tools were not removed afterwards");
        });

        await Test("phone", "puts the phone app on a phone and keeps its other services on", async () =>
        {
            // A stand-in phone that already has another accessibility service.
            var d = Path.Combine(_out, "phone"); Directory.CreateDirectory(d); var log = Path.Combine(d, "said.txt"); File.WriteAllText(log, "");
            File.WriteAllText(Path.Combine(d, "adb.cmd"), """
                @echo off
                >>"%~dp0said.txt" echo %*
                if "%1"=="devices" (echo List of devices attached& echo ZY22TEST	device& exit /b 0)
                if "%3"=="install" (echo Performing Streamed Install& echo Success& exit /b 0)
                echo %* | findstr /c:"getprop" >nul && (echo 36& exit /b 0)
                echo %* | findstr /c:"settings get secure" >nul || exit /b 0
                findstr /c:"allow_listener" "%~dp0said.txt" >nul && (echo app.phoneagent/app.phoneagent.AgentService& exit /b 0)
                echo com.other/.Reader
                """);
            PhoneSetup.TestAdb = Path.Combine(d, "adb.cmd");
            var steps = new List<string>(); string said;
            try { said = await PhoneSetup.Run(steps.Add, default); } finally { PhoneSetup.TestAdb = null; }
            var all = File.ReadAllText(log);
            Is(said.StartsWith("Done. Phone Agent is open on the phone. You can"), said + "\n" + all);
            Is(all.Contains("-s ZY22TEST install -r"), "not installed: " + all); Is(all.Contains("'com.other/.Reader:app.phoneagent/app.phoneagent.AgentService'"), "the other service was switched off: " + all);
            Is(all.Contains("pm grant app.phoneagent android.permission.POST_NOTIFICATIONS") && all.Contains("cmd notification allow_listener app.phoneagent/app.phoneagent.Listener") && all.Contains("am start -n app.phoneagent/.MainActivity"), "something was not switched on: " + all);
            Is(!Directory.Exists(Path.Combine(Store.Dir, "phone-setup")), "the tools were left behind");
        });

        if (_group == "excel") await Excel();

        if (_group is "" or "pages")
        {
        foreach (var (ok, text) in await Task.Run(Doctor.Run)) Line($"NOTE  {(ok ? "ok " : "-- ")} {text}");

        try { await Pictures(); Line("PASS  pictures of every page"); } catch (Exception e) { _failed++; Line("FAIL  pictures: " + e); }
        }
        Line(_failed == 0 ? "ALL PASSED" : $"{_failed} FAILED");
        return _failed;
    }

    /// <summary>Opens a page of the slow test website in its own Chrome window.</summary>
    static async Task<nint> Browse(string page, string title)
    {
        var exe = Launcher.ChromePath() ?? throw new Exception("Chrome is not installed here");
        var profile = Path.Combine(Path.GetTempPath(), "pcagent-web-" + Guid.NewGuid().ToString("N"));
        Started.Add(Process.Start(exe, [$"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--window-position=20,0", "--window-size=960,760", TestSite.Home + page]));
        var h = await Window(title);
        // The first look wakes the browser up; its page can be read a little later.
        for (int i = 0; i < 40 && Ui.Scan(Ui.FromHandle(h)!, ControlType.Document).All(d => d.Id != "RootWebArea"); i++) await Task.Delay(250);
        await Task.Delay(1200);
        return h;
    }

    static void Words()
    {
        bool App(string a) => new[] { "chrome", "teams", "notepad" }.Contains(a.ToLowerInvariant());
        string P(string s, bool noAi = false) => Commands.Parse(s, App, ["Daily report"], noAi) is { } l ? string.Join(";", l.Select(c => $"{c.What}:{c.A}{(c.B == "" ? "" : "|" + c.B)}")) : "ai";
        Same("App:chrome", P("open chrome")); Same("App:chrome;App:teams", P("Open chrome and teams")); Same("ai", P("open chrome, check demo courses"));
        Same("Message:Ravi|I will be late", P("message Ravi: I will be late")); Same("Message:Ravi Kumar|call me", P("Tell Ravi Kumar on teams that call me")); Same("ai", P("tell me that joke"));
        Same("Message:Ravi|hello", P("message Ravi: hello and then tell me when he replies")); Same("Message:Ravi|tell me when you reply", P("message Ravi: tell me when you reply"));
        Same("Message:Ravi|one, two", P("message Ravi: one, two")); Same("App:teams;Message:Ravi|one, two", P("open teams, message Ravi: one, two")); Same("Message:Ravi|hi;App:chrome", P("message Ravi: hi, open chrome"));
        const string mine = "go to start, open teams, message Ravi: can we meet at 5, be live and check they replied or not, if they reply, notify me, read out option and reply back, open chrome, check demo courses";
        Same("ai", P(mine)); Same("App:teams;Message:Ravi|can we meet at 5;App:chrome;Site:https://www.google.com/search?q=demo%20courses", P(mine, true));
        Same("App:chrome;Site:https://www.google.com/search?q=demo%20courses", P("open chrome and check demo courses", true)); Same("ai", P("check they replied or not", true)); Same("ai", P("fill in the form", true)); Same("Site:github.com", P("go to github.com")); Same("Routine:Daily report", P("run daily report"));
        Same("Site:https://www.google.com/search?q=python%20courses", P("search for python courses")); Same("Watch:Ravi", P("watch for replies from Ravi")); Same("Things:", P("open my things"));
        Same("App:teams;Message:Asha|hi", P("open teams then message Asha: hi")); Same("Read:Asha Rao", P("read messages from Asha Rao"));
        Is(TeamsBot.Fits("Ravi Kumar", "ravi") && TeamsBot.Fits("Ravi Kumar (External)", "kumar ravi") && !TeamsBot.Fits("Ravi Kumar", "rav shah"), "name matching"); Same("Ravi Kumar", TeamsBot.ChatIn("Chat | Ravi Kumar | Microsoft Teams"));
        Same("B12", Ui.NextCell("B9", 3)); Same("\"A\" 3", Ui.NextCell("\"A\" 2", 1));
    }

    static void Tables()
    {
        string T(string s, int n) => string.Join(";", Learner.Table(s, n).Select(r => string.Join("|", r)));
        Same("a|b;c|d", T("a\tb\r\nc\td\r\n", 2)); Same("Rao, Asha;Iyer, Bala", T("Rao, Asha\nIyer, Bala", 1)); Same("x,1|y \"q\"", T("\"x,1\",\"y \"\"q\"\"\"", 2));
        var r = new Routine { Columns = ["Name", "City"], Example = new() { ["Name"] = "A", ["City"] = "Pune" } };
        Is(Learner.AddRows(r, "City\tName\nDelhi\tB") == 1 && r.Rows[0]["Name"] == "B" && r.Rows[0]["City"] == "Delhi", "headings should set the order");
    }

    static async Task Chrome(bool dropdown)
    {
        var exe = Launcher.ChromePath(); if (exe == null) { Line("NOTE  Chrome is not installed here"); return; }
        var page = Path.Combine(_out, "form.html");
        File.WriteAllText(page, """
            <!doctype html><meta charset=utf-8><title>Customer form</title><body style="font:16px sans-serif;padding:70px 24px">
            <p><label>Full name <input id=n></label> <label>City <select id=c><option>Pune<option>Delhi<option>Chennai</select></label> <label>Amount <input id=a></label>
            <button onclick="o.textContent+=n.value+'/'+c.value+'/'+a.value+' ; ';n.value='';a.value='';c.value='Pune'">Add customer</button></p><p id=o></p>
            """);
        var profile = Path.Combine(Path.GetTempPath(), "pcagent-chrome-" + Guid.NewGuid().ToString("N"));
        Started.Add(Process.Start(exe, [$"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--window-position=20,0", "--window-size=960,640", new Uri(page).AbsoluteUri]));
        var h = await Window("Customer form"); await Task.Delay(2500);
        async Task Job(string name, string city, string amount)
        {
            await UserClick("Customer form", "Full name", ControlType.Edit); await UserTypes(name);
            if (dropdown) { await UserClick("Customer form", "City", ControlType.ComboBox); await PickOption(city); }
            await UserClick("Customer form", "Amount", ControlType.Edit); await UserTypes(amount);
            await UserClick("Customer form", "Add customer", ControlType.Button);
        }
        var r = Learner.Build("Customers", await Lesson(() => Job("Asha", "Delhi", "10")));
        if (dropdown) { Line("      " + Learner.Merge(r, await Lesson(() => Job("Bala", "Chennai", "20")))); Same("Full name,City,Amount", string.Join(",", r.Columns)); Learner.AddRows(r, "Chitra\tDelhi\t30\nDev\tChennai\t40"); }
        else Learner.AddRows(r, "Bala\t20\nChitra\t30");
        Line("      columns: " + string.Join(", ", r.Columns));
        await Hub.RunRoutine(r, r.Done);
        await Task.Delay(500);
        var text = string.Join(" ", Ui.Scan(Ui.FromHandle(h)!, ControlType.Text).Select(i => i.Name));
        var want = dropdown ? "Asha/Delhi/10 ; Bala/Chennai/20 ; Chitra/Delhi/30 ; Dev/Chennai/40" : "Asha/Pune/10 ; Bala/Pune/20 ; Chitra/Pune/30";
        Is(text.Contains(want), $"the page shows: {Regex.Match(text, "Asha/.*").Value}");
    }

    /// <summary>Real Excel, in a new workbook that is thrown away afterwards. GitHub's computers have no Excel, so this group only runs when it is asked for.</summary>
    static async Task Excel()
    {
        dynamic x = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application") ?? throw new Exception("Excel is not installed here"))!;
        x.DisplayAlerts = false; dynamic book = x.Workbooks.Add(); dynamic sheet = book.Worksheets[1];
        try
        {
            const string title = "PC Agent test sheet"; nint h = (nint)(int)x.Hwnd; x.ActiveWindow.Caption = title;
            void Put(string first, params string[][] rows) { for (int i = 0; i < rows.Length; i++) for (int k = 0; k < rows[i].Length; k++) sheet.Range[first].Offset[i, k].Value2 = rows[i][k]; }
            string Has(string first, int rows, int columns) => string.Join(",", Enumerable.Range(0, rows).Select(i => string.Join("|", Enumerable.Range(0, columns).Select(k => (string)(Convert.ToString(sheet.Range[first].Offset[i, k].Value2) ?? "")))));
            // Someone may come back to the computer in the middle of this. Nothing may land in another window then.
            async Task Keys(nint window, string text, params string[] keys)
            {
                Is(Native.GetForegroundWindow() == window, "another window came to the front"); if (text != "") await UserTypes(text);
                foreach (var k in keys) { Is(Native.GetForegroundWindow() == window, "another window came to the front"); Native.Press(k); await Task.Delay(350); }
            }
            Put("A1", ["Name", "City"]); Put("D1", ["Order", "Status"], ["501", "Open"], ["502", "Open"], ["503", "Open"], ["504", "Open"], ["505", "Open"]); Put("G1", ["Customer", "Amount"], ["Asha", "10"], ["Bala", "20"], ["Chitra", "30"], ["Dev", "40"]);
            void Print(Routine r) { foreach (var s in r.Steps) Line($"      | {s.Kind} \"{s.Text}\" {s.Follow}, {s.Target?.Type} id={s.Target?.AutomationId} \"{s.Target?.Name}\" {s.Target?.ClassName} replace={s.Replace}"); }
            x.Visible = true; Native.BringToFront(h); await Task.Delay(2500);
            foreach (var i in Ui.Scan(Ui.FromHandle(h)!, ControlType.DataItem).Take(8)) Line($"      | {i.Type} id={i.Id} \"{i.Name}\" {i.Class} {i.Area}");

            await Test("excel", "types into the next rows of Excel", async () =>
            {
                Native.BringToFront(h);
                var r = Learner.Build("Excel rows", await Lesson(async () => { await UserClick(title, "A2", ControlType.DataItem); await Keys(h, "Asha Rao", "Tab"); await Keys(h, "Hyderabad", "Enter"); }));
                Print(r); Line("      columns: " + string.Join(", ", r.Columns)); Learner.AddRows(r, "Ravi Kumar\tPune\nMeena Iyer\tChennai");
                await Hub.RunRoutine(r, r.Done);
                Same("Asha Rao|Hyderabad,Ravi Kumar|Pune,Meena Iyer|Chennai", Has("A2", 3, 2));
            });
            await Test("excel", "replaces what the cells hold", async () =>
            {
                Native.BringToFront(h);
                Task<List<Step>> Show(string cell) => Lesson(async () => { await UserClick(title, cell, ControlType.DataItem); await Keys(h, "Done", "Enter"); });
                var r = Learner.Build("Excel status", await Show("E2")); Line("      " + Learner.Merge(r, await Show("E3"))); Print(r); r.Times = 5; r.Columns.Clear();
                await Hub.RunRoutine(r, r.Done);
                Same("501|Done,502|Done,503|Done,504|Done,505|Done,|", Has("D2", 6, 2));
            });
            await Test("excel", "goes on when only the keyboard was used", async () =>
            {
                Native.BringToFront(h); sheet.Range["J2"].Select(); await Task.Delay(400);
                var r = Learner.Build("Excel keys", await Lesson(async () => { await Keys(h, "one", "Tab"); await Keys(h, "1", "Enter"); }));
                Print(r); Learner.AddRows(r, "two\t2\nthree\t3");
                await Hub.RunRoutine(r, r.Done);
                Same("one|1,two|2,three|3", Has("J2", 3, 2));
            });
            await Test("excel", "copies from Excel into another program", async () =>
            {
                var log = await Open("form", "Order form"); var form = await Window("Order form");
                var r = Learner.Build("From Excel", await Lesson(async () =>
                {
                    Native.BringToFront(h); await UserClick(title, "G2", ControlType.DataItem); await Keys(h, "", "Ctrl+C"); Native.BringToFront(form); await UserClick("Order form", "Full name", ControlType.Edit); await Keys(form, "", "Ctrl+V");
                    Native.BringToFront(h); await UserClick(title, "H2", ControlType.DataItem); await Keys(h, "", "Ctrl+C"); Native.BringToFront(form); await UserClick("Order form", "Amount", ControlType.Edit); await Keys(form, "", "Ctrl+V");
                    await UserClick("Order form", "Save entry", ControlType.Button);
                }));
                r.Times = 4; await Hub.RunRoutine(r, r.Done);
                Same("Asha|10,Bala|20,Chitra|30,Dev|40", Read(log));
            });
            await Test("excel", "goes on in rows that are not on the screen", async () =>
            {
                Native.BringToFront(h);
                var r = Learner.Build("Excel far", await Lesson(async () => { await UserClick(title, "B2", ControlType.DataItem); await Keys(h, "first", "Enter"); }));
                Learner.AddRows(r, string.Join("\n", Enumerable.Range(3, 78).Select(n => "row " + n))); r.Done = 76;
                await Hub.RunRoutine(r, r.Done);
                Same("row 78,row 79,row 80", Has("B78", 3, 1)); Same("", Has("B77", 1, 1));
            });
        }
        finally { try { book.Close(false); } finally { x.Quit(); System.Runtime.InteropServices.Marshal.FinalReleaseComObject(x); } }
    }

    static async Task PickOption(string name)
    {
        for (int i = 0; i < 20; i++)
        {
            foreach (var w in Native.Windows().Where(w => Native.ProcessName(Native.Pid(w)) == "chrome"))
                if (Ui.FromHandle(w) is { } root && Ui.Scan(root, ControlType.ListItem).FirstOrDefault(x => x.Name == name && !x.Offscreen) is { } hit)
                { var (x, y) = Ui.Centre(hit.El); Native.MoveTo(x, y); await Task.Delay(900); Native.Click(x, y); await Task.Delay(450); return; }
            await Task.Delay(250);
        }
        foreach (var w in Native.Windows().Where(w => Native.ProcessName(Native.Pid(w)) == "chrome")) Line($"      window {Native.Class(w)} \"{Native.Title(w)}\"");
        throw new Exception($"the pretend user could not see the option {name}");
    }

    /// <summary>A stand-in for the AI service: it answers with fixed steps and records what the app sent.</summary>
    static async Task Ai()
    {
        var log = await Open("form", "Order form");
        using var web = new HttpListener(); web.Prefixes.Add("http://localhost:18734/"); web.Start();
        var sent = new List<JsonElement>(); var headers = new List<string>();
        static IEnumerable<string> Strings(JsonElement e) => e.ValueKind switch { JsonValueKind.String => [e.GetString()!], JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings), JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value)), _ => [] };
        int Number(string what) { foreach (var b in Enumerable.Reverse(sent)) foreach (var s in Strings(b.GetProperty("messages")[b.GetProperty("messages").GetArrayLength() - 1])) { var m = Regex.Match(s, @"\[(\d+)\] " + Regex.Escape(what)); if (m.Success) return int.Parse(m.Groups[1].Value); } return -1; }
        object Use(string name, object input) => new { type = "tool_use", id = "toolu_" + sent.Count, name, input };
        object Turn(int n) => n switch
        {
            1 => Use("look", new { window = "Order form" }),
            2 => Use("type", new { item = Number("Edit \"Full name\""), text = "Zed" }),
            3 => Use("type", new { item = Number("Edit \"Amount\""), text = "77" }),
            4 => Use("click", new { item = Number("Button \"Save entry\"") }),
            5 => Use("click", new { item = Number("Button \"Delete all\"") }),
            6 => Use("type", new { item = Number("Edit \"PIN\""), text = "1234" }),
            7 => Use("open", new { what = "powershell" }),
            8 => Use("see", new { }),
            _ => new { type = "text", text = "Saved Zed with 77. I did not delete anything." }
        };
        var serve = Task.Run(async () =>
        {
            while (web.IsListening)
            {
                HttpListenerContext c; try { c = await web.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                sent.Add(JsonDocument.Parse(await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync()).RootElement);
                headers.Add(c.Request.Headers["anthropic-beta"] ?? "");
                var last = sent.Count > 8;
                var body = JsonSerializer.SerializeToUtf8Bytes(new { id = "msg_" + sent.Count, type = "message", role = "assistant", model = "claude-opus-5-6", content = new[] { new { type = "thinking", thinking = "", signature = "sig" + sent.Count }, Turn(sent.Count) }, stop_reason = last ? "end_turn" : "tool_use", stop_sequence = (string?)null, usage = new { input_tokens = 1, output_tokens = 1 } });
                c.Response.ContentType = "application/json"; await c.Response.OutputStream.WriteAsync(body); c.Response.Close();
            }
        });
        AiAgent.TestServer = "http://localhost:18734";
        Ask.Pick = (_, text, _) => text.Contains("Delete all") || text.Contains("powershell") ? 1 : 0;
        string answer;
        try { answer = await Hub.Instruct("Fill in the form for Zed with 77 and tidy up"); }
        finally { AiAgent.TestServer = null; web.Stop(); }
        await serve;
        Same("Zed|77", Read(log));
        Same("Saved Zed with 77. I did not delete anything.", answer);
        Is(Ask.Said.Count(s => s.Contains("Is this OK?")) == 2, "it should ask for Delete and PowerShell");
        Is(!Native.Windows().Any(w => Native.ProcessName(Native.Pid(w)) is "powershell" or "WindowsTerminal" && Native.Title(w).Contains("PowerShell")), "PowerShell was opened");
        var final = sent[^1]; var all = final.GetRawText();
        Is(all.Contains("password box"), "typing into the PIN box should be refused");
        Is(all.Contains("\"sig1\"") && all.Contains("\"sig8\""), "earlier thinking must be sent back unchanged");
        Is(all.Contains("image/jpeg"), "the picture should be sent");
        for (int i = 1; i < sent.Count; i++)
        {
            var a = sent[i - 1].GetProperty("messages"); var b = sent[i].GetProperty("messages");
            for (int k = 0; k < a.GetArrayLength(); k++) Is(a[k].GetRawText() == b[k].GetRawText(), $"earlier message {k} changed between requests");
        }
        Same("default", final.GetProperty("fallbacks").GetString()!); Is(headers.All(x => x.Contains("server-side-fallback-2026-07-01")), "fallback header missing");
        Same("ephemeral", final.GetProperty("cache_control").GetProperty("type").GetString()!); Same("medium", final.GetProperty("output_config").GetProperty("effort").GetString()!);
        Is(Hub.LastSteps.Count >= 3, "the steps should be kept so they can become a routine");
    }

    static async Task Pictures()
    {
        Store.Data.Contacts.Clear(); Store.Data.Contacts.AddRange([new Contact { Name = "Asha Rao", Email = "asha@example.com" }, new Contact { Name = "Ravi Kumar", Trusted = true }]);
        Store.Data.Routines.Clear();
        var r = new Routine { Name = "Add customers", Columns = ["Full name", "City", "Amount"], Example = new() { ["Full name"] = "Asha Rao", ["City"] = "Pune", ["Amount"] = "1500" }, Done = 2 };
        r.Rows = [new(r.Example), new() { ["Full name"] = "Bala Iyer", ["City"] = "Delhi", ["Amount"] = "900" }, new() { ["Full name"] = "Chitra Das", ["City"] = "Chennai", ["Amount"] = "2100" }];
        Target F(string type, string name) => new() { Process = "chrome", Type = type, Name = name };
        r.Steps = [new Step { Kind = StepKind.Type, Text = "{Full name}", Target = F("Edit", "Full name") }, new Step { Kind = StepKind.Click, Target = F("ListItem", "{City}") }, new Step { Kind = StepKind.Type, Text = "{Amount}", Target = F("Edit", "Amount") }, new Step { Kind = StepKind.Click, Target = F("Button", "Add customer"), AskFirst = false }];
        Store.Data.Routines.Add(r); Store.Data.Routines.Add(new Routine { Name = "Approve invoices", UntilNoMore = true });
        Store.Data.Startup.AddRange([new StartupItem { Name = "Microsoft Teams", Open = "ms-teams:" }, new StartupItem { Name = "Demo courses", Open = "https://example.com/courses", Maximised = true }]);
        Store.Data.Schedule.Add(new ScheduleItem { Routine = "Approve invoices" });
        var w = new MainWindow { Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, Width = Math.Min(1240, SystemParameters.WorkArea.Width), Height = Math.Min(780, SystemParameters.WorkArea.Height) };
        w.Show(); w.Activate();
        var h = new WindowInteropHelper(w).Handle;
        foreach (var p in new[] { "PageDo", "PageTeach", "PageTeams", "PagePhone", "PageStart", "PageSchedule", "PageHistory", "PageSettings" }) { w.Show(p); await Task.Delay(900); Shot($"page-{p[4..].ToLowerInvariant()}.png", h); }
        w.Show("PageTeach"); w.Tabs.SelectedIndex = 1; await Task.Delay(700); Shot("page-teach-steps.png", h);
        w.Tabs.SelectedIndex = 2; await Task.Delay(500); Shot("page-teach-repeat.png", h);
        w.Show("PageSettings"); w.PageSettings.ScrollToEnd(); await Task.Delay(500); Shot("page-settings-end.png", h);
        Is(w.VersionInfo.Text.StartsWith("PC Agent 1."), "the version is missing: " + w.VersionInfo.Text);
        w.Hide();
        Store.Data.Routines.Clear();
        var first = new MainWindow { Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, Width = w.Width, Height = w.Height }; first.Show(); first.Activate(); first.Show("PageTeach"); await Task.Delay(900);
        Shot("page-teach-empty.png", new WindowInteropHelper(first).Handle); first.Hide();
        var q = Dialogs.Question("Send this on Teams?", "To: Asha Rao\n\nHello, can we meet at 5?", null, ["Send", "Don't send"], _ => { }); q.Show(); await Task.Delay(700); Shot("ask.png", new WindowInteropHelper(q).Handle); q.Close();
        var m = Dialogs.MessageCard(new Reply("Asha Rao", "Sure, see you at 5. Please bring the report.", "Microsoft Teams", true)); m.Left = 60; m.Top = 60; m.Show(); await Task.Delay(700); Shot("reply.png", new WindowInteropHelper(m).Handle); m.Close();
    }
}
