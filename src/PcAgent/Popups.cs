using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PcAgent;

/// <summary>Small building blocks shared by the pop-ups.</summary>
static class Make
{
    public static TextBlock Text(string s, double size = 14, bool bold = false, bool dim = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        if (dim) t.Opacity = 0.72;
        return t;
    }

    public static Button Button(string s, Action click, bool main = false)
    {
        var b = new Button { Content = s, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6), MinWidth = 76 };
        if (main) b.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A borderless card that floats above other windows and does not take the keyboard.</summary>
    public static Window Card(UIElement content, double width)
    {
        var card = new Border { Child = content, CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 12, 8), Margin = new Thickness(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        return new Window
        {
            Content = card, Width = width, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Title = "PC Agent"
        };
    }

    static readonly List<Window> Shown = [];
    public static void ShowInCorner(Window w)
    {
        void Place()
        {
            var y = SystemParameters.WorkArea.Bottom - 6;
            foreach (var s in Shown) { y -= s.ActualHeight; s.Left = SystemParameters.WorkArea.Right - s.ActualWidth - 6; s.Top = Math.Max(0, y); }
        }
        Shown.Add(w);
        w.SizeChanged += (_, _) => Place();
        w.Closed += (_, _) => { Shown.Remove(w); Place(); };
        w.Left = SystemParameters.WorkArea.Right - w.Width - 6; w.Top = SystemParameters.WorkArea.Bottom - 160;
        w.Show();
        Place();
    }
}

/// <summary>All questions and notifications.</summary>
public class Dialogs : IAsk
{
    static Dispatcher D => Application.Current.Dispatcher;

    public Task<int> Choose(string title, string text, params string[] options) => D.Invoke(() =>
    {
        var done = new TaskCompletionSource<int>();
        var w = Question(title, text, null, options, i => done.TrySetResult(i));
        w.Closed += (_, _) => done.TrySetResult(-1);
        Show(w);
        return done.Task;
    });

    public Task<string?> Text(string title, string text) => D.Invoke(() =>
    {
        var done = new TaskCompletionSource<string?>();
        var box = new TextBox { MinWidth = 380, AcceptsReturn = false, FontSize = 14 };
        Window w = null!;
        w = Question(title, text, box, ["OK", "Cancel"], i => done.TrySetResult(i == 0 ? box.Text : null));
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { done.TrySetResult(box.Text); w.Close(); } };
        w.Closed += (_, _) => done.TrySetResult(null);
        Show(w); box.Focus();
        return done.Task;
    });

    static void Show(Window w)
    {
        void Stop() => D.BeginInvoke(w.Close);
        Engine.OnStop += Stop;
        w.Closed += (_, _) => Engine.OnStop -= Stop;
        w.Show(); w.Activate();
    }

    public static Window Question(string title, string text, UIElement? extra, string[] options, Action<int> pick)
    {
        var p = new StackPanel { Margin = new Thickness(24, 20, 16, 14) };
        var head = Make.Text(title, 19, true); head.Margin = new Thickness(0, 0, 0, 8);
        p.Children.Add(head);
        p.Children.Add(new ScrollViewer { Content = Make.Text(text), MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 16) });
        if (extra != null) { p.Children.Add(extra); ((FrameworkElement)extra).Margin = new Thickness(0, 0, 8, 16); }
        var w = new Window { Title = "PC Agent", Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, MinWidth = 420, MaxWidth = 600, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        bool stack = options.Length > 4 || options.Sum(o => o.Length) > 60;
        Panel row = stack ? new StackPanel() : new WrapPanel();
        for (int i = 0; i < options.Length; i++)
        {
            int n = i;
            var b = Make.Button(options[i], () => { pick(n); w.Close(); }, i == 0);
            if (stack) { b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left; }
            row.Children.Add(b);
        }
        p.Children.Add(row);
        w.Content = p;
        return w;
    }

