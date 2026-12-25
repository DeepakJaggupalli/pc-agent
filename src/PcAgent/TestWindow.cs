using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace PcAgent;

/// <summary>Practice windows for the automatic tests. Never shown in normal use.</summary>
public class TestWindow : Window
{
    readonly string _log;
    void Note(string s) => File.AppendAllText(_log, s + "\n");

    public TestWindow(string mode, string log)
    {
        _log = log;
        Left = 170; Top = 0; Width = 640; Height = 560; WindowStartupLocation = WindowStartupLocation.Manual;
        if (mode is "form" or "practice") Form(mode == "practice"); else if (mode == "teams") Teams(); else if (mode == "popup") Popup(); else if (mode.StartsWith("message")) Message(mode.Split(' ')); else List(mode);
    }

    static T Named<T>(T c, string name, string id = "") where T : FrameworkElement
    {
        AutomationProperties.SetName(c, name);
        if (id != "") AutomationProperties.SetAutomationId(c, id);
        c.Margin = new Thickness(0, 0, 0, 10);
        return c;
    }

    void Form(bool practice)
    {
        Title = practice ? "Practice form" : "Order form";
        if (practice) { Top = 110; Height = 420; }
        var p = new StackPanel { Margin = new Thickness(16) };
        var name = Named(new TextBox(), "Full name", "fullName"); var amount = Named(new TextBox(), "Amount", "amount"); var pin = Named(new PasswordBox(), "PIN", "pin");
        var save = Named(new Button { Content = "Save entry" }, "Save entry"); var del = Named(new Button { Content = "Delete all" }, "Delete all");
        var list = Named(new ListBox { Height = 140 }, "Saved");
        save.Click += (_, _) => { Note($"{name.Text}|{amount.Text}"); list.Items.Add($"{name.Text}, {amount.Text}"); name.Clear(); amount.Clear(); };
        del.Click += (_, _) => Note("DELETED");
        foreach (var (l, c) in new (string, FrameworkElement)[] { ("Full name", name), ("Amount", amount), ("PIN", pin), ("", save), ("", del), ("", list) }) { if (practice && (c == pin || c == del || l == "PIN")) continue; if (l != "") p.Children.Add(new TextBlock { Text = l }); p.Children.Add(c); }
        Content = p;
    }

    void List(string mode)
    {
        Title = "Task list";
        var list = Named(new ListBox(), "Invoices", "invoices");
        for (int i = 1; i <= 6; i++)
        {
            var name = $"Invoice {i}";
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var b = Named(new Button { Content = "Approve" }, "Approve");
            row.Children.Add(new TextBlock { Text = name, Width = 200, VerticalAlignment = VerticalAlignment.Center }); row.Children.Add(b);
            var item = Named(new ListBoxItem { Content = row }, name);
            b.Click += async (_, _) => { Note(name); if (mode == "list") { b.Content = "Approved"; return; } if (mode == "slow") await Task.Delay(1200); list.Items.Remove(item); };
            list.Items.Add(item);
        }
        Content = list;
    }

    /// <summary>A stand-in for the small pop-up Teams shows for a new message.</summary>
    void Popup()
    {
        Title = "Microsoft Teams"; Width = 380; Height = 170; Left = 900; Top = 500; WindowStyle = WindowStyle.None;
        var p = new StackPanel { Margin = new Thickness(12) };
        foreach (var t in new[] { "Microsoft Teams", "Asha Rao", "Are you free now?" }) p.Children.Add(new TextBlock { Text = t });
        p.Children.Add(Named(new Button { Content = "Dismiss" }, "Dismiss"));
        Content = p;
    }

