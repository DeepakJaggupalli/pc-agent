using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using Microsoft.Win32;

namespace PcAgent;

/// <summary>Opens apps by their Start menu name, plus files, folders and websites.</summary>
public static class Launcher
{
    public record App(string Name, string Id);
    static List<App>? _apps;

    static readonly Dictionary<string, string> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome", ["teams"] = "Microsoft Teams", ["edge"] = "Microsoft Edge", ["vs code"] = "Visual Studio Code", ["vscode"] = "Visual Studio Code",
        ["explorer"] = "File Explorer", ["files"] = "File Explorer", ["whatsapp"] = "WhatsApp", ["store"] = "Microsoft Store"
    };
    static readonly HashSet<string> Schemes = new(StringComparer.OrdinalIgnoreCase) { "ms-teams", "msteams", "ms-settings", "mailto", "whatsapp" };

    /// <summary>Windows' own shell objects need a classic single-threaded caller.</summary>
    public static T Sta<T>(Func<T> f)
    {
        T r = default!; Exception? ex = null;
        var t = new Thread(() => { try { r = f(); } catch (Exception e) { ex = e; } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return ex == null ? r : throw new InvalidOperationException(ex.Message, ex);
    }

    public static List<App> Apps(bool refresh = false)
    {
        if (_apps != null && !refresh) return _apps;
        return _apps = Sta(() =>
        {
            var list = new List<App>();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic i in shell.NameSpace("shell:AppsFolder").Items()) list.Add(new App((string)i.Name, (string)i.Path));
            return list;
        });
    }

    public static App? FindApp(string name)
    {
        name = name.Trim().Trim('"', '.', ' ');
        if (name.Length < 2) return null;
        if (Short.TryGetValue(name, out var full)) name = full;
        var apps = Apps();
        return apps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? apps.Where(a => a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Name.Length).FirstOrDefault()
            ?? apps.Where(a => Regex.IsMatch(a.Name, $@"\b{Regex.Escape(name)}\b", RegexOptions.IgnoreCase) && !a.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Name.Length).FirstOrDefault();
    }

    public static bool LooksLikeSite(string s) => Regex.IsMatch(s, @"^(https?://\S+|(www\.)?[\w-]+(\.[\w-]+)*\.(com|org|net|in|io|ai|dev|app|edu|gov|co|info|me|tv)(/\S*)?)$", RegexOptions.IgnoreCase);

    public static void Open(string what)
    {
        what = what.Trim().Trim('"');
        if (what == "") throw new InvalidOperationException("There is nothing to open.");
        if (what.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)) { Start("explorer.exe", what); return; }
        if (File.Exists(what) || Directory.Exists(what)) { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(what) ?? "" })?.Dispose(); return; }
        if (LooksLikeSite(what)) { OpenUrl(what); return; }
        var colon = what.IndexOf(':');
        if (colon > 1 && Schemes.Contains(what[..colon])) { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose(); return; }
        var app = FindApp(what) ?? throw new NotFound($"an app, file or website called \"{what}\"");
        Start("explorer.exe", "shell:AppsFolder\\" + app.Id);
    }

    /// <param name="browser">"chrome", "msedge" or "brave". Leave it out to use the one from Settings.</param>
    public static void OpenUrl(string url, string browser = "", bool newWindow = false)
    {
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw new InvalidOperationException($"\"{url}\" is not a website address.");
        var exe = browser != "" ? BrowserPath(browser) : Store.S.Browser.Equals("Chrome", StringComparison.OrdinalIgnoreCase) ? ChromePath() : null;
        if (exe == null) Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        else if (newWindow) Start(exe, "--new-window", u.AbsoluteUri);
        else Start(exe, u.AbsoluteUri);
    }

    public static string? ChromePath() => BrowserPath("chrome");

    static string? BrowserPath(string process)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var k = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{process}.exe");
            if ((k?.GetValue(null) as string)?.Trim((char)34) is { } p && File.Exists(p)) return p;
        }
        return null;
    }

    static void Start(string exe, params string[] args)
    {
        var i = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) i.ArgumentList.Add(a);
        Process.Start(i)?.Dispose();
    }
}

