using System.Text.RegularExpressions;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace PcAgent;

public class NoMoreItems : Exception { public NoMoreItems() : base("There are no more items in the list.") { } }
public class NotFound(string what) : Exception($"I could not find {what}.");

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

    static AutomationElement? Under(AutomationElement root, int x, int y, bool options) => (options ? Scan(root, ControlType.ListItem, ControlType.MenuItem) : Scan(root))
        .Where(i => !i.Offscreen && !IsContainer(i.Type) && i.Type is not (ControlType.Text or ControlType.Image or ControlType.Group or ControlType.Custom) && i.Area.Contains(x, y))
        .OrderBy(i => i.Area.Width * (long)i.Area.Height).FirstOrDefault()?.El;

    static bool Shown(AutomationElement e) => !Try(() => e.Properties.IsOffscreen.ValueOrDefault, false) && Rect(e) is { Width: > 0, Height: > 0 };

    public static Target? Describe(AutomationElement el, int x, int y, nint hwnd = 0)
    {
        // Labels inside a button or link: the button is what matters.
        for (int i = 0; i < 3 && TypeOf(el) is ControlType.Text or ControlType.Image or ControlType.Group; i++)
        {
            var p = Try<AutomationElement?>(() => el.Parent, null);
            if (p == null) break;
            var pt = TypeOf(p);
            if (pt is ControlType.Button or ControlType.Hyperlink or ControlType.ListItem or ControlType.TreeItem or ControlType.MenuItem or ControlType.TabItem
                or ControlType.CheckBox or ControlType.RadioButton or ControlType.SplitButton) { el = p; break; }
            if (pt is not (ControlType.Text or ControlType.Image or ControlType.Group)) break;
            if (i == 2 || NameOf(p) != "" && NameOf(p) != NameOf(el)) break;
            // Keep looking upwards without giving up the current label unless a real control is found.
            var up = Try<AutomationElement?>(() => p.Parent, null);
            if (up != null && TypeOf(up) is ControlType.Button or ControlType.Hyperlink or ControlType.ListItem or ControlType.MenuItem) { el = up!; }
            break;
        }
        if (hwnd == 0) hwnd = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
        if (hwnd == 0) return null;
        var root = FromHandle(hwnd);
        // Browsers and drop-down lists sometimes answer with the whole page: look for the real control under the pointer.
        if (root != null && TypeOf(el) is var what && what != ControlType.TitleBar && IsContainer(what))
        {
            var real = Under(root, x, y, false);
            // Chrome lists the options of an open drop-down in the page, not in the little window that shows them.
            var front = Native.GetForegroundWindow();
            if (real == null && front != hwnd && Native.Pid(front) == Native.Pid(hwnd) && FromHandle(front) is { } page && Under(page, x, y, true) is { } option) { real = option; hwnd = front; root = page; }
            if (real != null) el = real;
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
        t.Index = IndexOf(All(root, type, t.AutomationId, t.AutomationId == "" ? t.Name : ""), el);

        // Is it part of a repeating row?
        AutomationElement? row = el;
        for (int i = 0; i < 10 && row != null && !RowTypes.Contains(TypeOf(row)); i++) { var c = row; row = Try<AutomationElement?>(() => c.Parent, null); }
        if (row != null && RowTypes.Contains(TypeOf(row)))
        {
            var theRow = row;
            var list = Try<AutomationElement?>(() => theRow.Parent, null);
            t.RowType = TypeOf(theRow).ToString();
            t.IsRow = Try(() => theRow.Equals(el), false);
            if (list != null) { t.ListId = IdOf(list); t.ListName = NameOf(list); t.ListType = TypeOf(list).ToString(); }
            if (UnstableRx().IsMatch(t.ListId)) t.ListId = "";
            t.RowIndex = IndexOf(Rows(root, t), theRow);
            if (!t.IsRow) t.InnerIndex = IndexOf(All(theRow, type), el);
        }
        return t;
    }

    /// <summary>Just the window, for key presses that belong to it.</summary>
    public static Target WindowTarget(nint hwnd)
    {
        var pid = Native.Pid(hwnd);
        var (exe, app) = Native.ProcessFile(pid);
        return new Target { Process = Native.ProcessName(pid), ExePath = exe, AppId = app, WindowTitle = Native.Title(hwnd) };
    }

    static List<AutomationElement> Rows(AutomationElement root, Target t)
    {
        var rowType = Enum.Parse<ControlType>(t.RowType);
        if (t.ListType != "" && (t.ListId != "" || t.ListName != ""))
        {
            var list = All(root, Enum.Parse<ControlType>(t.ListType), t.ListId, t.ListId == "" ? t.ListName : "").FirstOrDefault();
            if (list != null) return Try(() => list.FindAllChildren(cf => cf.ByControlType(rowType)).ToList(), []);
        }
        return All(root, rowType);
    }

    public static List<nint> WindowsFor(Target t) => Native.Windows()
        .Where(h => t.Process == "" || Native.ProcessName(Native.Pid(h)).Equals(t.Process, StringComparison.OrdinalIgnoreCase))
        .Where(h => Native.Class(h) is not ("Shell_TrayWnd" or "Progman" or "WorkerW"))
        .OrderByDescending(h => t.WindowTitle != "" && Native.Title(h) == t.WindowTitle)
        .ThenByDescending(h => h == Native.GetForegroundWindow()).ToList();

    static AutomationElement? FindOnce(Target t, Follow follow, int turn, out nint window, out bool shown)
    {
        window = 0; shown = true;
        AutomationElement? hidden = null; nint hiddenIn = 0;
        if (!Enum.TryParse<ControlType>(t.Type, out var type)) type = ControlType.Unknown;
        foreach (var h in WindowsFor(t))
        {
            var root = FromHandle(h);
            if (root == null) continue;
            window = h;
            if (follow == Follow.Next && turn > 0)
            {
                if (IsCell(t.AutomationId)) { if (All(root, type, NextCell(t.AutomationId, turn)).FirstOrDefault() is { } c1) return c1; continue; }
                if (IsCell(t.Name)) { if (All(root, type, "", NextCell(t.Name, turn)).FirstOrDefault() is { } c2) return c2; continue; }
            }
            if (t.RowType != "" && (follow == Follow.SamePlace || follow == Follow.Next && turn > 0))
            {
                var rows = Rows(root, t);
                var at = t.RowIndex + (follow == Follow.Next ? turn : 0);
                if (at >= rows.Count) continue;
                if (t.IsRow) return rows[at];
                var inner = All(rows[at], type);
                if (t.InnerIndex < inner.Count) return inner[t.InnerIndex];
                continue;
            }
            if (follow == Follow.Next && turn > 0)
            {
                var same = All(root, type, t.AutomationId, t.AutomationId == "" ? t.Name : "");
                if (t.Index + turn < same.Count) return same[t.Index + turn];
                continue;
            }
            if (type == ControlType.Unknown) { if (ByName(root, t.Name) is { } any) return any; continue; }
            if (t.AutomationId != "")
            {
                var m = All(root, type, t.AutomationId);
                if (m.Count > 0) return m[Math.Min(t.Index, m.Count - 1)];
            }
            if (t.Name != "")
            {
                var m = All(root, type, "", t.Name);
                if (m.Count > 0)
                {
                    var e = m[Math.Min(t.Index, m.Count - 1)];
                    if (Shown(e)) return e;
                    // A closed drop-down lists its options too, but the open list in its own window is the one to click.
                    if (hidden == null) (hidden, hiddenIn) = (e, h);
                    continue;
                }
                // "Ravi Kumar" may be shown as "Ravi Kumar, Sales"; accept it only when exactly one thing fits.
                var near = Scan(root, type).Where(e => e.Name.Contains(t.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (near.Count == 1) return near[0].El;
                if (near.Count > 1) continue;
                // Names often carry a changing tail such as "Inbox (4)".
                var stem = Regex.Replace(t.Name, @"[\d(].*$", "").Trim();
                if (stem.Length >= 4)
                {
                    var loose = Scan(root, type).Where(e => e.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                    if (loose.Count == 1) return loose[0].El;
                }
            }
            else if (t.AutomationId == "")
            {
                var m = All(root, type);
                if (t.Index < m.Count) return m[t.Index];
            }
        }
        if (hidden != null) { window = hiddenIn; shown = false; }
        return hidden;
    }

    /// <summary>Browser pages stop reporting changes while another window covers them. Asking for a scroll to something already visible makes them report again.</summary>
    public static void Nudge(AutomationElement el) => Try(() => { el.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView(); return 0; }, 0);

    public static AutomationElement? ByName(AutomationElement root, string name)
    {
        if (name == "") return null;
        return Try<AutomationElement?>(() => root.FindFirstDescendant(cf => cf.ByName(name)), null)
            ?? Scan(root).FirstOrDefault(i => i.Name.Contains(name, StringComparison.OrdinalIgnoreCase))?.El;
    }

    public static async Task<(AutomationElement? el, nint window)> Find(Target t, Follow follow, int turn, int timeoutSec, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        var until = start.AddSeconds(timeoutSec);
        bool launched = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (t.ByPosition) { var w = WindowsFor(t).FirstOrDefault(); if (w != 0) return (null, w); }
            else
            {
                var el = FindOnce(t, follow, turn, out var window, out var shown);
                // Something that is not visible may need scrolling, or its list may still be opening: wait a moment before using it.
                if (el != null && (shown || DateTime.UtcNow - start > TimeSpan.FromSeconds(1.5))) return (el, window);
                // The window is there but the list has no such row: the list is finished.
                if (el == null && window != 0 && follow != Follow.Same && turn > 0 && DateTime.UtcNow - start > TimeSpan.FromSeconds(4)) throw new NoMoreItems();
            }
            if (!launched && t.Process != "" && WindowsFor(t).Count == 0)
            {
                launched = true;
                if (t.AppId != "") Launcher.Open("shell:AppsFolder\\" + t.AppId);
                else if (System.IO.File.Exists(t.ExePath)) Launcher.Open(t.ExePath);
                until = until.AddSeconds(15);
            }
            if (DateTime.UtcNow > until) throw new NotFound(t.ToString());
            await Task.Delay(300, ct);
        }
    }

    /// <summary>Raised when one of our own small windows covers the thing to click, so it can move away.</summary>
    public static event Action? InTheWay;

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

    public static void ClickOn(AutomationElement el, nint window, bool right = false, int count = 1)
    {
        if (!Try(() => el.Properties.IsEnabled.ValueOrDefault, true)) throw new InvalidOperationException($"\"{NameOf(el)}\" is greyed out.");
        if (Native.IsIconic(window)) Native.BringToFront(window);
        var (x, y) = Centre(el);
        // An open menu or drop-down closes when another window comes forward, so do that only when something covers it.
        if (Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2) != window) { Native.BringToFront(window); (x, y) = Centre(el); }
        ClickAt(window, x, y, NameOf(el), right, count);
    }

    public static void ClickAt(nint window, int x, int y, string what, bool right = false, int count = 1)
    {
        nint Hit() => Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
        var hit = Hit();
        if (hit != window && Native.Pid(hit) == Environment.ProcessId && Native.Pid(window) != Environment.ProcessId) { InTheWay?.Invoke(); Thread.Sleep(300); hit = Hit(); }
        if (hit != window && Native.Pid(hit) != Native.Pid(window))
            throw new InvalidOperationException($"Another window (\"{Native.Title(hit)}\") is covering \"{what}\".");
        Native.Click(x, y, right, count);
    }
}
