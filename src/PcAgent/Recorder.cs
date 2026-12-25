using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Watches the user do a job once and turns it into steps.</summary>
public sealed class Recorder : IDisposable
{
    sealed record Hover(int X, int Y, Target Target, long At);
    sealed record Ev(char Kind, int X, int Y, string Text, Target? Target, long At, nint Window);

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder s, int n, uint flags, nint layout);
    [DllImport("user32.dll")] static extern nint GetKeyboardLayout(uint thread);
    static bool Down(int vk) => GetAsyncKeyState(vk) < 0;

    static readonly HashSet<string> ShellApps = new(StringComparer.OrdinalIgnoreCase) { "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "LockApp" };
    static readonly HashSet<string> ShellWindows = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland"];
    static readonly HashSet<string> InsideField = ["Left", "Right", "Home", "End", "Delete", "Ctrl+A", "Shift+Left", "Shift+Right", "Shift+Home", "Shift+End", "Ctrl+Left", "Ctrl+Right", "Ctrl+Backspace", "Ctrl+Z"];

    readonly BlockingCollection<Ev> _q = [];
    readonly InputHook _hook;
    readonly Thread _worker, _look;
    volatile bool _run = true; bool _ended;
    volatile Hover? _hover;
    (int x, int y) _down;
    long _lastClick; (int x, int y) _lastAt;

    // The field being typed into.
    bool _typing, _secret, _dirty, _copied; long _from, _till;
    AutomationElement? _field; Target? _fieldTarget; string? _held;
    /// <summary>The box that was clicked just before typing, the box used last, and the one used before the last click or Tab.</summary>
    Target? _clicked, _used, _before; long _moved;
    /// <summary>What the program named instead of the box that was clicked.</summary>
    AutomationElement? _other;
    /// <summary>What had the cursor lately, and whether that was for a password.</summary>
    readonly ConcurrentQueue<(long At, string Key, bool Pin)> _cursor = new();
    /// <summary>Typed text that no box shows, and when it was typed. It can still turn out to be a password.</summary>
    readonly List<(Step Step, long From, long Till)> _doubts = [];
    /// <summary>Where the cursor is. The self-test makes it slow.</summary>
    internal static Func<AutomationElement?> Focus = Ui.Focused;
    readonly StringBuilder _buf = new();

    public List<Step> Steps { get; } = [];
    public HashSet<string> Notes { get; } = [];
    public event Action<int, string>? Learned;

    public Recorder()
    {
        _ = Ui.Uia;
        _worker = new Thread(Work) { IsBackground = true, Name = "teach" };
        _look = new Thread(Look) { IsBackground = true, Name = "teach look" };
        _worker.Start(); _look.Start();
        _hook = new InputHook(OnMouse, OnKey);
    }

    static bool Ignore(nint h) => h == 0 || Native.Pid(h) == Environment.ProcessId || ShellWindows.Contains(Native.Class(h)) || ShellApps.Contains(Native.ProcessName(Native.Pid(h)));

    /// <summary>Names the thing under the pointer before it is clicked, because a click can make it disappear.</summary>
    void Look()
    {
        (int, int) last = default; long asked = 0;
        while (_run)
        {
            if (Environment.TickCount64 - asked > 200)
            {
                asked = Environment.TickCount64; var f = Focus();
                _cursor.Enqueue((asked, f == null ? "" : Ui.KeyOf(f), f != null && Ui.IsPassword(f)));
                while (_cursor.Count > 200) _cursor.TryDequeue(out _);
            }
            Native.GetCursorPos(out var p);
            var h = _hover;
            if ((p.X, p.Y) == last && (h == null || (h.X, h.Y) != (p.X, p.Y) || Environment.TickCount64 - h.At > 800))
            {
                var win = Native.GetAncestor(Native.WindowFromPoint(p), 2);
                if (!Ignore(win) && Ui.At(p.X, p.Y) is { } el && Ui.Try(() => Ui.Describe(el, p.X, p.Y, win), null) is { } t)
                    _hover = new Hover(p.X, p.Y, t, Environment.TickCount64);
            }
            last = (p.X, p.Y);
            Thread.Sleep(40);
        }
    }

    void OnMouse(InputHook.MouseEv e)
    {
        if (e.Msg is 0x201 or 0x204)
        {
            _down = (e.X, e.Y);
            var h = _hover; _hover = null;
            if (h != null && (Math.Abs(h.X - e.X) > 4 || Math.Abs(h.Y - e.Y) > 4 || Environment.TickCount64 - h.At > 2500)) h = null;
            _q.TryAdd(new Ev(e.Msg == 0x201 ? 'L' : 'R', e.X, e.Y, "", h?.Target, Environment.TickCount64, 0));
        }
        else if (e.Msg == 0x202 && (Math.Abs(e.X - _down.x) > 20 || Math.Abs(e.Y - _down.y) > 20)) _q.TryAdd(new Ev('D', e.X, e.Y, "", null, 0, 0));
    }

    void OnKey(InputHook.KeyEv e)
    {
        if (!e.Down || e.Vk is 0x10 or 0x11 or 0x12 or 0x14 or 0x90 or 0x91 or 0x5B or 0x5C or >= 0xA0 and <= 0xB7) return;
        var win = Native.GetForegroundWindow();
        if (Native.Pid(win) == Environment.ProcessId) return;
        void Add(char kind, string text) => _q.TryAdd(new Ev(kind, 0, 0, text, null, Environment.TickCount64, win));
        if (e.Vk == 0xE7) { Add('C', ((char)e.Scan).ToString()); return; }
        bool ctrl = Down(0x11), alt = Down(0x12), shift = Down(0x10), gr = ctrl && alt && Down(0xA5);
        if (Down(0x5B) || Down(0x5C) || alt && e.Vk == 0x09) return;
        bool named = e.Vk is 0x0D or 0x09 or 0x1B or >= 0x21 and <= 0x28 or 0x2D or 0x2E or >= 0x70 and <= 0x87;
        if ((ctrl || alt) && !gr || named)
        {
            var key = e.Vk == 0x08 ? "Backspace" : Native.KeyName(e.Vk);
            if (key == null) return;
            // While typing, Esc closes a list of suggestions. The app closes those by itself, so there is nothing to learn.
            bool list = key == "Esc" && Native.Windows().Any(h => h != win && Native.Pid(h) == Native.Pid(win) && Native.Title(h) == "" && Native.Class(h) == Native.Class(win));
            Add(list ? 'P' : 'K', (ctrl && !gr ? "Ctrl+" : "") + (alt && !gr ? "Alt+" : "") + (shift ? "Shift+" : "") + key);
            return;
        }
        if (e.Vk == 0x08) { Add('B', ""); return; }
        var state = new byte[256];
        if (shift) state[0x10] = 0x80;
        if (gr) { state[0x11] = 0x80; state[0x12] = 0x80; }
        if ((GetKeyState(0x14) & 1) != 0) state[0x14] = 1;
        var s = new StringBuilder(8);
        var n = ToUnicodeEx(e.Vk, e.Scan, state, s, 8, 4, GetKeyboardLayout(Native.GetWindowThreadProcessId(win, out _)));
        if (n > 0) Add('C', s.ToString(0, n));
    }

    void Work()
    {
        foreach (var e in _q.GetConsumingEnumerable())
            try { Handle(e); }
            catch (Exception x) when (x is InvalidOperationException or COMException or ArgumentException) { Store.Log("While learning: " + x.Message); }
        Flush(); Settle(true);
    }

    static bool SameChord(string a, string b) => a.Split('+').Select(k => k.Trim().ToLowerInvariant()).Order().SequenceEqual(b.Split('+').Select(k => k.Trim().ToLowerInvariant()).Order());

    void Handle(Ev e)
    {
        Settle();
        if (e.Window != 0 && Ignore(e.Window)) return;
        switch (e.Kind)
        {
            case 'L' or 'R': Clicked(e); break;
            case 'D': Notes.Add("Dragging with the mouse is not learned. Use clicks and keys for that part."); break;
            case 'C': StartField(e.At); _till = e.At; if (!_secret) _buf.Append(e.Text); break;
            case 'B':
                StartField(e.At);
                if (_buf.Length > 0) _buf.Length--; else _dirty = true;
                break;
            case 'P' when _typing: _dirty = true; break;
            case 'K' or 'P':
                var s = Store.S;
                if (SameChord(e.Text, s.StopKey) || SameChord(e.Text, s.OpenKey) || SameChord(e.Text, s.TalkKey)) return;
                if (e.Text is "Ctrl+V" or "Shift+Insert" && !_copied)
                {
                    // Pasted from somewhere outside the job: keep the text itself, so it can change on each repeat.
                    var clip = Ui.Try(() => Launcher.Sta(() => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : ""), "");
                    if (clip != "" && clip.Length <= 5000) { StartField(e.At); _till = e.At; if (!_secret) _buf.Append(clip.TrimEnd('\r', '\n')); return; }
                }
                if (_typing && InsideField.Contains(e.Text)) { _dirty = true; return; }
                Flush();
                if (e.Text is "Ctrl+C" or "Ctrl+X") _copied = true;
                if (e.Text is "Tab" or "Shift+Tab") { _before = _used; _moved = e.At; }
                Add(new Step { Kind = StepKind.Key, Text = e.Text, Target = Ui.WindowTarget(e.Window) });
                break;
        }
    }

    void Clicked(Ev e)
    {
        Flush();
        var win = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = e.X, Y = e.Y }), 2);
        if (e.Target == null && Ignore(win)) return;
        if (e.Kind == 'L' && e.At - _lastClick < 500 && Math.Abs(e.X - _lastAt.x) < 5 && Math.Abs(e.Y - _lastAt.y) < 5 && Steps.LastOrDefault() is { Kind: StepKind.Click or StepKind.DoubleClick } prev)
        {
            prev.Kind = StepKind.DoubleClick; _lastClick = e.At;
            Learned?.Invoke(Steps.Count, prev.Describe());
            return;
        }
        _lastClick = e.At; _lastAt = (e.X, e.Y);
        var t = e.Target ?? (Ui.At(e.X, e.Y) is { } el ? Ui.Describe(el, e.X, e.Y) : null);
        if (t == null || t.Type == nameof(ControlType.TitleBar)) return;
        if (IsBox(t)) { _before = _used; _used = t; _moved = e.At; }
        if (t.ByPosition) Notes.Add("One click was on a spot without a name. It will be repeated at the same place in the window.");
        Add(new Step
        {
            Kind = e.Kind == 'R' ? StepKind.RightClick : StepKind.Click, Target = t,
            AskFirst = System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"\b(pay|buy|purchase|transfer|delete|remove)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        });
    }

    void StartField(long at)
    {
        if (_typing) return;
        _typing = true; _from = _till = at; _dirty = false; _buf.Clear(); _other = null;
        var last = Steps.LastOrDefault();
        _clicked = last is { Kind: StepKind.Click or StepKind.DoubleClick, Target: { } c } && IsBox(c) ? c : null;
        bool moved = _clicked != null || last is { Kind: StepKind.Key, Text: "Tab" or "Shift+Tab" };
        var before = _cursor.LastOrDefault(x => x.At <= _moved).Key ?? "";
        for (string? seen = null; ;)
        {
            var f = Focus(); var key = f == null ? "" : Ui.KeyOf(f);
            if (key != seen) { seen = key; _field = f; _fieldTarget = f == null ? null : About(f); }
            var t = _fieldTarget;
            if (!moved || t != null && _clicked != null && SameControl(_clicked, t)) break;
            // Some programs tell late that the cursor has moved, such as Chrome on a slow PC. Then it still seems to be where it was before the click or the Tab key.
            if (t != null && key != before && (_before == null || !SameControl(_before, t)) && (_clicked == null || IsBox(t))) break;
            if (Environment.TickCount64 - at > 1500)
            {
                if (AtClick() is ({ } box, { } about)) { _other = _field; (_field, _fieldTarget) = (box, about); }
                break;
            }
            Thread.Sleep(50);
        }
        _secret = _field != null && Ui.IsPassword(_field);
        _held = _field == null || _secret ? null : Ui.Value(_field);
    }

    static Target? About(AutomationElement e)
    {
        var r = Ui.Rect(e);
        return Ui.Try(() => Ui.Describe(e, r.Left + r.Width / 2, r.Top + r.Height / 2, Native.GetForegroundWindow()), null);
    }

    /// <summary>The box that was clicked just before, if it is still in its place.</summary>
    (AutomationElement?, Target?) AtClick() => _clicked != null && Ui.At(_lastAt.x, _lastAt.y) is { } u && Ui.Try(() => Ui.Describe(u, _lastAt.x, _lastAt.y), null) is { } t && SameControl(_clicked, t) ? (u, t) : (null, null);

    static bool IsBox(Target t) => t.Type is nameof(ControlType.Edit) or nameof(ControlType.ComboBox) or nameof(ControlType.Spinner);

    void Flush()
    {
        if (!_typing) return;
        _typing = false;
        var field = _field; var t = _fieldTarget; var text = _buf.ToString();
        _field = null; _fieldTarget = null;
        if (_secret) { AskPassword(); return; }
        bool Has(AutomationElement? e) => e != null && Ui.Value(e) is { Length: < 5000 } v && v.Contains(text, StringComparison.OrdinalIgnoreCase);
        // Some boxes change what was typed, such as 1500 to 1,500.00.
        bool Changed() => field != null && t != null && IsBox(t) && Ui.Value(field) is { Length: > 0 } v && v != _held;
        bool doubt = false;
        // It is not there. Then it went into the other box, or it was a password.
        if (text != "" && !Has(field) && !Changed())
        {
            if (Has(_other) && About(_other!) is { } named) { field = _other; t = named; }
            else if (AtClick() is ({ } box, { } about) && Has(box)) { field = box; t = about; }
            else if (Pinned(_from, _till)) { AskPassword(); return; }
            else doubt = true;
        }
        bool isBox = t != null && IsBox(t);
        if (isBox) _used = t;
        bool replace = false, holds = false;
        if (isBox && field != null)
        {
            var now = Ui.Value(field);
            if (now != null && now.Length < 5000)
            {
                if (now.Equals(text, StringComparison.OrdinalIgnoreCase)) { text = now; replace = true; }
                else if (_dirty && now != "") { text = now; replace = true; }
                else replace = now == "" || !now.Contains(text, StringComparison.OrdinalIgnoreCase);
                // A date box shows only its own part of what was typed.
                holds = text != "" && (now.Contains(text, StringComparison.OrdinalIgnoreCase) || t!.Type == nameof(ControlType.Spinner) && now != "" && text.Contains(now));
            }
        }
        if (text == "") return;
        if (Steps.LastOrDefault() is { Kind: StepKind.Click } c && isBox && c.Target != null && SameControl(c.Target, t!)) Steps.RemoveAt(Steps.Count - 1);
        while (replace && Steps.LastOrDefault() is { Kind: StepKind.Key, Text: "Ctrl+A" or "Delete" or "Backspace" }) Steps.RemoveAt(Steps.Count - 1);
        var step = new Step { Kind = StepKind.Type, Text = text, Target = t, Replace = replace, Holds = holds };
        if (doubt) _doubts.Add((step, _from, _till));
        Add(step, doubt ? "Type text" : null);
    }

    /// <summary>Tells if a password box had the cursor during that time or just after it.</summary>
    bool Pinned(long from, long till) => _cursor.Any(x => x.Pin && x.At >= from && x.At <= till + 1000);

    /// <summary>Some programs tell late that the cursor is in a password box. Then what was typed there is taken out again.</summary>
    void Settle(bool wait = false)
    {
        foreach (var d in _doubts.ToList())
        {
            while (wait && !Pinned(d.From, d.Till) && Environment.TickCount64 < d.Till + 1000) Thread.Sleep(50);
            var i = Steps.FindIndex(s => ReferenceEquals(s, d.Step));
            if (i >= 0 && Pinned(d.From, d.Till)) { Steps[i] = Password(); Learned?.Invoke(Steps.Count, Steps[i].Describe()); }
            else if (i >= 0 && Environment.TickCount64 < d.Till + 1200) continue;
            _doubts.Remove(d);
        }
    }

    Step Password()
    {
        Notes.Add("Passwords are never saved. I will stop and let you type it.");
        return new Step { Kind = StepKind.AskMe, Text = "Type your password, then press Continue." };
    }

    void AskPassword() { _secret = false; Add(Password()); }

    static bool SameControl(Target a, Target b) => a.Process == b.Process && a.Type == b.Type && a.AutomationId == b.AutomationId && (a.AutomationId != "" || a.Name == b.Name) && a.Index == b.Index;

    void Add(Step s, string? say = null) { Steps.Add(s); Learned?.Invoke(Steps.Count, say ?? s.Describe()); }

    /// <summary>Ends the lesson and returns what was learned.</summary>
    public List<Step> Finish()
    {
        if (_ended) return Steps;
        _ended = true;
        _hook.Dispose();
        _q.CompleteAdding();
        _worker.Join(15000); _run = false; _look.Join(3000);
        return Steps;
    }

    public void Dispose() => Finish();
}
