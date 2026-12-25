using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Finds a control again for the next item, also in lists that load late, change, or lose their finished rows.</summary>
public static partial class Ui
{
    /// <summary>One look at the screen.</summary>
    sealed class Look
    {
        public AutomationElement? El; public nint Window; public bool Shown = true;
        /// <summary>The list is there, but it has no such row.</summary>
        public bool Ends;
        /// <summary>The finished row has not left its place yet.</summary>
        public bool Still;
        public int Count = -1;
        /// <summary>Remembers the row. Called when it is really going to be used.</summary>
        public Action? Take;
        public Look Found(AutomationElement el, nint h, Action? take = null) { El = el; Window = h; Take = take; return this; }
    }

    /// <summary>The cell of a sheet that this is, such as A2, or nothing.</summary>
    public static string CellOf(Target t) => IsCell(t.AutomationId) ? t.AutomationId : IsCell(t.Name) ? t.Name : "";
    public static bool IsBrowser(string process) => process.ToLowerInvariant() is "chrome" or "msedge" or "brave";

    // ---- learning what a row is ----

    static void FindRow(AutomationElement root, AutomationElement el, ControlType type, Target t)
    {
        if (CellOf(t) != "") { t.RowType = nameof(ControlType.DataItem); t.IsRow = true; return; }
        AutomationElement? row = el;
        for (int i = 0; i < 10 && row != null && !RowTypes.Contains(TypeOf(row)); i++) row = Parent(row);
        if (row == null || !RowTypes.Contains(TypeOf(row))) return;
        // In web tables the cells are data items too: the outer one is the row.
        for (int i = 0; i < 4 && TypeOf(row) == ControlType.DataItem && Parent(row) is { } up && TypeOf(up) == ControlType.DataItem; i++) row = up;
        if (Parent(row) is not { } list) return;

        void Forget() { t.RowType = t.ListType = t.ListId = t.ListName = ""; t.ListIndex = t.InnerIndex = 0; t.IsRow = false; }
        t.RowType = TypeOf(row).ToString(); t.ListType = TypeOf(list).ToString(); t.ListId = IdOf(list); t.ListName = NameOf(list);
        if (UnstableRx().IsMatch(t.ListId)) t.ListId = "";
        if (t.ListName.Any(char.IsDigit)) t.ListName = ""; // a name such as "Orders (5)" changes all the time
        t.ListIndex = IndexOf(All(root, TypeOf(list), t.ListId, t.ListId == "" ? t.ListName : ""), list);
        var rows = Rows(root, t, out _);
        var key = KeyOf(row);
        var at = rows.FindIndex(r => KeyOf(r) == key);
        if (at < 0) { Forget(); return; }
        t.IsRow = KeyOf(el) == key;
        if (!t.IsRow)
        {
            var beside = new[] { at + 1, at - 1, at + 2 }.Where(k => k >= 0 && k < rows.Count).Select(k => rows[k]).ToList();
            if (beside.Any(b => All(b, type, "", t.Name).Count > 0)) { t.SameInEachRow = true; t.InnerIndex = IndexOf(All(row, type, "", t.Name), el); }
            else
            {
                t.InnerIndex = IndexOf(All(row, type), el);
                // Boxes and buttons that are each called something else are a form laid out as a table, not a list.
                bool Kin(AutomationElement b) => All(b, type) is var c && c.Count > t.InnerIndex
                    && (type is ControlType.Hyperlink or ControlType.Text or ControlType.Image or ControlType.DataItem or ControlType.ListItem || SameStart(NameOf(c[t.InnerIndex]), t.Name));
                if (!beside.Any(Kin)) { Forget(); return; }
            }
        }
        t.RowIndex = at; t.RowCount = rows.Count; t.RowText = Says(row);
        for (int k = at + 1; k < rows.Count && k < at + 60; k++) if (Inner(rows[k], t, type) != null) { t.NextRow = Says(rows[k]); break; }
    }

    static bool SameStart(string a, string b) { int n = 0; while (n < a.Length && n < b.Length && a[n] == b[n]) n++; return n >= 4; }

