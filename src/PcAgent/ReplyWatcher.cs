using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Text is empty when only an unread mark was seen.</summary>
public sealed record Reply(string From, string Text, string App, bool CanReply);

/// <summary>Keeps an eye out for replies: the open chat, unread marks in the chat list, Teams' own pop-ups, and Windows notifications. It only reads.</summary>
public class ReplyWatcher
{
    const string TeamsApp = "Microsoft Teams";
    public event Action<Reply>? Got;
    public string Access { get; private set; } = "not checked yet";

    static readonly ConcurrentDictionary<string, string> Last = new();
    /// <summary>Marks our own message, so even an instant answer after it is noticed.</summary>
    public static void Sent(string chat, string id) => Last[chat] = id;

    readonly HashSet<uint> _seen = [];
    readonly HashSet<string> _unread = [];
    readonly List<(string from, string text, long at)> _recent = [];
    bool _first = true, _listSeen;
    string _error = "";

    static bool Watched(string name, bool group = false) => Store.S.WatchEveryone || Named(name, group);
    /// <summary>One of the people the user asked to watch.</summary>
    static bool Named(string name, bool group = false) => Store.Data.Contacts.Any(c => c.Watch && (TeamsBot.Same(c.Name, name) || c.TeamsName != "" && TeamsBot.Same(c.TeamsName, name) || !group && TeamsBot.Fits(name, c.Name)));

    public static void Watch(string name)
    {
        var c = Store.Data.Contacts.FirstOrDefault(c => TeamsBot.Same(c.Name, name) || TeamsBot.Same(c.TeamsName, name));
        if (c == null) Store.Data.Contacts.Add(new Contact { Name = name, Watch = true }); else c.Watch = true;
        Store.Save();
    }

