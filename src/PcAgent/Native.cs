using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PcAgent;

/// <summary>Real mouse, keyboard and window control.</summary>
public static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public nint extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public nint extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public UNION u; }
    [StructLayout(LayoutKind.Sequential)] public struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT min, max; public RECT normal; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern nint GetWindow(nint h, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowLong(nint h, int i);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(nint h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint flag);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(nint h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(nint h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll")] static extern short VkKeyScan(char c);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int a, out int v, int size);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint a, bool i, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint h, int f, StringBuilder s, ref int n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(nint h, ref int n, StringBuilder? s);

    public static string Title(nint h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static string Class(nint h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static uint Pid(nint h) { GetWindowThreadProcessId(h, out var p); return p; }

    public static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; }
    }

    public static (string exe, string appId) ProcessFile(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return ("", "");
        try
        {
            var s = new StringBuilder(1024); int n = 1024;
            var exe = QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : "";
            int m = 0; GetApplicationUserModelId(h, ref m, null);
            var id = "";
            if (m > 0) { var a = new StringBuilder(m); if (GetApplicationUserModelId(h, ref m, a) == 0) id = a.ToString(); }
            return (exe, id);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Visible top-level windows, front to back.</summary>
    public static List<nint> Windows()
    {
        var list = new List<nint>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            DwmGetWindowAttribute(h, 14, out var cloaked, 4);
            if (cloaked == 0) list.Add(h);
            return true;
        }, 0);
        return list;
    }

    public static bool BringToFront(nint h)
    {
        if (h == 0) return false;
        if (IsIconic(h)) ShowWindow(h, 9);
        for (int i = 0; i < 5; i++)
        {
            if (GetForegroundWindow() == h) return true;
            // Windows only lets a program change the front window right after input; a harmless Alt tap counts.
            if (i > 0) { KeyEvent(0x12, false); KeyEvent(0x12, true); }
            BringWindowToTop(h); SetForegroundWindow(h);
            Thread.Sleep(80);
        }
        return GetForegroundWindow() == h;
    }

    /// <summary>Where we last put the pointer ourselves.</summary>
    public static (int x, int y) LastSet { get; private set; }
    public static void MoveTo(int x, int y) { LastSet = (x, y); SetCursorPos(x, y); }

    /// <summary>A normal program window: not a tooltip, menu or helper window.</summary>
    public static bool IsAppWindow(nint h) => GetWindow(h, 4) == 0 && (GetWindowLong(h, -20) & 0x80) == 0;

    public static (int x, int y, int w, int h, bool max) Place(nint h)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(h, ref p);
        GetWindowRect(h, out var r);
        if (p.showCmd != 1) r = p.normal;
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, p.showCmd == 3);
    }

    public static void PutAt(nint h, int x, int y, int w, int height, bool max)
    {
        if (w < 80 || height < 60) return;
        int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
        ShowWindow(h, 9);
        // Skip places that no longer exist, for example when a second screen was unplugged.
        if (x + w > vx + 50 && x < vx + vw - 50 && y > vy - 30 && y < vy + vh - 50) SetWindowPos(h, 0, x, y, w, height, 0x14);
        if (max) ShowWindow(h, 3);
    }

    static (int x, int y, long at) _clicked;
    /// <summary>How long a click here would still count as the second half of a double click.</summary>
    public static int SoonAgain((int x, int y) p) => Math.Abs(p.x - _clicked.x) > 8 || Math.Abs(p.y - _clicked.y) > 8 ? 0 : (int)Math.Max(0, _clicked.at + GetDoubleClickTime() + 30 - Environment.TickCount64);

    public static void Click(int x, int y, bool right = false, int count = 1)
    {
        bool there = LastSet == (x, y);
        MoveTo(x, y); if (!there) Thread.Sleep(40);
        for (int i = 0; i < count; i++)
        {
            Mouse(right ? 0x8u : 0x2u); Thread.Sleep(30); Mouse(right ? 0x10u : 0x4u);
            if (i + 1 < count) Thread.Sleep(60);
        }
        _clicked = (x, y, Environment.TickCount64);
    }

    public static void Wheel(int notches) => Mouse(0x800, unchecked((uint)(notches * 120)));

    static void Mouse(uint flags, uint data = 0) =>
        Send(new INPUT { type = 0, u = new UNION { mi = new MOUSEINPUT { flags = flags, data = data } } });

    static void KeyEvent(ushort vk, bool up) =>
        Send(new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { vk = vk, flags = (up ? 2u : 0) | (Extended(vk) ? 1u : 0) } } });

    static bool Extended(ushort vk) => vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B;

    static void Send(params INPUT[] i)
    {
        if (SendInput((uint)i.Length, i, Marshal.SizeOf<INPUT>()) == 0)
            throw new InvalidOperationException("Windows blocked the mouse or keyboard. This happens when the screen is locked or the app runs as administrator.");
    }

    /// <summary>Types any language. Line breaks press Enter, or Shift+Enter in chat boxes.</summary>
    public static void TypeText(string text, bool softBreaks, CancellationToken ct)
    {
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            ct.ThrowIfCancellationRequested();
            if (c == '\n') Press(softBreaks ? "Shift+Enter" : "Enter");
            else if (c == '\t') Press("Tab");
            else
            {
                Send(new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { scan = c, flags = 4 } } },
                     new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { scan = c, flags = 6 } } });
            }
            Thread.Sleep(8);
        }
    }

    static readonly Dictionary<string, ushort> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0x11, ["Control"] = 0x11, ["Alt"] = 0x12, ["Shift"] = 0x10, ["Win"] = 0x5B, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Escape"] = 0x1B,
        ["Space"] = 0x20, ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28
    };

    public static ushort Vk(string key)
    {
        key = key.Trim();
        if (Keys.TryGetValue(key, out var v)) return v;
        if (key.Length > 1 && key[0] is 'F' or 'f' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 24) return (ushort)(0x6F + f);
        if (key.Length == 1)
        {
            if (char.IsAsciiLetterOrDigit(key[0])) return char.ToUpperInvariant(key[0]);
            var s = VkKeyScan(key[0]); if (s != -1) return (ushort)(s & 0xFF);
        }
        throw new ArgumentException($"I don't know the key \"{key}\".");
    }

    public static string? KeyName(uint vk) => vk is >= 0x70 and <= 0x87 ? "F" + (vk - 0x6F)
        : Keys.FirstOrDefault(k => k.Value == vk && k.Key is not ("Control" or "Escape")).Key
          ?? (vk is >= 0x30 and <= 0x5A ? ((char)vk).ToString() : null);

    /// <summary>Presses a key or shortcut such as "Enter" or "Ctrl+S".</summary>
    public static void Press(string chord)
    {
        var vks = chord.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(Vk).ToList();
        foreach (var v in vks) { KeyEvent(v, false); Thread.Sleep(15); }
        for (int i = vks.Count - 1; i >= 0; i--) KeyEvent(vks[i], true);
        Thread.Sleep(20);
    }

    public static (uint mod, uint vk) Hotkey(string chord)
    {
        uint mod = 0x4000, vk = 0;
        foreach (var p in chord.Split('+', StringSplitOptions.RemoveEmptyEntries))
            switch (Vk(p)) { case 0x11: mod |= 2; break; case 0x12: mod |= 1; break; case 0x10: mod |= 4; break; case 0x5B: mod |= 8; break; case var k: vk = k; break; }
        if (vk == 0) throw new ArgumentException("A shortcut needs a normal key as well as Ctrl, Alt or Shift.");
        return (mod, vk);
    }
}
