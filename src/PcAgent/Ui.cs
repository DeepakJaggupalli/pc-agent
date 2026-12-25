using System.Text.RegularExpressions;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace PcAgent;

public class NoMoreItems : Exception { public NoMoreItems() : base("There are no more items in the list.") { } }
public class NotFound(string what) : Exception($"I could not find {what}.");
/// <summary>A window of another program lies over the place to click. Nothing was clicked.</summary>
public class Covering(string window, string what) : InvalidOperationException($"Another window (\"{window}\") is covering \"{what}\".");

/// <summary>Reads and finds controls in any window through Windows' accessibility names.</summary>
public static partial class Ui
{
    // Always created on a background thread, so calls never have to pass through the app's own window thread.
    static readonly Lazy<UIA3Automation> Lazy = new(() => Task.Run(() => new UIA3Automation
    {
        ConnectionTimeout = TimeSpan.FromSeconds(5), TransactionTimeout = TimeSpan.FromSeconds(20)
    }).Result);
    public static UIA3Automation Uia => Lazy.Value;

    static readonly ControlType[] RowTypes = [ControlType.ListItem, ControlType.DataItem, ControlType.TreeItem];

    [GeneratedRegex(@"^""?([A-Z]{1,3})""? ?(\d{1,7})$")] private static partial Regex CellRx();
    [GeneratedRegex(@"\d{4,}|:|^menur|^listItemr")] private static partial Regex UnstableRx();
    public static bool IsCell(string name) => CellRx().IsMatch(name);
    public static string NextCell(string name, int by)
    {
        var m = CellRx().Match(name);
        return name[..m.Groups[2].Index] + (int.Parse(m.Groups[2].Value) + by);
    }

    /// <summary>Accessibility calls fail when a control disappears halfway; treat that as "no value".</summary>
    public static T Try<T>(Func<T> f, T fallback)
    {
        try { return f(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.FlaUIException or TimeoutException
            or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException) { return fallback; }
    }

    public static string NameOf(AutomationElement e) => Try(() => e.Properties.Name.ValueOrDefault ?? "", "");
    static string IdOf(AutomationElement e) => Try(() => e.Properties.AutomationId.ValueOrDefault ?? "", "");
    static string ClassOf(AutomationElement e) => Try(() => e.Properties.ClassName.ValueOrDefault ?? "", "");
    public static ControlType TypeOf(AutomationElement e) => Try(() => e.Properties.ControlType.ValueOrDefault, ControlType.Unknown);
    public static bool IsPassword(AutomationElement e) => Try(() => e.Properties.IsPassword.ValueOrDefault, false);
    public static string? Value(AutomationElement e) => Try(() => e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault, null);
    public static System.Drawing.Rectangle Rect(AutomationElement e) => Try(() => e.Properties.BoundingRectangle.ValueOrDefault, default);

    static AutomationElement? Parent(AutomationElement e) => Try<AutomationElement?>(() => e.Parent, null);
    static bool IsOn(AutomationElement e) => Try(() => e.Properties.IsEnabled.ValueOrDefault, true);
    /// <summary>Windows gives every control its own number.</summary>
    public static string KeyOf(AutomationElement e) => Try(() => string.Join((char)46, e.Properties.RuntimeId.ValueOrDefault ?? []), "");

    public static AutomationElement? At(int x, int y) => Try<AutomationElement?>(() => Uia.FromPoint(new System.Drawing.Point(x, y)), null);
    public static AutomationElement? Focused() => Try<AutomationElement?>(() => Uia.FocusedElement(), null);
    public static AutomationElement? FromHandle(nint h) => Try<AutomationElement?>(() => Uia.FromHandle(h), null);

    /// <summary>One control as read in a single fast pass.</summary>
    public sealed record Item(AutomationElement El, ControlType Type, string Id, string Name, string Class, bool Offscreen, bool Enabled, bool Secret, string? Value, string Key, System.Drawing.Rectangle Area);

    public static List<Item> Scan(AutomationElement root, params ControlType[] types) => Try(() =>
    {
        var p = Uia.PropertyLibrary;
        var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full }; // Full: the control can still be clicked later
        cr.Add(p.Element.ControlType); cr.Add(p.Element.AutomationId); cr.Add(p.Element.Name); cr.Add(p.Element.ClassName);
        cr.Add(p.Element.IsOffscreen); cr.Add(p.Element.IsEnabled); cr.Add(p.Element.IsPassword); cr.Add(p.Element.RuntimeId); cr.Add(p.Element.BoundingRectangle); cr.Add(p.Value.Value);
        using (cr.Activate())
        {
            var found = types.Length == 0 ? root.FindAllDescendants()
                : root.FindAllDescendants(cf => types.Length == 1 ? cf.ByControlType(types[0]) : new OrCondition(types.Select(t => (ConditionBase)cf.ByControlType(t)).ToArray()));
            return found.Select(Read).ToList();
        }
    }, []);