/// <summary>Remembers what is open now, and opens it again after sign-in.</summary>
public static class Workspace
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void StartWithWindows(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("PcAgent", $"\"{Environment.ProcessPath}\" --startup");
        else k.DeleteValue("PcAgent", false);
    }

    public static List<StartupItem> Capture()
    {
        var folders = Launcher.Sta(() =>
        {
            var d = new Dictionary<long, string>();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic w in shell.Windows())
                try { d[(long)w.HWND] = new Uri((string)w.LocationURL).LocalPath; }
                catch (Exception e) when (e is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UriFormatException or System.Runtime.InteropServices.COMException) { }
            return d;
        });
        var list = new List<StartupItem>();
        foreach (var h in Native.Windows())
        {
            var title = Native.Title(h);
            var pid = Native.Pid(h);
            if (title == "" || pid == Environment.ProcessId || !Native.IsAppWindow(h)) continue;
            var proc = Native.ProcessName(pid);
            if (Native.Class(h) is "Progman" or "Shell_TrayWnd" or "WorkerW" || proc is "TextInputHost" or "ShellExperienceHost" or "SearchHost" or "StartMenuExperienceHost") continue;
            var (exe, appId) = Native.ProcessFile(pid);
            string open;
            if (proc.Equals("explorer", StringComparison.OrdinalIgnoreCase)) { if (!folders.TryGetValue(h, out var f)) continue; open = f; }
            else if (proc == "ApplicationFrameHost") { var a = Launcher.FindApp(title.Split(" - ")[^1]); if (a == null) continue; open = "shell:AppsFolder\\" + a.Id; }
            else if (Ui.IsBrowser(proc)) open = PageAddress(h) ?? exe;
            else open = appId != "" ? "shell:AppsFolder\\" + appId : exe;
            if (open == "") continue;
            var place = Native.Place(h);
            var item = new StartupItem { Name = Cut(title), Open = open, Process = proc, X = place.x, Y = place.y, Width = place.w, Height = place.h, Maximised = place.max };
            if (!list.Any(i => i.Open == item.Open && i.X == item.X && i.Y == item.Y)) list.Add(item);
        }
        list.Reverse(); // open the back-most first, so the front window ends up in front
        return list;
    }

    static string Cut(string title) => title.Length > 70 ? title[..70] : title;

    /// <summary>The address of the page in front. The address bar leaves out parts such as "http://", so ask the page itself first.</summary>
    static string? PageAddress(nint h)
    {
        static string? Web(string v) => Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? v : null;
        // A browser needs a moment to describe its page when it is asked for the first time.
        for (int n = 0; n < 8; n++)
        {
            if (Ui.FromHandle(h) is not { } root) return null;
            if (Ui.Scan(root, ControlType.Document).FirstOrDefault(i => i.Id == "RootWebArea") is { } page && Ui.Value(page.El) is { Length: > 0 } v) return Web(v);
            Thread.Sleep(250);
        }
        if (Ui.FromHandle(h) is not { } window) return null;
        var bar = Ui.Scan(window, ControlType.Edit).FirstOrDefault(i => i.Name.StartsWith("Address and search", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "";
        return bar == "" || bar.Contains((char)32) ? null : Web(bar.Contains("://") ? bar : "https://" + bar);
    }

    public static async Task Restore(IEnumerable<StartupItem> items, CancellationToken ct)
    {
        var placed = new HashSet<nint>();
        foreach (var i in items.Where(i => i.On && i.Open != "").ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Engine.Status($"Opening {i.Name}");
                bool Mine(nint h) => i.Process != "" && Native.ProcessName(Native.Pid(h)).Equals(i.Process, StringComparison.OrdinalIgnoreCase) && Native.IsAppWindow(h) && Native.Title(h) != "";
                bool web = i.Open.Contains("://"), page = web && Ui.IsBrowser(i.Process);
                var before = Native.Windows().Where(Mine).ToHashSet();
                var free = before.Where(h => !placed.Contains(h)).ToList();
                var win = free.FirstOrDefault(h => Cut(Native.Title(h)) == i.Name);
                if (win == 0 && page) win = free.FirstOrDefault(h => PageAddress(h) == i.Open);
                if (win == 0 && !web && !Directory.Exists(i.Open)) win = free.FirstOrDefault();
                if (win == 0)
                {
                    // Each saved page gets a window of its own, so it can go back to its own place.
                    if (page) Launcher.OpenUrl(i.Open, i.Process, true); else Launcher.Open(i.Open);
                    // An app that allows only one window just comes forward, so do not wait long for another one.
                    int patience = page || before.Count == 0 ? 60 : 25;
                    for (int n = 0; n < patience && win == 0 && i.Process != ""; n++) { await Task.Delay(400, ct); win = Native.Windows().FirstOrDefault(h => Mine(h) && !before.Contains(h)); }
                    if (i.Process == "") await Task.Delay(1500, ct);
                }
                if (win != 0) { placed.Add(win); await Task.Delay(500, ct); Native.PutAt(win, i.X, i.Y, i.Width, i.Height, i.Maximised); }
            }
            catch (Exception e) when (e is NotFound or InvalidOperationException or System.ComponentModel.Win32Exception) { Store.Log($"Could not open {i.Name}: {e.Message}"); Engine.Status($"Could not open {i.Name}"); }
        }
        Engine.Status("Your things are open");
    }
}