    /// <summary>What a row says, piece by piece.</summary>
    static string Says(AutomationElement row) => string.Join("\n", Scan(row, ControlType.Text, ControlType.Hyperlink).Select(i => i.Name).Prepend(NameOf(row))
        .Select(n => n.Replace('\n', ' ').Trim()).Where(n => n != "").Take(24).Select(n => n.Length > 80 ? n[..80] : n));

    static double Alike(string a, string b)
    {
        string[] x = a.Split('\n'), y = b.Split('\n');
        return x.Zip(y).Count(p => p.First == p.Second && p.First != "") / (double)Math.Max(x.Length, y.Length);
    }

    /// <param name="seen">The list is on the screen, even if it is empty now.</param>
    static List<AutomationElement> Rows(AutomationElement root, Target t, out bool seen)
    {
        var type = Enum.Parse<ControlType>(t.RowType);
        bool named = t.ListId != "" || t.ListName != "";
        if (t.ListType != "")
        {
            var lists = All(root, Enum.Parse<ControlType>(t.ListType), t.ListId, t.ListId == "" ? t.ListName : "");
            var list = lists.Count == 0 ? null : lists[Math.Min(t.ListIndex, lists.Count - 1)];
            var rows = list == null ? [] : Try(() => list.FindAllChildren(cf => cf.ByControlType(type)).ToList(), []);
            seen = rows.Count > 0 || named && list != null;
            if (seen || named) return rows;
        }
        var all = All(root, type);
        if (type == ControlType.DataItem) all = all.Where(r => Parent(r) is not { } p || TypeOf(p) != ControlType.DataItem).ToList();
        seen = all.Count > 0;
        return all;
    }

    static AutomationElement? Inner(AutomationElement row, Target t, ControlType type)
    {
        if (t.IsRow) return row;
        var c = All(row, type, "", t.SameInEachRow ? t.Name : "");
        return t.InnerIndex < c.Count ? c[t.InnerIndex] : null;
    }

    // ---- choosing the row for this item ----

    static int NextRow(List<AutomationElement> rows, Target t, ControlType type, int turn, Place p, double waited)
    {
        bool Has(int j) => j >= 0 && j < rows.Count && Inner(rows[j], t, type) != null;
        int From(int j) { for (j = Math.Max(0, j); j < rows.Count; j++) if (Has(j)) return j; return -1; }

        if (turn == p.Turn && (p.Key != "" || turn > 0))
        {
            // Another step of the same item: the same row again.
            var k = p.Key == "" ? -1 : rows.FindIndex(r => KeyOf(r) == p.Key);
            if (k < 0) k = Enumerable.Range(0, rows.Count).OrderBy(j => Math.Abs(j - p.Index)).Take(60).Where(j => Says(rows[j]) == p.Text).FirstOrDefault(-1);
            return Has(k) ? k : waited > 1.5 && Has(p.Index) ? p.Index : -1;
        }
        // Started again from the first item, or jumped to another one.
        if (turn != p.Turn + 1) return From(p.Leaves == true || turn == 0 ? t.RowIndex : t.RowIndex + turn);

        // Where it should be now: one further, less the rows that have left since.
        int due = Math.Max(0, p.Index + 1 - Math.Max(0, p.Count - rows.Count));
        if (p.NextText != "")
        {
            var near = Enumerable.Range(0, rows.Count).OrderBy(j => Math.Abs(j - due)).Take(60).ToList();
            var k = p.NextKey == "" ? -1 : near.Where(j => KeyOf(rows[j]) == p.NextKey).FirstOrDefault(-1);
            if (Has(k) && Alike(Says(rows[k]), p.NextText) > 0.5) return k;
            var said = near.ToDictionary(j => j, j => Says(rows[j]));
            k = near.Where(j => said[j] == p.NextText).FirstOrDefault(-1);
            if (Has(k)) return k;
            if (waited < 1.5) return -1;
            // Something small in it changed, such as "2 minutes ago".
            k = near.Where(j => said[j] != p.Text && Alike(said[j], p.NextText) >= 0.6).OrderByDescending(j => Alike(said[j], p.NextText)).FirstOrDefault(-1);
            if (Has(k)) return k;
            if (waited < 3) return -1;
        }
        // Nothing is known about the next one, or it is gone: take what is in its place now.
        var at = From(due);
        return at >= 0 && (Says(rows[at]) != p.Text || p.Text == "") ? at : -1;
    }