    static Item Read(AutomationElement e)
    {
        var type = TypeOf(e);
        var secret = IsPassword(e);
        string? val = null;
        if (!secret && type is ControlType.Edit or ControlType.ComboBox)
            val = Try(() => e.FrameworkAutomationElement.TryGetPropertyValue(Uia.PropertyLibrary.Value.Value, out object v) ? v as string : null, null);
        return new Item(e, type, IdOf(e), NameOf(e), ClassOf(e),
            Try(() => e.Properties.IsOffscreen.ValueOrDefault, false), Try(() => e.Properties.IsEnabled.ValueOrDefault, true), secret, secret ? null : val,
            Try(() => string.Join('.', e.Properties.RuntimeId.ValueOrDefault ?? []), ""), Rect(e));
    }

    static List<AutomationElement> All(AutomationElement root, ControlType type, string id = "", string name = "") => Try(() => root.FindAllDescendants(cf =>
    {
        ConditionBase c = cf.ByControlType(type);
        if (id != "") c = c.And(cf.ByAutomationId(id));
        if (name != "") c = c.And(cf.ByName(name));
        return c;
    }).ToList(), []);

    static int IndexOf(List<AutomationElement> list, AutomationElement e) => Math.Max(0, list.FindIndex(x => Try(() => x.Equals(e), false)));

    static bool IsContainer(ControlType t) => t is ControlType.Pane or ControlType.Window or ControlType.Document or ControlType.Table or ControlType.List
        or ControlType.Tree or ControlType.DataGrid or ControlType.ToolBar or ControlType.StatusBar or ControlType.TitleBar or ControlType.Unknown;

    static AutomationElement? Under(AutomationElement root, int x, int y) => Scan(root)
        .Where(i => !i.Offscreen && !IsContainer(i.Type) && i.Type is not (ControlType.Text or ControlType.Image or ControlType.Group or ControlType.Custom) && i.Area.Contains(x, y))
        .OrderBy(i => i.Area.Width * (long)i.Area.Height).FirstOrDefault()?.El;

    /// <summary>The option of an open drop-down at this point. Chrome lists the options in the page, not in the little window that shows them.</summary>
    static AutomationElement? OptionAt(AutomationElement page, int x, int y) => Scan(page, ControlType.ListItem, ControlType.MenuItem).FirstOrDefault(i => !i.Offscreen && i.Area.Contains(x, y) && InDropDown(i.El))?.El;

    static bool InDropDown(AutomationElement e)
    {
        for (int i = 0; i < 4 && Parent(e) is { } p; i++) { if (TypeOf(p) == ControlType.ComboBox) return true; e = p; }
        return false;
    }

    /// <summary>For a label inside a button or link, the button is what matters.</summary>
    static AutomationElement Whole(AutomationElement el)
    {
        var at = el;
        for (int i = 0; i < 3 && TypeOf(at) is ControlType.Text or ControlType.Image or ControlType.Group; i++)
        {
            if (Parent(at) is not { } p) break;
            if (TypeOf(p) is ControlType.Button or ControlType.Hyperlink or ControlType.ListItem or ControlType.TreeItem or ControlType.MenuItem or ControlType.TabItem
                or ControlType.CheckBox or ControlType.RadioButton or ControlType.SplitButton) return p;
            // Look further up only through parts that have no name of their own.
            if (NameOf(p) is var n && n != "" && n != NameOf(el)) break;
            at = p;
        }
        return el;
    }

    static bool Shown(AutomationElement e) => !Try(() => e.Properties.IsOffscreen.ValueOrDefault, false) && Rect(e) is { Width: > 0, Height: > 0 };

