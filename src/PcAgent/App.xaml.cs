using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PcAgent;

public partial class App : Application
{
    Mutex? _one;
    EventWaitHandle? _show;
    Forms.NotifyIcon? _tray;
    HwndSource? _keys;
    MainWindow? _main;
    public static Bar TheBar { get; set; } = null!;
    bool _locked, _told;
    readonly CancellationTokenSource _life = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var a = e.Args;
        if (a.Length > 2 && a[0] == "--testwindow") { ShutdownMode = ShutdownMode.OnLastWindowClose; new TestWindow(a[1], a[2]).Show(); return; }
        if (a.Length > 1 && a[0] == "--selftest") { Shutdown(await SelfTest.Run(a[1], a.Length > 2 ? a[2] : "")); return; }

        if (a.Length > 1 && a[0] == "--check") { Store.Load(); System.IO.File.WriteAllLines(a[1], (await Task.Run(Doctor.Run)).Select(x => (x.ok ? "OK     " : "LOOK   ") + x.text)); Shutdown(); return; }

        _one = new Mutex(true, "PcAgent.One", out var isNew);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, "PcAgent.Show");
        if (!isNew) { _show.Set(); Shutdown(); return; }

        DispatcherUnhandledException += (_, x) => { x.Handled = true; Store.Log("Problem: " + x.Exception); Hub.Ask?.Tell("Something went wrong", x.Exception.Message); };
        Store.Load();
        Hub.Setup(new Dialogs());
        TheBar = new Bar();
        MainWindow = _main = new MainWindow();
        _main.Closing += (_, c) =>
        {
            c.Cancel = true; _main.Hide(); Store.Save();
            if (!_told) { _told = true; Hub.Ask.Tell("I'm still here", "I keep watching for replies. Right-click my icon near the clock to close me."); }
        };

        _tray = new Forms.NotifyIcon { Text = "PC Agent", Visible = true, Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) };
        _tray.DoubleClick += (_, _) => Open();
        _tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        _tray.ContextMenuStrip.Items.Add("Open", null, (_, _) => Open());
        _tray.ContextMenuStrip.Items.Add("Open my things", null, async (_, _) => await OpenThings());
        _tray.ContextMenuStrip.Items.Add("Stop what you are doing", null, (_, _) => Engine.Stop());
        _tray.ContextMenuStrip.Items.Add("Close PC Agent", null, (_, _) => Quit());

        _keys = new HwndSource(new HwndSourceParameters("PC Agent keys") { Width = 0, Height = 0, WindowStyle = 0 });
        _keys.AddHook((nint h, int msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == 0x312)
            {
                handled = true;
                if (w == 1) { Engine.Stop(); Voice.Hush(); }
                else if (w == 2) Open();
                else if (w == 3) { Open(); _main.Talk(); }
            }
            return 0;
        });
        SetKeys();

        SystemEvents.SessionSwitch += (_, s) => _locked = s.Reason == SessionSwitchReason.SessionLock || s.Reason != SessionSwitchReason.SessionUnlock && _locked;
        Hub.Watcher.Got += r => Dispatcher.BeginInvoke(() => Dialogs.Message(r));
        _ = Task.Run(() => Hub.Watcher.Loop(_life.Token));
        _ = Task.Run(() => { try { Launcher.Apps(); _ = Ui.Uia; } catch (Exception x) { Store.Log("Could not list the apps: " + x.Message); } });
        new Thread(() => { while (_show.WaitOne()) Dispatcher.BeginInvoke(Open); }) { IsBackground = true }.Start();

        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        clock.Tick += async (_, _) => await Clock();
        clock.Start();

        if (a.Contains("--startup"))
        {
            if (Store.S.OpenThingsAtStart && Store.Data.Startup.Count > 0) { await Task.Delay(4000); await OpenThings(); }
        }
        else Open();
    }

    void Open()
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    static Task OpenThings() => Engine.Run("Open my things", ct => Workspace.Restore(Store.Data.Startup, ct));

    /// <summary>Applies the shortcut keys from Settings. Returns a message for any that could not be used.</summary>
    public string SetKeys()
    {
        var bad = new List<string>();
        if (_keys == null) return "";
        int id = 1;
        foreach (var k in new[] { Store.S.StopKey, Store.S.OpenKey, Store.S.TalkKey })
        {
            Native.UnregisterHotKey(_keys.Handle, id);
            try { if (k.Trim() != "") { var (mod, vk) = Native.Hotkey(k); if (!Native.RegisterHotKey(_keys.Handle, id, mod, vk)) bad.Add($"{k} is already used by another app"); } }
            catch (ArgumentException e) { bad.Add($"{k}: {e.Message}"); }
            id++;
        }
        if (bad.Count > 0) Store.Log("Shortcuts: " + string.Join("; ", bad));
        return string.Join("\n", bad);
    }

    async Task Clock()
    {
        if (!Store.S.Schedules || _locked || Engine.Busy) return;
        var now = DateTime.Now;
        foreach (var s in Store.Data.Schedule.Where(s => s.On).ToList())
        {
            if (!TimeSpan.TryParse(s.Time, out var at) || s.LastRun == now.ToString("yyyy-MM-dd")) continue;
            if (!s.Days.Contains(now.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)) continue;
            var late = now.TimeOfDay - at;
            if (late < TimeSpan.Zero || late > TimeSpan.FromHours(1)) continue;
            s.LastRun = now.ToString("yyyy-MM-dd"); Store.Save();
            var r = Store.Data.Routines.FirstOrDefault(r => r.Name == s.Routine);
            if (r == null) { Store.Log($"Schedule: there is no routine called {s.Routine}"); continue; }
            if (!await Dialogs.Countdown($"Starting \"{r.Name}\"", "I will use the mouse and keyboard.", 15)) { Store.Log($"Schedule: you skipped {r.Name}"); continue; }
            await Hub.RunRoutine(r, 0, true);
            return;
        }
    }

    void Quit()
    {
        Engine.Stop(); _life.Cancel(); Store.Save();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }
}
