using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace PcAgent;

public class NoMoreItems : Exception { public NoMoreItems() : base("There are no more items in the list.") { } }
public class NotFound(string what) : Exception($"I could not find {what}.");

/// <summary>Reads and finds controls in any window through Windows' accessibility names.</summary>
public static partial class Ui
{
    public static readonly UIA3Automation Uia = new() { ConnectionTimeout = TimeSpan.FromSeconds(5), TransactionTimeout = TimeSpan.FromSeconds(8) };
    static readonly ControlType[] RowTypes = [ControlType.ListItem, ControlType.DataItem, ControlType.TreeItem];

    [GeneratedRegex(@"^""?([A-Z]{1,3})""? ?(\d{1,7})$")] private static partial Regex CellRx();
    [GeneratedRegex(@"\d{4,}|:")] private static partial Regex UnstableRx();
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
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.FlaUIException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return fallback; }
    }

    public static string NameOf(AutomationElement e) => Try(() => e.Properties.Name.ValueOrDefault ?? "", "");
    static string IdOf(AutomationElement e) => Try(() => e.Properties.AutomationId.ValueOrDefault ?? "", "");
    static string ClassOf(AutomationElement e) => Try(() => e.Properties.ClassName.ValueOrDefault ?? "", "");
    public static ControlType TypeOf(AutomationElement e) => Try(() => e.Properties.ControlType.ValueOrDefault, ControlType.Unknown);
    public static bool IsPassword(AutomationElement e) => Try(() => e.Properties.IsPassword.ValueOrDefault, false);
    public static string? Value(AutomationElement e) => Try(() => e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault, null);

    public static AutomationElement? At(int x, int y) => Try(() => Uia.FromPoint(new System.Drawing.Point(x, y)), null);
    public static AutomationElement? Focused() => Try(() => Uia.FocusedElement(), null);
    public static AutomationElement? FromHandle(nint h) => Try(() => Uia.FromHandle(h), null);

    static List<AutomationElement> All(AutomationElement root, ControlType type, string id = "", string name = "")
    {
        return Try(() => root.FindAllDescendants(cf =>
        {
            FlaUI.Core.Conditions.ConditionBase c = cf.ByControlType(type);
            if (id != "") c = c.And(cf.ByAutomationId(id));
            if (name != "") c = c.And(cf.ByName(name));
            return c;
        }).ToList(), []);
    }

    static int IndexOf(List<AutomationElement> list, AutomationElement e) => Math.Max(0, list.FindIndex(x => Try(() => x.Equals(e), false)));

    public static Target? Describe(AutomationElement el, int x, int y)
    {
        // Labels inside a button or link: the button is what matters.
        if (TypeOf(el) is ControlType.Text or ControlType.Image)
        {
            var p = Try(() => el.Parent, null);
            if (p != null && TypeOf(p) is ControlType.Button or ControlType.Hyperlink or ControlType.ListItem or ControlType.TreeItem or ControlType.MenuItem or ControlType.TabItem or ControlType.CheckBox or ControlType.RadioButton) el = p!;
        }
        var hwnd = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
        if (hwnd == 0) return null;
        var pid = Native.Pid(hwnd);
        var (exe, app) = Native.ProcessFile(pid);
        var type = TypeOf(el);
        var t = new Target
        {
            Process = Native.ProcessName(pid), ExePath = exe, AppId = app, WindowTitle = Native.Title(hwnd),
            Name = NameOf(el), AutomationId = IdOf(el), ClassName = ClassOf(el), Type = type.ToString()
        };
        if (UnstableRx().IsMatch(t.AutomationId) && t.Name != "") t.AutomationId = "";
        Native.GetWindowRect(hwnd, out var r);
        t.RelX = (x - r.Left) / (double)Math.Max(1, r.Right - r.Left);
        t.RelY = (y - r.Top) / (double)Math.Max(1, r.Bottom - r.Top);

        var root = FromHandle(hwnd);
        if (root == null) { t.ByPosition = true; return t; }
        if (t.Name == "" && t.AutomationId == "" && type is ControlType.Pane or ControlType.Window or ControlType.Custom or ControlType.Group or ControlType.Unknown or ControlType.Document)
            t.ByPosition = t.Name == "" && t.AutomationId == "";
        if (!t.ByPosition) t.Index = IndexOf(All(root, type, t.AutomationId, t.AutomationId == "" ? t.Name : ""), el);

        // Is it part of a repeating row?
        var row = el;
        for (int i = 0; i < 8 && row != null; i++)
        {
            if (RowTypes.Contains(TypeOf(row))) break;
            row = Try(() => row.Parent, null);
        }
        if (row != null && RowTypes.Contains(TypeOf(row)))
        {
            var list = Try(() => row.Parent, null);
            t.RowType = TypeOf(row).ToString();
            t.IsRow = Try(() => row.Equals(el), false);
            if (list != null) { t.ListId = IdOf(list); t.ListName = NameOf(list); t.ListType = TypeOf(list).ToString(); }
            if (UnstableRx().IsMatch(t.ListId)) t.ListId = "";
            t.RowIndex = IndexOf(Rows(root, t), row);
            if (!t.IsRow) t.InnerIndex = IndexOf(All(row, type), el);
        }
        return t;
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

    static List<nint> WindowsFor(Target t) => Native.Windows()
        .Where(h => t.Process == "" || Native.ProcessName(Native.Pid(h)).Equals(t.Process, StringComparison.OrdinalIgnoreCase))
        .Where(h => Native.Class(h) is not ("Shell_TrayWnd" or "Progman"))
        .OrderByDescending(h => t.WindowTitle != "" && Native.Title(h) == t.WindowTitle)
        .ThenByDescending(h => h == Native.GetForegroundWindow()).ToList();

    static AutomationElement? FindOnce(Target t, bool next, int turn, out bool listSeen, out nint window)
    {
        listSeen = false; window = 0;
        foreach (var h in WindowsFor(t))
        {
            var root = FromHandle(h);
            if (root == null) continue;
            window = h;
            if (next && turn > 0)
            {
                if (IsCell(t.Name)) { var cell = All(root, Enum.Parse<ControlType>(t.Type), "", NextCell(t.Name, turn)).FirstOrDefault(); if (cell != null) return cell; continue; }
                if (t.RowType != "")
                {
                    var rows = Rows(root, t);
                    if (rows.Count == 0) continue;
                    listSeen = true;
                    if (t.RowIndex + turn >= rows.Count) continue;
                    var row = rows[t.RowIndex + turn];
                    if (t.IsRow) return row;
                    var inner = All(row, Enum.Parse<ControlType>(t.Type));
                    if (t.InnerIndex < inner.Count) return inner[t.InnerIndex];
                    continue;
                }
                var same = All(root, Enum.Parse<ControlType>(t.Type), t.AutomationId, t.AutomationId == "" ? t.Name : "");
                if (same.Count > 0) listSeen = true;
                if (t.Index + turn < same.Count) return same[t.Index + turn];
                continue;
            }
            if (!Enum.TryParse<ControlType>(t.Type, out var type)) type = ControlType.Unknown;
            if (type == ControlType.Unknown) { if (ByName(root, t.Name) is { } any) return any; continue; }
            if (t.AutomationId != "")
            {
                var m = All(root, type, t.AutomationId);
                if (m.Count > 0) return m[Math.Min(t.Index, m.Count - 1)];
            }
            if (t.Name != "")
            {
                var m = All(root, type, "", t.Name);
                if (m.Count > 0) return m[Math.Min(t.Index, m.Count - 1)];
                // Names often carry a changing tail such as "Inbox (4)"; accept only a single clear match.
                var stem = Regex.Replace(t.Name, @"[\d(].*$", "").Trim();
                if (stem.Length >= 4)
                {
                    var loose = All(root, type).Where(e => NameOf(e).StartsWith(stem, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                    if (loose.Count == 1) return loose[0];
                }
            }
            else if (t.AutomationId == "")
            {
                var m = All(root, type);
                if (t.Index < m.Count) return m[t.Index];
            }
        }
        return null;
    }

    public static AutomationElement? ByName(AutomationElement root, string name)
    {
        if (name == "") return null;
        var exact = Try(() => root.FindFirstDescendant(cf => cf.ByName(name)), null);
        return exact ?? Try(() => root.FindAllDescendants().FirstOrDefault(e => NameOf(e).Contains(name, StringComparison.OrdinalIgnoreCase)), null);
    }

    public static async Task<(AutomationElement? el, nint window)> Find(Target t, bool next, int turn, int timeoutSec, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(timeoutSec);
        var start = DateTime.UtcNow;
        bool launched = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (t.ByPosition && WindowsFor(t).FirstOrDefault() is var w && w != 0) return (null, w);
            var el = FindOnce(t, next, turn, out var listSeen, out var window);
            if (el != null) return (el, window);
            if (listSeen && DateTime.UtcNow - start > TimeSpan.FromSeconds(4)) throw new NoMoreItems();
            if (window == 0 && !launched && t.Process != "" && WindowsFor(t).Count == 0)
            {
                launched = true;
                if (t.AppId != "") Launcher.Open("shell:AppsFolder\\" + t.AppId);
                else if (t.ExePath != "") Launcher.Open(t.ExePath);
                until = until.AddSeconds(15);
            }
            if (DateTime.UtcNow > until) throw new NotFound(t.ToString());
            await Task.Delay(300, ct);
        }
    }

    /// <summary>A short text list of what is on screen in one window. This is what the AI reads.</summary>
    public static (string text, List<AutomationElement> items) Snapshot(nint hwnd, int max = 350)
    {
        var items = new List<AutomationElement>();
        var sb = new StringBuilder($"Window: {Native.Title(hwnd)} ({Native.ProcessName(Native.Pid(hwnd))})\n");
        var root = FromHandle(hwnd);
        if (root == null) return (sb + "(cannot read this window)", items);
        var queue = new Stack<(AutomationElement e, int d)>();
        queue.Push((root, 0));
        int seen = 0;
        while (queue.Count > 0 && items.Count < max && seen++ < 4000)
        {
            var (e, d) = queue.Pop();
            var type = TypeOf(e); var name = NameOf(e);
            if (d > 0 && !Try(() => e.Properties.IsOffscreen.ValueOrDefault, false) && Interesting(type, name))
            {
                var v = IsPassword(e) ? "(hidden)" : type is ControlType.Edit or ControlType.ComboBox ? Value(e) : null;
                sb.Append($"[{items.Count}] {type} \"{Cut(name)}\"");
                if (!string.IsNullOrEmpty(v)) sb.Append($" value=\"{Cut(v)}\"");
                if (!Try(() => e.Properties.IsEnabled.ValueOrDefault, true)) sb.Append(" (disabled)");
                sb.Append('\n');
                items.Add(e);
            }
            if (d < 40) foreach (var c in Try(() => e.FindAllChildren(), []).Reverse()) queue.Push((c, d + 1));
        }
        if (items.Count >= max) sb.Append("(more not shown; scroll to see it)\n");
        return (sb.ToString(), items);
    }

    static bool Interesting(ControlType t, string name) => t is ControlType.Edit or ControlType.ComboBox or ControlType.CheckBox or ControlType.RadioButton
        || (name.Trim() != "" && t is not (ControlType.Pane or ControlType.Window or ControlType.TitleBar or ControlType.Separator or ControlType.ScrollBar or ControlType.Thumb));
    static string Cut(string s) { s = s.Replace('\n', ' ').Replace('\r', ' '); return s.Length > 160 ? s[..160] + "..." : s; }

    public static (int x, int y) Centre(AutomationElement el)
    {
        Try(() => { el.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView(); return 0; }, 0);
        var r = Try(() => el.Properties.BoundingRectangle.ValueOrDefault, default);
        if (r.Width <= 0 || r.Height <= 0) throw new NotFound($"\"{NameOf(el)}\" on the visible screen");
        return (r.Left + r.Width / 2, r.Top + r.Height / 2);
    }

    public static void ClickOn(AutomationElement el, nint window, bool right = false, int count = 1)
    {
        Native.BringToFront(window);
        var (x, y) = Centre(el);
        var hit = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
        if (hit != window && Native.Pid(hit) != Native.Pid(window))
            throw new InvalidOperationException($"Another window ({Native.Title(hit)}) is covering \"{NameOf(el)}\".");
        Native.Click(x, y, right, count);
    }
}