    public static Target? Describe(AutomationElement el, int x, int y, nint hwnd = 0)
    {
        if (hwnd == 0) hwnd = Top(x, y);
        if (hwnd == 0) return null;
        var root = FromHandle(hwnd);
        var front = Native.GetForegroundWindow();
        if (front != hwnd && Native.Pid(front) == Native.Pid(hwnd) && FromHandle(front) is { } page && OptionAt(page, x, y) is { } option) { el = option; hwnd = front; root = page; }
        else
        {
            el = Whole(el);
            // Browsers sometimes answer with the whole page: look for the real control under the pointer.
            if (root != null && TypeOf(el) is var what && what != ControlType.TitleBar && IsContainer(what) && Under(root, x, y) is { } real) el = real;
        }
        var type = TypeOf(el);
        var t = WindowTarget(hwnd);
        t.Name = NameOf(el); t.AutomationId = IdOf(el); t.ClassName = ClassOf(el); t.Type = type.ToString();
        if (UnstableRx().IsMatch(t.AutomationId) && t.Name != "") t.AutomationId = "";
        Native.GetWindowRect(hwnd, out var r);
        double w = Math.Max(1, r.Right - r.Left), h = Math.Max(1, r.Bottom - r.Top);
        t.RelX = (x - r.Left) / w; t.RelY = (y - r.Top) / h;

        var area = Rect(el);
        t.ByPosition = root == null || IsContainer(type)
            || type is ControlType.Group or ControlType.Custom && (t.Name == "" && t.AutomationId == "" || area.Width * (double)area.Height > w * h * 0.25);
        if (t.ByPosition || root == null) return t;
        var twins = All(root, type, t.AutomationId, t.AutomationId == "" ? t.Name : "");
        t.Index = IndexOf(twins, el); t.Count = twins.Count;
        FindRow(root, el, type, t);
        return t;
    }

    /// <summary>Just the window, for key presses that belong to it.</summary>
    public static Target WindowTarget(nint hwnd)
    {
        var pid = Native.Pid(hwnd);
        var (exe, app) = Native.ProcessFile(pid);
        return new Target { Process = Native.ProcessName(pid), ExePath = exe, AppId = app, WindowTitle = Native.Title(hwnd) };
    }

    public static List<nint> WindowsFor(Target t) => Native.Windows()
        .Where(h => t.Process == "" || Native.ProcessName(Native.Pid(h)).Equals(t.Process, StringComparison.OrdinalIgnoreCase))
        .Where(h => Native.Class(h) is not ("Shell_TrayWnd" or "Progman" or "WorkerW"))
        .OrderByDescending(h => t.WindowTitle != "" && Native.Title(h) == t.WindowTitle)
        .ThenByDescending(h => h == Native.GetForegroundWindow()).ToList();

    /// <summary>Browser pages stop reporting changes while another window covers them. Asking for a scroll to something already visible makes them report again.</summary>
    public static void Nudge(AutomationElement el) => Try(() => { el.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView(); return 0; }, 0);

    public static AutomationElement? ByName(AutomationElement root, string name)
    {
        if (name == "") return null;
        return Try<AutomationElement?>(() => root.FindFirstDescendant(cf => cf.ByName(name)), null)
            ?? Scan(root).FirstOrDefault(i => i.Name.Contains(name, StringComparison.OrdinalIgnoreCase))?.El;
    }

    /// <summary>Set by the strip that shows how far a job is. It moves away when it is at this point, and says so.</summary>
    public static Func<int, int, bool>? InTheWay;
    static void Clear(int x, int y) { if (InTheWay?.Invoke(x, y) == true) Thread.Sleep(200); }

    public static (int x, int y) Centre(AutomationElement el)
    {
        if (Try(() => el.Properties.IsOffscreen.ValueOrDefault, false) || Rect(el).Height <= 0)
        {
            Try(() => { el.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView(); return 0; }, 0);
            Thread.Sleep(250);
        }
        var r = Rect(el);
        if (r.Width <= 0 || r.Height <= 0) throw new NotFound($"\"{NameOf(el)}\" on the visible screen");
        return (r.Left + r.Width / 2, r.Top + r.Height / 2);
    }

