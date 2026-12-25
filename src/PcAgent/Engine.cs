namespace PcAgent;

public class Declined(string what) : Exception($"You said no to: {what}");

public interface IAsk
{
    /// <summary>Returns the option number, or -1 if the question was closed.</summary>
    Task<int> Choose(string title, string text, params string[] options);
    Task<string?> Text(string title, string text);
    void Tell(string title, string text);
}

public static class AskMore
{
    public static async Task<bool> Confirm(this IAsk a, string title, string text, string yes = "Yes", string no = "No") => await a.Choose(title, text, yes, no) == 0;
}

/// <summary>Runs one job at a time, and stops or pauses it at once when asked.</summary>
public static class Engine
{
    static readonly SemaphoreSlim One = new(1, 1);
    static CancellationTokenSource? _cts;
    static long _touch = -1_000_000;
    static volatile bool _pause;

    public static bool Busy => One.CurrentCount == 0;
    public static bool Paused { get => _pause; set { _pause = value; Status(value ? "Paused" : "Carrying on"); } }
    public static event Action<string>? OnStatus;
    public static event Action? OnChange;
    public static event Action? OnStop;

    public static void Status(string s) => OnStatus?.Invoke(s);

    public static void Stop()
    {
        _pause = false;
        var c = _cts;
        if (c == null) return;
        c.Cancel();
        OnStop?.Invoke();
    }

    /// <summary>False when something else is already running.</summary>
    public static async Task<bool> Run(string what, Func<CancellationToken, Task> job)
    {
        if (!One.Wait(0)) return false;
        InputHook? guard = null;
        var cts = new CancellationTokenSource();
        try
        {
            _cts = cts; _pause = false;
            Interlocked.Exchange(ref _touch, -1_000_000);
            Store.Log($"Started: {what}");
            OnChange?.Invoke();
            try { guard = new InputHook(Touched, k => { if (k.Down && !k.Injected) Touch(); }); }
            catch (InvalidOperationException e) { Store.Log(e.Message); }
            await Task.Run(() => job(cts.Token));
            Store.Log($"Finished: {what}");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Status("Stopped"); Store.Log($"Stopped by you: {what}"); }
        catch (Exception e) { Status(e.Message); Store.Log($"Could not finish: {what}. {e.Message}"); Hub.Ask.Tell("I could not finish", e.Message); }
        finally
        {
            _cts = null;
            guard?.Dispose();
            cts.Dispose();
            One.Release();
            OnChange?.Invoke();
        }
        return true;
    }

    static void Touched(InputHook.MouseEv m)
    {
        if (m.Injected) return;
        var (x, y) = Native.LastSet;
        if (m.Msg == 0x200 && Math.Abs(m.X - x) < 12 && Math.Abs(m.Y - y) < 12) return; // our own move, or a tiny shake
        Touch();
    }
    static void Touch() => Interlocked.Exchange(ref _touch, Environment.TickCount64);

    /// <summary>Waits while paused, or while the user is using the mouse or keyboard.</summary>
    public static async Task Ready(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool said = false;
        while (_pause || Store.S.PauseWhenTouched && Environment.TickCount64 - Interlocked.Read(ref _touch) < 2500)
        {
            if (!said && !_pause) { Status("Waiting while you use the mouse or keyboard"); said = true; }
            await Task.Delay(200, ct);
        }
    }
}