    public void Tell(string title, string text) => D.BeginInvoke(() =>
    {
        Store.Log($"{title}: {text}");
        if (!Store.S.Popups) return;
        Make.ShowInCorner(Note(title, text));
    });

    public static Window Note(string title, string text)
    {
        var p = new StackPanel();
        p.Children.Add(Make.Text(title, 15, true));
        var body = Make.Text(text.Length > 400 ? text[..400] + "..." : text); body.Margin = new Thickness(0, 4, 0, 10);
        p.Children.Add(body);
        var w = Make.Card(p, 370);
        w.MouseLeftButtonUp += (_, _) => w.Close();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        t.Tick += (_, _) => { if (!w.IsMouseOver) { t.Stop(); w.Close(); } };
        w.Loaded += (_, _) => t.Start();
        return w;
    }

    /// <summary>Someone wrote: offer to read it out, answer it or leave it.</summary>
    public static void Message(Reply r)
    {
        if (Store.S.ReadAloud) Voice.Say(r.Text == "" ? $"{r.From} sent you a message" : $"{r.From} says: {r.Text}");
        if (Store.S.Popups) Make.ShowInCorner(MessageCard(r));
    }

    static async void ReadOut(Reply r, Window w)
    {
        if (r.Text != "") { Voice.Say($"{r.From} says: {r.Text}"); return; }
        w.Close();
        var text = "";
        if (!await Engine.Run($"Read the message from {r.From}", async ct => text = await Hub.Teams.Latest(r.From, ct))) { Hub.Ask.Tell("Busy", "I am still busy with another job."); return; }
        if (text == "") return;
        Voice.Say($"{r.From} says: {text}");
        Make.ShowInCorner(MessageCard(r with { Text = text }));
    }

    public static Window MessageCard(Reply r)
    {
        var p = new StackPanel();
        Window w = null!;
        p.Children.Add(Make.Text(r.From, 15, true));
        p.Children.Add(Make.Text(r.App, 12, false, true));
        var body = Make.Text(r.Text == "" ? "Sent you a message. Read out opens the chat in Teams and reads it to you." : r.Text.Length > 600 ? r.Text[..600] + "..." : r.Text); body.Margin = new Thickness(0, 6, 0, 12);
        p.Children.Add(body);
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 160, Margin = new Thickness(0, 0, 8, 8) };
        var send = new WrapPanel(); var first = new WrapPanel();
        var write = new StackPanel { Visibility = Visibility.Collapsed };
        write.Children.Add(box); write.Children.Add(send);
        first.Children.Add(Make.Button("Read out", () => ReadOut(r, w), !r.CanReply));
        if (r.CanReply) first.Children.Add(Make.Button("Reply", () => { first.Visibility = Visibility.Collapsed; write.Visibility = Visibility.Visible; w.Activate(); box.Focus(); }, true));
        first.Children.Add(Make.Button("Ignore", () => w.Close()));
        send.Children.Add(Make.Button("Send", async () =>
        {
            var text = box.Text.Trim();
            if (text == "") return;
            w.Close();
            // The person was chosen and the words were typed by the user just now, so there is no second question.
            var ok = await Engine.Run($"Reply to {r.From}", async ct => { var chat = await Hub.Teams.Send(r.From, text, false, ct); Hub.Ask.Tell("Reply sent", $"To {chat}: {text}"); });
            if (!ok) Hub.Ask.Tell("Not sent", $"I'm busy with another job. Your reply to {r.From} was: {text}");
        }, true));
        send.Children.Add(Make.Button("Speak it", async () =>
        {
            try { var said = await Voice.Listen(); if (said != null) box.Text = (box.Text + " " + said).Trim(); }
            catch (Exception e) when (e is InvalidOperationException) { Hub.Ask.Tell("I could not listen", e.Message); }
        }));
        send.Children.Add(Make.Button("Cancel", () => w.Close()));
        p.Children.Add(first); p.Children.Add(write);
        w = Make.Card(p, 390);
        return w;
    }

    /// <summary>Gives the user a chance to stop a scheduled job. True means go ahead.</summary>
    public static Task<bool> Countdown(string title, string text, int seconds)
    {
        var done = new TaskCompletionSource<bool>();
        var p = new StackPanel(); Window w = null!;
        p.Children.Add(Make.Text(title, 15, true));
        var left = Make.Text(""); left.Margin = new Thickness(0, 4, 0, 10); p.Children.Add(left);
        var row = new WrapPanel();
        row.Children.Add(Make.Button("Start now", () => { done.TrySetResult(true); w.Close(); }, true));
        row.Children.Add(Make.Button("Skip today", () => { done.TrySetResult(false); w.Close(); }));
        p.Children.Add(row);
        w = Make.Card(p, 370);
        void Tick() => left.Text = $"{text} Starting in {seconds} seconds.";
        Tick();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { seconds--; Tick(); if (seconds <= 0) { done.TrySetResult(true); w.Close(); } };
        w.Closed += (_, _) => { t.Stop(); done.TrySetResult(false); };
        t.Start();
        Make.ShowInCorner(w);
        return done.Task;
    }
}