    static nint Top(int x, int y) => Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);

    /// <summary>True when something else, such as a list of suggestions, lies over the control and would take the click.</summary>
    static bool Covered(AutomationElement el, int x, int y)
    {
        if (TypeOf(el) is ControlType.ListItem or ControlType.MenuItem || At(x, y) is not { } at || IsContainer(TypeOf(at)) || TypeOf(at) == ControlType.ToolTip) return false;
        return !Inside(at, KeyOf(el));
    }

    /// <param name="last">A check for the very last moment before the click.</param>
    public static void ClickOn(AutomationElement el, nint window, bool right = false, int count = 1, Action? last = null)
    {
        if (!IsOn(el)) throw new InvalidOperationException($"\"{NameOf(el)}\" is greyed out.");
        if (Native.IsIconic(window)) Native.BringToFront(window);
        var (x, y) = Centre(el); Clear(x, y);
        // An open menu or drop-down closes when another window comes forward, so do that only when something covers it.
        if (Top(x, y) != window) { Native.BringToFront(window); (x, y) = Centre(el); }
        Native.MoveTo(x, y); Thread.Sleep(50);
        for (int i = 0, esc = 0; i < 14; i++)
        {
            // Suggestions for the last box can drop over this one at any moment.
            bool under = Top(x, y) is var top && top != window && Native.Pid(top) == Native.Pid(window) && Covered(el, x, y);
            if (under && ++esc > 2) throw new InvalidOperationException($"Something is covering \"{NameOf(el)}\".");
            if (under) { Native.Press("Esc"); Thread.Sleep(250); }
            // The page may still be moving, for example because a finished row is leaving.
            var now = Centre(el);
            if (!under && Math.Abs(now.x - x) < 3 && Math.Abs(now.y - y) < 3)
            {
                if (last == null) break;
                last(); last = null; // that took a moment, so look once more
                continue;
            }
            (x, y) = now; Clear(x, y); Native.MoveTo(x, y); Thread.Sleep(60);
        }
        ClickAt(window, x, y, NameOf(el), right, count);
    }

    /// <summary>Clicks a box and makes sure the cursor is really in it, so that text never lands in another box.</summary>
    public static async Task ClickInto(AutomationElement el, nint window, CancellationToken ct)
    {
        for (int n = 0; ; n++)
        {
            await WhenFree(() => { ClickOn(el, window); return Task.CompletedTask; }, ct);
            for (int i = 0; i < 8; i++) { await Task.Delay(60, ct); if (CursorIn(el) != false) return; }
            // Now and then a click does not arrive. Then put the cursor there without the mouse.
            Try(() => { el.Focus(); return 0; }, 0);
            await Task.Delay(120, ct);
            if (!Elsewhere(el)) return;
            if (n == 2) throw new InvalidOperationException($"I could not put the cursor into \"{NameOf(el)}\".");
        }
    }

    /// <summary>Whether the cursor is in this box, or nothing when the program does not really tell.</summary>
    static bool? CursorIn(AutomationElement el)
    {
        if (Focused() is not { } f) return null;
        if (Inside(f, KeyOf(el))) return true;
        // The first option that a box with suggestions marks by itself, or a program that only names the whole page.
        return TypeOf(f) is ControlType.ListItem or ControlType.MenuItem || Inside(el, KeyOf(f)) ? null : false;
    }

    /// <summary>True when the cursor is surely in another box.</summary>
    static bool Elsewhere(AutomationElement el) => Focused() is { } f && TypeOf(f) is ControlType.Edit or ControlType.ComboBox or ControlType.Spinner && !Inside(f, KeyOf(el)) && !Inside(el, KeyOf(f));

    static bool Inside(AutomationElement e, string key)
    {
        AutomationElement? up = e;
        for (int i = 0; i < 6 && up != null; i++) { if (KeyOf(up) == key) return true; up = Parent(up); }
        return false;
    }

    public static void ClickAt(nint window, int x, int y, string what, bool right = false, int count = 1)
    {
        Clear(x, y);
        var hit = Top(x, y);
        if (hit != window && Native.Pid(hit) != Native.Pid(window)) throw new Covering(Native.Title(hit), what);
        Native.Click(x, y, right, count);
    }

    /// <summary>Does something that clicks. When a message of another program has popped up over the place, it waits until that has gone.</summary>
    public static async Task WhenFree(Func<Task> click, CancellationToken ct)
    {
        bool told = false;
        for (var from = Environment.TickCount64; ;)
        {
            try { await click(); if (told) Engine.Status("Carrying on"); return; }
            catch (Covering) when (Environment.TickCount64 - from < 25_000) { }
            if (!told) { told = true; Engine.Status("Waiting until a message has gone"); }
            await Task.Delay(400, ct);
        }
    }
}
