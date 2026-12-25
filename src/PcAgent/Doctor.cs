using System.Runtime.InteropServices;
using System.Speech.Recognition;

namespace PcAgent;

/// <summary>Looks at this PC and says what will work. It only reads: no clicks, no typing, nothing is sent.</summary>
public static class Doctor
{
    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();

    public static async Task<List<(bool ok, string text)>> Run()
    {
        var list = new List<(bool ok, string text)>();
        async Task Look(string what, Func<Task<(bool, string)>> f)
        {
            try { list.Add(await f()); }
            catch (Exception e) { list.Add((false, $"{what}: {e.Message.Split('\n')[0]}")); }
        }
        await Look("Apps", () => { var n = Launcher.Apps(true).Count; return Task.FromResult((n > 0, $"Apps: I can open {n} by name.")); });
        await Look("Chrome", () => Task.FromResult(Launcher.ChromePath() != null ? (true, "Chrome: found.") : (false, "Chrome: not found, so websites open in your default browser.")));
        await Look("Notifications", async () => { var (access, notes) = await Toasts.Read(); return access == "on" ? (true, $"Windows notifications: I can read them ({notes.Count} showing now).") : (false, "Windows notifications: " + access); });
        await Look("Teams", () => Task.FromResult(Teams()));
        await Look("Speaking", () => { var n = Voice.Names().Count; return Task.FromResult((n > 0, n > 0 ? $"Speaking: {n} voices." : "Speaking: no voice is installed.")); });
        await Look("Listening", () =>
        {
            var ears = SpeechRecognitionEngine.InstalledRecognizers().Count;
            return Task.FromResult(waveInGetNumDevs() == 0 ? (false, "Listening: there is no microphone.") : ears == 0 ? (false, "Listening: Windows speech is not installed. Add it in Settings > Time & language > Speech.") : (true, "Listening: microphone and speech recognition are there."));
        });
        await Look("AI", () => Task.FromResult(AiAgent.Ready ? (true, "AI key: saved.") : (false, "AI key: none yet. Everything except free-form instructions works without it.")));
        return list;
    }

    static (bool, string) Teams()
    {
        var h = TeamsBot.Window();
        if (h == 0) return (false, Launcher.FindApp("Microsoft Teams") == null ? "Teams: not installed." : "Teams: its window is closed. Open Teams, then check again.");
        var chats = TeamsBot.Chats(h).Count; var messages = TeamsBot.Messages(h);
        if (chats == 0 && messages.Count == 0) return (false, "Teams: open, but I cannot read it. Click Chat in Teams, then check again.");
        return (true, $"Teams: I can read {chats} chats in the list and {messages.Count} messages in the open chat ({messages.Count(m => m.Mine)} yours). Message box: {(TeamsBot.Box(h) != null ? "found" : "not on this page")}.");
    }
}