/// <summary>The thin strip shown while working or learning. It moves away when it covers something.</summary>
public class Bar
{
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(nint h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(nint h, uint a);

    readonly Window _w;
    readonly TextBlock _text = Make.Text("");
    readonly Button _a, _b;
    Action? _onA, _onB;
    bool _bottom, _teaching;
    public Window Window => _w;

    public Bar()
    {
        var row = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _a = Make.Button("Pause", () => _onA?.Invoke()); _b = Make.Button("Stop", () => _onB?.Invoke(), true);
        buttons.Children.Add(_a); buttons.Children.Add(_b);
        DockPanel.SetDock(buttons, Dock.Right);
        _text.VerticalAlignment = VerticalAlignment.Center; _text.Margin = new Thickness(0, 0, 14, 8); _text.TextWrapping = TextWrapping.NoWrap; _text.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(buttons); row.Children.Add(_text);
        _w = Make.Card(row, 620);
        _w.Title = "PC Agent status";
        _w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(_w).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000); // clicking it must not take the keyboard away from the app being used
            SetWindowDisplayAffinity(h, 0x11);                          // keep it out of the pictures sent to the AI
        };
        Engine.OnStatus += s => On(() => _text.Text = s);
        Engine.OnChange += () => On(Refresh);
        Ui.InTheWay = (x, y) => _w.Dispatcher.Invoke(() =>
        {
            if (!_w.IsVisible || !Native.GetWindowRect(new WindowInteropHelper(_w).Handle, out var r) || x < r.Left - 3 || x > r.Right + 3 || y < r.Top - 3 || y > r.Bottom + 3) return false;
            _bottom = !_bottom; Place();
            return true;
        });
    }

    void On(Action a) => _w.Dispatcher.BeginInvoke(a);

    void Refresh()
    {
        if (_teaching) return;
        if (!Engine.Busy || !Store.S.ShowBar) { _w.Hide(); return; }
        _a.Content = "Pause"; _b.Content = "Stop";
        _onA = () => { Engine.Paused = !Engine.Paused; _a.Content = Engine.Paused ? "Carry on" : "Pause"; };
        _onB = Engine.Stop;
        _bottom = false;
        _w.Show(); Place();
    }

    public void Teach(string text, Action done, Action cancel)
    {
        _teaching = true;
        _a.Content = "Cancel"; _b.Content = "Done"; _text.Text = text;
        _onA = () => { EndTeach(); cancel(); }; _onB = () => { EndTeach(); done(); };
        _w.Show(); Place();
    }
    public void Say(string s) => On(() => _text.Text = s);
    void EndTeach() { _teaching = false; _w.Hide(); }

    void Place()
    {
        _w.UpdateLayout();
        var a = SystemParameters.WorkArea;
        _w.Left = a.Left + (a.Width - _w.Width) / 2;
        _w.Top = _bottom ? a.Bottom - _w.ActualHeight : a.Top;
    }
}