    /// <summary>The finished one may still be on its way out. Clicking while the others move up could hit the wrong one.</summary>
    static bool Leaving(int count, Place p, double waited, Look look, Func<bool> unchanged)
    {
        if (count < p.Count) { p.Leaves = true; return false; }
        if (p.Redo || p.Leaves == false || !unchanged()) return false; // it stays, or it is marked as done
        // The others all left. If this one does not, it was not accepted.
        if (p.Leaves == true) return look.Still = true;
        if (waited < Math.Min(2.5, Store.S.FindTimeoutSec / 2.0)) return true;
        p.Leaves = false;
        return false;
    }

    static string ListKey(List<AutomationElement> rows) => rows.Count > 0 && Parent(rows[0]) is { } l ? KeyOf(l) : "";

    static void Moved(Place p, int turn, int at, int count)
    {
        if (turn == p.Turn + 1) { if (at == p.Index && count < p.Count) p.Leaves = true; else if (at == p.Index + 1 && count == p.Count) p.Leaves = false; }
        p.Turn = turn; p.Index = at; p.Count = count; p.Redo = false;
    }

    static bool InList(AutomationElement root, nint h, Target t, ControlType type, Follow follow, int turn, Place p, double waited, Look look)
    {
        var rows = Rows(root, t, out var seen);
        if (!seen) return false;
        look.Count = rows.Count; look.Window = h;
        int at = t.RowIndex;
        if (follow == Follow.Next)
        {
            if (turn == p.Turn + 1 && Leaving(rows.Count, p, waited, look, () => p.Text != "" && p.Index < rows.Count && Says(rows[p.Index]) == p.Text)) return true;
            at = NextRow(rows, t, type, turn, p, waited);
        }
        else if (at < rows.Count && turn == p.Turn + 1 && p.Text != "" && Says(rows[at]) == p.Text && (p.Key == "" || KeyOf(rows[at]) == p.Key || ListKey(rows) != p.List)) { look.Still = true; return false; }
        if (at < 0 || at >= rows.Count || Inner(rows[at], t, type) is not { } el) { look.Ends = true; return false; }
        look.Found(el, h, () =>
        {
            Moved(p, turn, at, rows.Count);
            p.Key = KeyOf(rows[at]); p.Text = Says(rows[at]); p.List = ListKey(rows); p.NextKey = p.NextText = "";
            for (int j = at + 1; j < rows.Count && j < at + 200; j++) if (Inner(rows[j], t, type) != null) { p.NextKey = KeyOf(rows[j]); p.NextText = Says(rows[j]); break; }
        });
        return true;
    }

    /// <summary>Controls with the same name that are in no real list, such as cards on a web page. They are counted, because there is no row to recognise.</summary>
    static bool AmongTwins(AutomationElement root, nint h, Target t, ControlType type, int turn, Place p, double waited, Look look)
    {
        var all = All(root, type, t.AutomationId, t.AutomationId == "" ? t.Name : "");
        if (all.Count == 0) return false;
        look.Count = all.Count; look.Window = h;
        if (turn == p.Turn + 1 && Leaving(all.Count, p, waited, look, () => true)) return true;
        int at = turn == p.Turn ? p.Index : turn == p.Turn + 1 ? Math.Max(0, p.Index + 1 - Math.Max(0, p.Count - all.Count)) : p.Leaves == true || turn == 0 ? t.Index : t.Index + turn;
        if (at >= all.Count) { look.Ends = true; return false; }
        look.Found(all[at], h, () => Moved(p, turn, at, all.Count));
        return true;
    }

