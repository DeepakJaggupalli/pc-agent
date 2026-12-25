using System.Runtime.InteropServices;

namespace PcAgent;

/// <summary>Watches mouse and keyboard while teaching, or to notice that the user has taken over.</summary>
public sealed class InputHook : IDisposable
{
    public readonly record struct MouseEv(int X, int Y, int Msg, bool Injected);
    public readonly record struct KeyEv(uint Vk, uint Scan, bool Down, bool Injected);

    [StructLayout(LayoutKind.Sequential)] struct MS { public Native.POINT pt; public uint data, flags, time; public nint extra; }
    [StructLayout(LayoutKind.Sequential)] struct KB { public uint vk, scan, flags, time; public nint extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public nint hwnd; public uint message; public nint w, l; public uint time; public Native.POINT pt; }
    delegate nint Proc(int code, nint w, nint l);
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookEx(int id, Proc p, nint mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint h, int code, nint w, nint l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, nint h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint id, uint msg, nint w, nint l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? n);

    readonly Proc _m, _k;   // kept alive while hooked
    readonly Thread _t;
    uint _tid;

    public InputHook(Action<MouseEv> mouse, Action<KeyEv> key)
    {
        _m = (c, w, l) =>
        {
            if (c >= 0) { var s = Marshal.PtrToStructure<MS>(l); mouse(new(s.pt.X, s.pt.Y, (int)w, (s.flags & 1) != 0)); }
            return CallNextHookEx(0, c, w, l);
        };
        _k = (c, w, l) =>
        {
            if (c >= 0) { var s = Marshal.PtrToStructure<KB>(l); key(new(s.vk, s.scan, w is 0x100 or 0x104, (s.flags & 0x10) != 0)); }
            return CallNextHookEx(0, c, w, l);
        };
        using var ready = new ManualResetEventSlim();
        int error = 0;
        _t = new Thread(() =>
        {
            _tid = GetCurrentThreadId();
            var mod = GetModuleHandle(null);
            var a = SetWindowsHookEx(14, _m, mod, 0);
            var b = SetWindowsHookEx(13, _k, mod, 0);
            if (a == 0 || b == 0) error = Marshal.GetLastWin32Error();
            ready.Set();
            while (GetMessage(out _, 0, 0, 0) > 0) { }
            UnhookWindowsHookEx(a); UnhookWindowsHookEx(b);
        }) { IsBackground = true, Name = "input watch", Priority = ThreadPriority.Highest };
        _t.Start();
        ready.Wait();
        if (error != 0) { Dispose(); throw new InvalidOperationException($"Windows did not let me watch the mouse and keyboard (error {error})."); }
    }

    public void Dispose() { PostThreadMessage(_tid, 0x12, 0, 0); _t.Join(1000); }
}
