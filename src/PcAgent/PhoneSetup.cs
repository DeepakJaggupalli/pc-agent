using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace PcAgent;

/// <summary>Puts Phone Agent on an Android phone over a USB cable and switches on what it needs. Google's tools for this are downloaded for the moment and removed afterwards.</summary>
public static class PhoneSetup
{
    public const string Tools = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
    public const string App = "https://github.com/DeepakJaggupalli/pc-agent/releases/latest/download/PhoneAgent.apk";
    const string Pkg = "app.phoneagent", Hands = Pkg + "/" + Pkg + ".AgentService", Ears = Pkg + "/" + Pkg + ".Listener";
    /// <summary>Set only by the tests, to use a stand-in.</summary>
    public static string? TestAdb { get; set; }

    static string _adb = "";

    public static async Task<string> Run(Action<string> say, CancellationToken ct)
    {
        var dir = Path.Combine(Store.Dir, "phone-setup");
        bool mine = !Listening();
        try
        {
            Directory.CreateDirectory(dir);
            say("Getting Google's phone tools");
            _adb = TestAdb ?? await GetTools(dir, ct);
            say("Getting the phone app");
            var apk = Path.Combine(dir, "PhoneAgent.apk");
            if (TestAdb == null) await Download(App, apk, ct);
            using (var p = Process.Start(new ProcessStartInfo(_adb, "start-server") { UseShellExecute = false, CreateNoWindow = true })) await p!.WaitForExitAsync(ct);

            var phone = await FindPhone(say, ct);
            async Task<string> Sh(string line) => (await Adb($"-s {phone} shell \"{line}\"", 30, ct)).Trim();
            say("Installing. If the phone asks, allow it");
            var done = await Adb($"-s {phone} install -r \"{apk}\"", 240, ct);
            if (!done.Contains("Success")) throw new InvalidOperationException(Why(done));

            say("Switching on what it needs");
            _ = int.TryParse(await Sh("getprop ro.build.version.sdk"), out var api);
            async Task SwitchOn()
            {
                if (api >= 33) await Sh($"pm grant {Pkg} android.permission.POST_NOTIFICATIONS");
                await Add(Sh, "enabled_accessibility_services", Hands);
                await Sh("settings put secure accessibility_enabled 1");
                if (api >= 27) await Sh($"cmd notification allow_listener {Ears}"); else await Add(Sh, "enabled_notification_listeners", Ears);
            }
            await SwitchOn();
            await Sh($"am start -n {Pkg}/.MainActivity");
            // When an older copy was removed just before, the phone may still be clearing up and forget all this again. So look a few times.
            bool hands = false, ears = false;
            for (int i = 0, good = 0; i < 12 && good < 3; i++)
            {
                await Task.Delay(1000, ct);
                hands = (await Sh("settings get secure enabled_accessibility_services")).Contains(Pkg); ears = (await Sh("settings get secure enabled_notification_listeners")).Contains(Pkg);
                if (hands && ears) good++; else { good = 0; await SwitchOn(); }
            }
            Store.Log("Installed Phone Agent on a phone");
            return "Done. Phone Agent is open on the phone." + (hands && ears ? "" : " The phone did not let me switch everything on. Follow the steps on its first page.") + " You can switch USB debugging off again and take the cable out.";
        }
        finally
        {
            if (_adb != "" && mine && TestAdb == null) try { await Adb("kill-server", 10, CancellationToken.None); } catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
            await Remove(dir);
        }
    }

    /// <summary>Deletes a folder. Windows may hold on to a program for a moment after it has ended.</summary>
    public static async Task Remove(string dir)
    {
        for (int i = 0; i < 12 && Directory.Exists(dir); i++) try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(500, CancellationToken.None); }
    }

    /// <summary>Someone else on this PC, such as Android Studio, already uses the phone tools.</summary>
    static bool Listening() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == 5037);

    public static async Task<string> GetTools(string dir, CancellationToken ct)
    {
        var zip = Path.Combine(dir, "tools.zip");
        await Download(Tools, zip, ct);
        ZipFile.ExtractToDirectory(zip, dir, true);
        return Path.Combine(dir, "platform-tools", "adb.exe");
    }

    static async Task Download(string url, string file, CancellationToken ct)
    {
        try
        {
            using var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            await using var from = await c.GetStreamAsync(url, ct);
            await using var to = File.Create(file);
            await from.CopyToAsync(to, ct);
        }
        catch (HttpRequestException e) { throw new InvalidOperationException($"I could not download {Path.GetFileName(new Uri(url).LocalPath)}: {e.Message}", e); }
    }

    static async Task<string> FindPhone(Action<string> say, CancellationToken ct)
    {
        for (int i = 0; i < 120; i++)
        {
            var list = (await Adb("devices", 20, ct)).Split('\n').Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+(device|unauthorized|offline)$")).Where(m => m.Success).Select(m => (id: m.Groups[1].Value, state: m.Groups[2].Value)).Where(d => !d.id.StartsWith("emulator-")).ToList();
            var ready = list.Where(d => d.state == "device").ToList();
            if (ready.Count == 1) return ready[0].id;
            say(ready.Count > 1 ? "More than one phone is connected. Leave only one" : list.Count > 0 ? "Look at the phone and tap Allow" : "Waiting for the phone. Connect it by USB, with USB debugging switched on");
            await Task.Delay(1000, ct);
        }
        throw new NotFound("the phone. Check the cable, and that USB debugging is switched on");
    }

    /// <summary>Adds to a list of switched-on services without switching the others off.</summary>
    static async Task Add(Func<string, Task<string>> sh, string setting, string service)
    {
        var now = await sh($"settings get secure {setting}");
        if (now == "null") now = "";
        if (!now.Split(':').Contains(service)) await sh($"settings put secure {setting} '{(now == "" ? service : now + ":" + service)}'");
    }

    static string Why(string s) =>
        s.Contains("UPDATE_INCOMPATIBLE") ? "Another copy of Phone Agent is on the phone. Remove it there first, then try again."
        : s.Contains("VERIFICATION_FAILURE") || s.Contains("Play Protect", StringComparison.OrdinalIgnoreCase) ? "Google Play Protect stopped the installation. If your company manages this phone, ask its IT team. On your own phone, look for its message, or switch off \"Verify apps over USB\" in Developer options, then try again."
        : s.Contains("USER_RESTRICTED") ? "The phone does not allow installing over USB. If your company manages it, ask its IT team. On your own phone, switch on \"Install via USB\" in Developer options, then try again."
        : s.Contains("OLDER_SDK") ? "This phone has an Android older than 5.0." : "The phone did not accept the app: " + s.Trim();

    static async Task<string> Adb(string args, int seconds, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(_adb, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("The phone tools did not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var o = p.StandardOutput.ReadToEndAsync(limit.Token); var e = p.StandardError.ReadToEndAsync(limit.Token);
            await p.WaitForExitAsync(limit.Token);
            return await o + await e;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new InvalidOperationException("The phone did not answer. Unlock it and try again."); }
    }
}