    public async Task Loop(CancellationToken ct)
    {
        long next = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Store.S.WatchTeams)
                {
                    FromPopups(); // a pop-up is gone after a few seconds, so look for one every second
                    if (Environment.TickCount64 >= next)
                    {
                        next = Environment.TickCount64 + 15_000;
                        var took = Stopwatch.StartNew();
                        await FromNotifications(); FromTeams();
                        // Reading a big chat window takes effort, so rest much longer than each look takes.
                        next = Environment.TickCount64 + Math.Clamp(took.ElapsedMilliseconds * 12, 4000, 15000);
                    }
                }
                _error = "";
            }
            catch (Exception e) when (e is not OperationCanceledException) { if (_error != e.Message) Store.Log("While watching for replies: " + e.Message); _error = e.Message; }
            await Task.Delay(1000, ct);
        }
    }

    async Task FromNotifications()
    {
        var (access, list) = await Toasts.Read();
        Access = access;
        foreach (var t in list)
        {
            if (!_seen.Add(t.Id) || _first) continue;
            if (!Store.S.WatchApps.Split(',').Any(a => a.Trim() != "" && t.App.Contains(a.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
            bool teams = t.App.Contains("Teams", StringComparison.OrdinalIgnoreCase);
            if (teams && !Watched(t.Title)) continue;
            Raise(new Reply(t.Title, t.Body, t.App, teams));
        }
        _first = false;
    }

    static bool AnyoneToWatch => Store.S.WatchEveryone || Store.Data.Contacts.Any(c => c.Watch);

    public void FromTeams()
    {
        if (!AnyoneToWatch) return;
        FromPopups();
        if (Engine.Busy) return; // a job may be using Teams right now
        var h = TeamsBot.Window();
        if (h == 0) return;
        FromOpenChat(h);
        FromList(h);
    }

    void FromOpenChat(nint h)
    {
        var chat = TeamsBot.ChatIn(Native.Title(h));
        if (chat == "" || !Watched(chat)) return;
        if (Native.GetForegroundWindow() != h && TeamsBot.LastBody(h) is { } end) { Ui.Nudge(end); Thread.Sleep(400); }
        var last = TeamsBot.Messages(h).LastOrDefault();
        if (last == null) return;
        var known = Last.TryGetValue(chat, out var old);
        Last[chat] = last.Id;
        if (!known || old == last.Id || last.Mine) return;
        Raise(new Reply(chat, TeamsBot.Messages(h, true).LastOrDefault(m => m.Id == last.Id)?.Text ?? "", TeamsApp, true));
    }

    void FromList(nint h)
    {
        var chats = TeamsBot.Chats(h);
        if (chats.Count == 0) return;
        var open = TeamsBot.ChatIn(Native.Title(h));
        var now = chats.Where(c => c.Unread && Watched(c.Name, !c.Person) && !TeamsBot.Same(c.Name, open)).Select(c => c.Name).ToHashSet();
        // At the first look, tell only about people the user named: they may have answered while this app was closed.
        foreach (var name in now.Where(n => _listSeen ? !_unread.Contains(n) : Named(n))) Raise(new Reply(name, "", TeamsApp, true));
        _unread.Clear(); _unread.UnionWith(now);
        _listSeen = true;
    }

    /// <summary>Teams draws its own pop-ups: small windows of the same app that show the sender and the text.</summary>
    void FromPopups()
    {
        if (!AnyoneToWatch) return;
        foreach (var h in Native.Windows())
        {
            Native.GetWindowRect(h, out var r);
            if (r.Right - r.Left is < 120 or > 700 || r.Bottom - r.Top is < 50 or > 500 || Native.IsIconic(h)) continue;
            var pid = Native.Pid(h);
            if (pid == Environment.ProcessId || !Native.ProcessName(pid).Equals(TeamsBot.ProcessName, StringComparison.OrdinalIgnoreCase) || Native.Title(h).Contains(" | ")) continue;
            if (InPopup(h) is not { } seen) continue;
            // The name can be there a moment before the text.
            if (seen.Text == "") { Thread.Sleep(600); seen = InPopup(h) ?? seen; }
            Raise(seen);
        }
    }

    static Reply? InPopup(nint h)
    {
        if (Ui.FromHandle(h) is not { } root) return null;
        var words = Ui.Scan(root, ControlType.Text).Select(t => t.Name.Trim()).Where(t => t != "" && !Regex.IsMatch(t, "^(microsoft teams|(just )?now|reply|dismiss|close|send|type a .*)$", RegexOptions.IgnoreCase)).Distinct().ToList();
        var from = words.FindIndex(w => w.Length < 80 && Watched(w));
        return from < 0 ? null : new Reply(words[from], string.Join(" ", words.Skip(from + 1)), TeamsApp, true);
    }

    static bool SamePerson(string a, string b) => TeamsBot.Same(a, b) || TeamsBot.Fits(a, b) || TeamsBot.Fits(b, a);
    static bool Alike(string a, string b)
    {
        string Start(string s) => s.Length > 25 ? s[..25] : s;
        return a.Contains(Start(b), StringComparison.OrdinalIgnoreCase) || b.Contains(Start(a), StringComparison.OrdinalIgnoreCase);
    }

    void Raise(Reply r)
    {
        // One message can be seen in several places; tell the user once.
        var now = Environment.TickCount64;
        _recent.RemoveAll(x => now - x.at > 90_000);
        if (_recent.Any(x => SamePerson(x.from, r.From) && (r.Text == "" || x.text == "" ? now - x.at < 25_000 : Alike(x.text, r.Text)))) return;
        _recent.Add((r.From, r.Text, now));
        // Use the name the user gave this person.
        if (r.CanReply && Store.Data.Contacts.FirstOrDefault(c => c.TeamsName != "" && TeamsBot.Same(c.TeamsName, r.From)) is { } known) r = r with { From = known.Name };
        Store.Log($"New message from {r.From} ({r.App})");
        Got?.Invoke(r);
    }
}
