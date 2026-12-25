using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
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

    public static void OpenUrl(string url)
    {
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw new InvalidOperationException($"\"{url}\" is not a website address.");
        var chrome = Store.S.Browser.Equals("Chrome", StringComparison.OrdinalIgnoreCase) ? ChromePath() : null;
        if (chrome != null) Start(chrome, u.AbsoluteUri);
        else Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    public static string? ChromePath()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
            if (k?.GetValue(null) is string p && File.Exists(p)) return p;
        }
        return null;
    }

    static void Start(string exe, string arg)
    {
        var i = new ProcessStartInfo(exe) { UseShellExecute = false };
        i.ArgumentList.Add(arg);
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
            else if (proc is "chrome" or "msedge") open = PageAddress(h) ?? exe;
            else open = appId != "" ? "shell:AppsFolder\\" + appId : exe;
            if (open == "") continue;
            var place = Native.Place(h);
            var item = new StartupItem { Name = title.Length > 70 ? title[..70] : title, Open = open, Process = proc, X = place.x, Y = place.y, Width = place.w, Height = place.h, Maximised = place.max };
            if (!list.Any(i => i.Open == item.Open && i.X == item.X && i.Y == item.Y)) list.Add(item);
        }
        list.Reverse(); // open the back-most first, so the front window ends up in front
        return list;
    }

    static string? PageAddress(nint h)
    {
        var root = Ui.FromHandle(h);
        if (root == null) return null;
        var bar = Ui.Scan(root, FlaUI.Core.Definitions.ControlType.Edit).FirstOrDefault(i => i.Name.StartsWith("Address and search", StringComparison.OrdinalIgnoreCase));
        var v = bar?.Value?.Trim() ?? "";
        if (v == "" || v.Contains(' ')) return null;
        if (!v.Contains("://")) v = "https://" + v;
        return Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? v : null;
    }

    public static async Task Restore(IEnumerable<StartupItem> items, CancellationToken ct)
    {
        foreach (var i in items.Where(i => i.On && i.Open != "").ToList())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Engine.Status($"Opening {i.Name}");
                bool Mine(nint h) => i.Process != "" && Native.ProcessName(Native.Pid(h)).Equals(i.Process, StringComparison.OrdinalIgnoreCase) && Native.IsAppWindow(h) && Native.Title(h) != "";
                var before = Native.Windows().Where(Mine).ToHashSet();
                nint win = Native.Windows().FirstOrDefault(h => Mine(h) && Native.Title(h) == i.Name);
                bool plainApp = !i.Open.Contains("://") && !Directory.Exists(i.Open);
                if (win == 0 && plainApp) win = before.FirstOrDefault();
                if (win == 0)
                {
                    Launcher.Open(i.Open);
                    for (int n = 0; n < 60 && win == 0 && i.Process != ""; n++) { await Task.Delay(400, ct); win = Native.Windows().FirstOrDefault(h => Mine(h) && !before.Contains(h)); }
                    // A browser may add a tab to a window that is already open.
                    if (i.Process == "") await Task.Delay(1500, ct);
                }
                if (win != 0) { await Task.Delay(500, ct); Native.PutAt(win, i.X, i.Y, i.Width, i.Height, i.Maximised); }
            }
            catch (Exception e) when (e is NotFound or InvalidOperationException or System.ComponentModel.Win32Exception) { Store.Log($"Could not open {i.Name}: {e.Message}"); Engine.Status($"Could not open {i.Name}"); }
        }
        Engine.Status("Your things are open");
    }
}