    static Look LookFor(Target t, Follow follow, int turn, Place place, double waited)
    {
        var look = new Look(); AutomationElement? hidden = null; nint hiddenIn = 0;
        if (!Enum.TryParse<ControlType>(t.Type, out var type)) type = ControlType.Unknown;
        var cell = CellOf(t);
        foreach (var h in WindowsFor(t))
        {
            if (FromHandle(h) is not { } root) continue;
            if (look.Window == 0) look.Window = h;
            if (cell != "" && follow == Follow.Next && turn > 0)
            {
                var next = NextCell(cell, turn); bool id = IsCell(t.AutomationId);
                if (All(root, type, id ? next : "", id ? "" : next).FirstOrDefault() is { } c) return look.Found(c, h);
                continue;
            }
            if (cell == "" && follow != Follow.Same && t.RowType != "")
            {
                if (InList(root, h, t, type, follow, turn, place, waited, look)) return look;
                if (turn > 0 || waited < 5) continue;
            }
            else if (cell == "" && follow == Follow.Next && (t.Name != "" || t.AutomationId != ""))
            {
                if (AmongTwins(root, h, t, type, turn, place, waited, look)) return look;
                continue;
            }
            if (type == ControlType.Unknown) { if (ByName(root, t.Name) is { } any) return look.Found(any, h); continue; }
            if (t.AutomationId != "")
            {
                var m = All(root, type, t.AutomationId);
                if (m.Count > 0) return look.Found(m[Math.Min(t.Index, m.Count - 1)], h);
            }
            if (t.Name != "")
            {
                var m = All(root, type, "", t.Name);
                if (m.Count > 0)
                {
                    var e = m[Math.Min(t.Index, m.Count - 1)];
                    if (Shown(e)) return look.Found(e, h);
                    // A closed drop-down lists its options too, but the open list in its own window is the one to click.
                    if (hidden == null) (hidden, hiddenIn) = (e, h);
                    continue;
                }
                // "Ravi Kumar" may be shown as "Ravi Kumar, Sales"; accept it only when exactly one thing fits.
                var near = Scan(root, type).Where(e => e.Name.Contains(t.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (near.Count == 1) return look.Found(near[0].El, h);
                if (near.Count > 1) continue;
                // Names often carry a changing tail such as "Inbox (4)".
                var stem = Regex.Replace(t.Name, @"[\d(].*$", "").Trim();
                if (stem.Length >= 4)
                {
                    var loose = Scan(root, type).Where(e => e.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                    if (loose.Count == 1) return look.Found(loose[0].El, h);
                }
            }
            else if (t.AutomationId == "")
            {
                var m = All(root, type);
                if (t.Index < m.Count) return look.Found(m[t.Index], h);
            }
        }
        if (hidden != null) { look.Found(hidden, hiddenIn); look.Shown = false; }
        return look;
    }

    // ---- waiting for it ----

    static nint _busy; static long _busySince;
    // Looking through a big page for the button takes time, so remember it.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, (AutomationElement? button, long at)> Reloads = new();

    static string ReloadSays(nint h)
    {
        for (int i = 0; i < 2; i++)
        {
            if (!Reloads.TryGetValue(h, out var r) || r.button == null && Environment.TickCount64 - r.at > 10_000)
                Reloads[h] = r = (FromHandle(h) is { } root ? Try<AutomationElement?>(() => root.FindFirstDescendant(cf => cf.ByClassName("ReloadButton")), null) : null, Environment.TickCount64);
            if (r.button == null) return "";
            if (Try<string?>(() => r.button.Properties.FullDescription.ValueOrDefault ?? "", null) is { } says) return says;
            Reloads.TryRemove(h, out _);
        }
        return "";
    }

    /// <summary>True while a browser window is loading a page: its reload button then says "Stop loading this page".</summary>
    public static bool Loading(nint h)
    {
        if (!IsBrowser(Native.ProcessName(Native.Pid(h)))) return false;
        if (!ReloadSays(h).StartsWith("Stop", StringComparison.OrdinalIgnoreCase)) { if (_busy == h) _busy = 0; return false; }
        if (_busy != h) { _busy = h; _busySince = Environment.TickCount64; }
        return Environment.TickCount64 - _busySince < 25_000; // some pages never finish loading; carry on with those
    }

    /// <summary>Waits while the browser window in front is loading.</summary>
    public static async Task Loaded(CancellationToken ct) { while (Loading(Native.GetForegroundWindow())) await Task.Delay(200, ct); }

    /// <summary>The control as it is on the screen right now, without waiting for it.</summary>
    public static AutomationElement? Now(Target t, Follow follow, int turn, Place? place) => LookFor(t, follow, turn, place ?? Place.Shown(t), 0).El;

    public static async Task<(AutomationElement? el, nint window)> Find(Target t, Follow follow, int turn, int timeoutSec, CancellationToken ct, Place? place = null)
    {
        place ??= Place.Shown(t);
        DateTime start = DateTime.UtcNow, calm = start, until = start.AddSeconds(timeoutSec);
        int count = -2; bool launched = false, jumped = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var waited = (DateTime.UtcNow - start).TotalSeconds;
            var look = t.ByPosition ? new Look { Window = WindowsFor(t).FirstOrDefault() } : LookFor(t, follow, turn, place, waited);
            bool steady = look.Count == count;
            if (!steady) { count = look.Count; calm = DateTime.UtcNow; }
            if (look.Window != 0 && Loading(look.Window))
            {
                calm = DateTime.UtcNow;
                if (until < calm.AddSeconds(4)) until = calm.AddSeconds(4);
            }
            else if (t.ByPosition) { if (look.Window != 0) return (null, look.Window); }
            else if (look.El != null)
            {
                // Something that is not visible or greyed out may need a moment: its list is opening, or the last item is still being saved.
                if ((look.Shown || waited > 1.5) && (IsOn(look.El) || waited > 8) && (steady || follow == Follow.Same || t.RowType != "")) { look.Take?.Invoke(); return (look.El, look.Window); }
            }
            // The list is there, it has no such row, and nothing is changing any more: it is finished.
            else if (look.Ends && (DateTime.UtcNow - calm).TotalSeconds > 4) throw new NoMoreItems();
            else if (!jumped && waited > 1 && look.Window != 0 && CellOf(t) != "" && t.Process.Equals("EXCEL", StringComparison.OrdinalIgnoreCase))
            {
                jumped = true;
                await GoToCell(look.Window, follow == Follow.Next && turn > 0 ? NextCell(CellOf(t), turn) : CellOf(t), ct);
            }

            if (!launched && t.Process != "" && WindowsFor(t).Count == 0)
            {
                launched = true;
                if (t.AppId != "") Launcher.Open("shell:AppsFolder\\" + t.AppId);
                else if (System.IO.File.Exists(t.ExePath)) Launcher.Open(t.ExePath);
                until = until.AddSeconds(15);
            }
            if (DateTime.UtcNow > until)
            {
                if (look.Still) { place.Again(); throw new InvalidOperationException("The item I just finished is still in the list, so it may not have been accepted. \"Try again\" does it once more."); }
                if (look.El != null) { look.Take?.Invoke(); return (look.El, look.Window); }
                if (follow != Follow.Same && turn > 0 && look.Window != 0 && CellOf(t) == "") throw new NoMoreItems();
                throw new NotFound(t.ToString());
            }
            await Task.Delay(300, ct);
        }
    }

    /// <summary>Excel only shows the cells that are on the screen, so go to one that is further down.</summary>
    static async Task GoToCell(nint excel, string cell, CancellationToken ct)
    {
        Native.BringToFront(excel);
        Native.Press("Ctrl+G"); await Task.Delay(700, ct);
        Native.TypeText(Regex.Replace(cell, "[^A-Z0-9]", ""), false, ct);
        Native.Press("Enter"); await Task.Delay(500, ct);
    }
}