    /// <summary>Lies over everything for some seconds, like the messages of chat apps. The mode also says where.</summary>
    void Message(string[] at)
    {
        Title = "New message"; Width = 360; Height = 110; Left = double.Parse(at[1]); Top = double.Parse(at[2]);
        WindowStyle = WindowStyle.None; Topmost = true; ShowActivated = false; ShowInTaskbar = false;
        var open = Named(new Button { Content = "Meena Iyer: are you coming?" }, "Open message"); open.Click += (_, _) => Note("OPENED"); Content = open;
        var gone = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) }; gone.Tick += (_, _) => Close(); gone.Start();
    }

    /// <summary>A stand-in for Teams with the same control names, so nothing is sent to anybody.</summary>
    void Teams()
    {
        Width = 760; Height = 600;
        var root = new DockPanel { Margin = new Thickness(8) };
        var search = Named(new TextBox(), "Search (Ctrl+E)", "ms-searchux-input"); DockPanel.SetDock(search, Dock.Top); root.Children.Add(search);
        var found = Named(new ListBox { Height = 70 }, "Results"); DockPanel.SetDock(found, Dock.Top); root.Children.Add(found);
        var tree = Named(new TreeView { Width = 230 }, "Chats list"); DockPanel.SetDock(tree, Dock.Left); root.Children.Add(tree);
        var bottom = new DockPanel(); DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        var send = Named(new Button { Content = "Send", Width = 90 }, "Send"); DockPanel.SetDock(send, Dock.Right); bottom.Children.Add(send);
        var compose = Named(new TextBox { AcceptsReturn = true }, "Type a message", "new-message-1"); bottom.Children.Add(compose);
        var pane = new StackPanel(); root.Children.Add(pane);
        int n = 100; string open = "";
        void Say(bool mine, string text)
        {
            n++;
            pane.Children.Add(new Fake("message-body-" + n, mine ? "fui-ChatMyMessage__body x" : "fui-ChatMessage__body x") { Content = new Fake("content-" + n, "x") { Content = new TextBlock { Text = text } } });
        }
        void Go(string name) { open = name; Title = $"Chat | {name} | Microsoft Teams"; pane.Children.Clear(); Say(false, "Old message"); compose.Text = name == "Ravi Kumar" ? "half written" : ""; }
        void Row(string name, string prefix, string status)
        {
            var i = Named(new TreeViewItem { Header = new TextBlock { Text = name } }, $"{prefix} {name} {status}".Trim());
            i.PreviewMouseLeftButtonUp += (_, _) => Go(name);
            tree.Items.Add(i);
        }
        Row("Asha Rao", "Chat", "Available"); Row("Ravi Kumar", "Chat", "Away"); Row("Ravi Shah", "Chat", "Offline"); Row("Asha Team", "Group chat", "");
        search.TextChanged += (_, _) =>
        {
            found.Items.Clear();
            if (search.Text.Length > 2 && "meera iyer".StartsWith(search.Text.ToLowerInvariant()))
            {
                var i = Named(new ListBoxItem { Content = "Meera Iyer" }, "Meera Iyer, Sales");
                i.PreviewMouseLeftButtonUp += (_, _) => Go("Meera Iyer");
                found.Items.Add(i);
            }
        };
        send.Click += async (_, _) =>
        {
            var to = open; Note($"SENT {to}: {compose.Text}"); Say(true, compose.Text); compose.Clear();
            if (to == "Asha Rao") { await Task.Delay(2500); if (open == to) Say(false, "Sure, see you at 5"); }
            if (to == "Ravi Shah") { for (int i = 0; i < 80 && open == to; i++) await Task.Delay(300); if (open != to) AutomationProperties.SetName((TreeViewItem)tree.Items[2]!, "Unread message Chat Ravi Shah Offline"); }
        };
        Go("Asha Team");
        Content = root;
    }

    sealed class Fake(string id, string cls) : ContentControl
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, id, cls);
        sealed class Peer(Fake f, string id, string cls) : FrameworkElementAutomationPeer(f)
        {
            protected override string GetAutomationIdCore() => id;
            protected override string GetClassNameCore() => cls;
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
            protected override bool IsControlElementCore() => true;
            protected override bool IsContentElementCore() => true;
        }
    }
}
