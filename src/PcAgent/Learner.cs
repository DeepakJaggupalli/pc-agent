using System.Text;
using System.Text.RegularExpressions;

namespace PcAgent;

/// <summary>Works out what changes from one item to the next.</summary>
public static partial class Learner
{
    [GeneratedRegex(@"\{([^{}]+)\}")] private static partial Regex Slot();

    public static string Fill(string text, IReadOnlyDictionary<string, string> vars) =>
        Slot().Replace(text, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    static bool IsClick(Step s) => s.Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick;

    static string Label(Step s)
    {
        if (s.Target != null && Ui.CellOf(s.Target) is { Length: > 0 } cell) return "Column " + Regex.Replace(cell, "[^A-Z]", "");
        var n = s.Target?.Name ?? "";
        if (n == "" || n == s.Text) n = s.Target?.AutomationId ?? "";
        n = Regex.Replace(n, @"[{}\r\n\t]", " ").Trim(' ', '*', ':', '.');
        n = Regex.Replace(n, @"\s+", " ");
        return n == "" ? "Text" : n.Length > 40 ? n[..40].Trim() : n;
    }

    static string Unique(Routine r, string name)
    {
        var c = name;
        for (int i = 2; r.Columns.Contains(c, StringComparer.OrdinalIgnoreCase); i++) c = $"{name} {i}";
        return c;
    }

    static string AddColumn(Routine r, string label, string example)
    {
        var c = Unique(r, label);
        r.Columns.Add(c); r.Example[c] = example;
        return c;
    }

    /// <summary>An option chosen from a drop-down that was opened by the click before it.</summary>
    static bool IsOption(List<Step> steps, int i) => i > 0 && steps[i].Target is { Name: not "", Type: "ListItem" or "MenuItem" } && IsClick(steps[i - 1]) && steps[i - 1].Target is { Type: "ComboBox", ByPosition: false };
    static void UseColumn(Target t, string column) { t.Name = "{" + column + "}"; t.AutomationId = ""; t.RowType = ""; t.Index = 0; }

    static bool SameList(Target a, Target b) => a.Process == b.Process && a.RowType == b.RowType && a.ListId == b.ListId && a.ListName == b.ListName && a.ListType == b.ListType && a.ListIndex == b.ListIndex;

    /// <summary>One showing: whatever was typed can change each time, and rows are guessed.</summary>
    public static Routine Build(string name, List<Step> shown)
    {
        var r = new Routine { Name = name, Steps = shown.Select(s => s.Copy()).ToList(), Done = 1, Times = 1 };
        for (int i = 0; i < r.Steps.Count; i++)
        {
            var s = r.Steps[i];
            if (s.Kind == StepKind.Type && s.Text != "")
            {
                var label = Label(s);
                var known = r.Example.FirstOrDefault(e => e.Value == s.Text && (s.Text.Length >= 4 || e.Key == label)).Key;
                s.Text = "{" + (known ?? AddColumn(r, label, s.Text)) + "}";
            }
            else if (IsClick(s) && s.Target is { ByPosition: false } t)
            {
                // Picking the thing that was just typed, such as a name in search results.
                var hit = r.Example.Where(e => e.Value.Length >= 4 && t.Name.Contains(e.Value, StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Value.Length).FirstOrDefault().Key;
                if (hit != null) UseColumn(t, hit);
                else if (IsOption(r.Steps, i)) UseColumn(t, AddColumn(r, Label(r.Steps[i - 1]), t.Name));
            }
        }
        // The step that picks the item: a button that every row has, such as "Approve", or else a click on a row.
        var rows = r.Steps.Where(s => IsClick(s) && s.Target is { RowType: not "" }).ToList();
        var first = rows.FirstOrDefault(s => s.Target is { SameInEachRow: true } t && (t.Name != "" || t.Type is "CheckBox" or "Button" or "Hyperlink" or "Image"))
            ?? rows.FirstOrDefault(s => s.Target!.RowType == "DataItem" || r.Columns.Count == 0)
            // A sheet can be filled in with the keyboard alone.
            ?? r.Steps.FirstOrDefault(s => s.Kind == StepKind.Type && s.Target != null && Ui.CellOf(s.Target) != "");
        if (first != null)
            foreach (var s in r.Steps.Where(s => (IsClick(s) || s.Kind == StepKind.Type) && s.Target is { RowType: not "" } t && SameList(t, first.Target!) && t.RowIndex == first.Target!.RowIndex))
                s.Follow = Follow.Next;
        // Cards on a web page are often no real list, but each has the same button.
        else if (r.Columns.Count == 0 && r.Steps.FirstOrDefault(IsClick)?.Target is { ByPosition: false, RowType: "", Count: > 1, Type: "Button" or "Hyperlink" or "CheckBox" or "Image" } card)
            foreach (var s in r.Steps.Where(s => IsClick(s) && s.Target is { RowType: "" } t && t.Count == card.Count && t.Index == card.Index))
                s.Follow = Follow.Next;
        r.Rows.Add(new(r.Example));
        return r;
    }

    /// <summary>A second showing removes the guessing: anything that differed is what changes.</summary>
    public static string Merge(Routine r, List<Step> second)
    {
        var a = r.Steps.Where(s => s.On).ToList();
        if (a.Count != second.Count || a.Where((s, i) => s.Kind != second[i].Kind).Any())
            return $"The second time had different steps ({second.Count} instead of {a.Count}), so I kept what I learned first. Show it again in the same order if you want me to compare.";
        var row = new Dictionary<string, string>(r.Example);
        int next = 0;
        for (int i = 0; i < a.Count; i++)
        {
            var s = a[i]; var b = second[i];
            if (s.Kind == StepKind.Type)
            {
                var was = Fill(s.Text, r.Example);
                var col = Slot().Match(s.Text) is { Success: true } m && r.Columns.Contains(m.Groups[1].Value) ? m.Groups[1].Value : null;
                if (was == b.Text)
                {
                    bool shared = col != null && r.Steps.Any(o => o != s && (o.Text.Contains("{" + col + "}") || o.Target?.Name.Contains("{" + col + "}") == true));
                    if (col != null && !shared) { s.Text = was; r.Columns.Remove(col); r.Example.Remove(col); row.Remove(col); }
                }
                else if (col != null) row[col] = b.Text;
                else { col = AddColumn(r, Label(s), was); s.Text = "{" + col + "}"; row[col] = b.Text; }
                // A cell of a sheet, or a box in each row of a list.
                if (s.Target is { RowType: not "" } box && b.Target is { RowType: not "" } box2)
                {
                    if (Ui.CellOf(box) is { Length: > 0 } cell) s.Follow = Ui.NextCell(cell, 1) == Ui.CellOf(box2) ? Follow.Next : Follow.Same;
                    else if (SameList(box, box2) && box2.RowIndex == box.RowIndex + 1) { s.Follow = Follow.Next; Second(box, box2); }
                }
                continue;
            }
            if (!IsClick(s) || s.Target is not { ByPosition: false } t || b.Target is not { ByPosition: false } u) continue;
            var name = Fill(t.Name, r.Example);
            if (t.Name != name)
            {
                // Already tied to a column. A typed value has its second example by now; a picked option gets it here.
                var from = Slot().Match(t.Name).Groups[1].Value;
                if (!r.Columns.Contains(from) || r.Steps.Any(o => o.Kind == StepKind.Type && o.Text.Contains("{" + from + "}"))) continue;
                if (u.Name != name) row[from] = u.Name;
                else if (r.Steps.Count(o => o.Target?.Name.Contains("{" + from + "}") == true) == 1) { t.Name = name; r.Columns.Remove(from); r.Example.Remove(from); row.Remove(from); }
                continue;
            }
            string cellA = Ui.IsCell(t.AutomationId) ? t.AutomationId : Ui.IsCell(t.Name) ? t.Name : "", cellB = Ui.IsCell(u.AutomationId) ? u.AutomationId : u.Name;
            if (cellA != "" && Ui.IsCell(cellB)) { s.Follow = Ui.NextCell(cellA, 1) == cellB ? Follow.Next : Follow.Same; if (s.Follow == Follow.Next) next++; continue; }
            if (t.RowType != "" && SameList(t, u) && t.IsRow == u.IsRow)
            {
                Second(t, u);
                if (u.RowIndex == t.RowIndex + 1 && (!t.IsRow || name != u.Name)) { s.Follow = Follow.Next; next++; continue; }
                if (u.RowIndex == t.RowIndex) { s.Follow = u.RowText == t.RowText && (t.IsRow || !t.SameInEachRow) ? Follow.Same : Follow.SamePlace; if (s.Follow == Follow.SamePlace) next++; continue; }
            }
            if (name == u.Name)
            {
                // One further, or the same place while there is one less: the finished one has left.
                s.Follow = u.Index == t.Index + 1 || u.Index == t.Index && t.Count > 1 && u.Count == t.Count - 1 ? Follow.Next : Follow.Same;
                Second(t, u);
                if (s.Follow == Follow.Next) next++;
            }
            else if (t.AutomationId != "" && t.AutomationId == u.AutomationId) s.Follow = Follow.Same;
            else
            {
                // A different choice each time, for example another option in a menu.
                var c = AddColumn(r, "Choice", name);
                UseColumn(t, c);
                row[c] = u.Name; s.Follow = Follow.Same;
            }
        }
        foreach (var c in r.Columns) row.TryAdd(c, r.Example[c]);
        r.Rows = [new(r.Example), row];
        r.Done = 2;
        var parts = new List<string>();
        if (r.Columns.Count > 0) parts.Add($"{string.Join(", ", r.Columns)} change{(r.Columns.Count == 1 ? "s" : "")} each time");
        if (next > 0) parts.Add($"{next} click{(next == 1 ? "" : "s")} move{(next == 1 ? "s" : "")} to the next item");
        return parts.Count == 0 ? "Both times were exactly the same, so I will simply repeat it." : "Got it: " + string.Join(", and ", parts) + ".";
    }

    /// <summary>The next item comes after the one shown last.</summary>
    static void Second(Target t, Target u)
    {
        t.Place = Place.Shown(u); t.Place.Turn = 1;
        bool row = t.RowType != "";
        int moved = row ? u.RowIndex - t.RowIndex : u.Index - t.Index;
        if (moved == 1) t.Place.Leaves = false;
        else if (moved == 0 && (row ? u.RowText != t.RowText : u.Count < t.Count)) t.Place.Leaves = true;
    }

    /// <summary>Splits text copied from Excel, or comma separated lines.</summary>
    public static List<List<string>> Table(string text, int columns)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        char cut = text.Contains('\t') ? '\t' : columns == 1 ? '\0' : ',';
        var rows = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
        void EndCell() { row.Add(cell.ToString().Trim()); cell.Clear(); }
        void EndRow() { EndCell(); if (row.Any(c => c != "")) rows.Add(row); row = []; }
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted) { if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quoted = false; } else cell.Append(c); }
            else if (c == '"' && cell.Length == 0 && cut != '\0') quoted = true;
            else if (c == cut && cut != '\0') EndCell();
            else if (c == '\n') EndRow();
            else cell.Append(c);
        }
        EndRow();
        return rows;
    }

    public static int AddRows(Routine r, string text)
    {
        var table = Table(text, r.Columns.Count);
        if (table.Count == 0 || r.Columns.Count == 0) return 0;
        var order = r.Columns.ToList();
        if (table[0].Any(h => r.Columns.Contains(h, StringComparer.OrdinalIgnoreCase)))
        {
            order = table[0].Select(h => r.Columns.FirstOrDefault(c => c.Equals(h, StringComparison.OrdinalIgnoreCase)) ?? "").ToList();
            table.RemoveAt(0);
        }
        foreach (var line in table)
        {
            var d = r.Columns.ToDictionary(c => c, _ => "");
            for (int i = 0; i < line.Count && i < order.Count; i++) if (order[i] != "") d[order[i]] = line[i];
            r.Rows.Add(d);
        }
        return table.Count;
    }
}
