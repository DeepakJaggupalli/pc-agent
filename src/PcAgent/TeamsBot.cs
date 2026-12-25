using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;

namespace PcAgent;

/// <summary>Uses the Teams app the way a person does: open the chat, check the name, type, send.</summary>
public class TeamsBot(IAsk ask)
{
    /// <summary>Changed only by the tests, which use a stand-in window instead of the real Teams.</summary>
    public static string ProcessName { get; set; } = "ms-teams";

    public sealed record Chat(Ui.Item Row, string Name, bool Person, bool Unread);
    public sealed record Msg(string Id, bool Mine, string Text);

    static string Norm(string s) => Regex.Replace(Regex.Replace(s, @"\((you|external|guest)\)", "", RegexOptions.IgnoreCase), @"[^\p{L}\p{N}]+", " ").Trim().ToLowerInvariant();
    public static bool Same(string a, string b) => Norm(a) == Norm(b) && Norm(a) != "";

    /// <summary>Every word asked for is the start of a word in the name.</summary>
    public static bool Fits(string name, string asked)
    {
        var words = Norm(name).Split(' ');
        var want = Norm(asked).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return want.Length > 0 && want.All(w => words.Any(x => x.StartsWith(w)));
    }

    /// <summary>"Chat | Ravi Kumar | Microsoft Teams" gives "Ravi Kumar".</summary>
    public static string ChatIn(string title) { var p = title.Split(" | "); return p.Length >= 3 ? p[1].Trim() : ""; }

    public static nint Window()
    {
        var all = Native.Windows().Where(h => Native.ProcessName(Native.Pid(h)).Equals(ProcessName, StringComparison.OrdinalIgnoreCase) && Native.Title(h).Contains("Microsoft Teams")).ToList();
        var main = all.FirstOrDefault(h => Native.Title(h).Split(" | ").Length >= 3);
        return main != 0 ? main : all.FirstOrDefault();
    }

    static async Task<nint> Ensure(CancellationToken ct)
    {
        var h = Window();
        if (h == 0)
        {
            Engine.Status("Opening Teams");
            Launcher.Open("ms-teams:");
            for (int i = 0; i < 120 && h == 0; i++) { await Task.Delay(500, ct); h = Window(); }
            if (h == 0) throw new NotFound("the Teams window. Please check that Teams is signed in");
        }
        Native.BringToFront(h);
        // Teams' page takes a moment to show its buttons after opening.
        for (int i = 0; i < 40; i++)
        {
            if (Scan(h, ControlType.TreeItem, ControlType.ComboBox).Count > 0) return h;
            await Task.Delay(500, ct);
        }
        throw new NotFound("the chat list in Teams. Please check that Teams is signed in");
    }

    static List<Ui.Item> Scan(nint h, params ControlType[] types) => Ui.FromHandle(h) is { } root ? Ui.Scan(root, types) : [];

    public static List<Chat> Chats(nint h)
    {
        var items = Scan(h, ControlType.TreeItem, ControlType.Text);
        var list = new List<Chat>();
        for (int i = 0; i < items.Count; i++)
        {
            var row = items[i];
            if (row.Type != ControlType.TreeItem || !Regex.IsMatch(row.Name, @"\bchat\b", RegexOptions.IgnoreCase)) continue;
            // The first text inside the row that is part of its full name is the person or group.
            var label = "";
            for (int k = i + 1; label == "" && k < items.Count && items[k].Type == ControlType.Text; k++)
                if (items[k].Name.Trim().Length > 1 && row.Name.Contains(items[k].Name)) label = items[k].Name;
            if (label == "") continue;
            bool group = Regex.IsMatch(row.Name, @"\b(group|meeting) chat\b", RegexOptions.IgnoreCase);
            list.Add(new Chat(row, label, !group, row.Name.Contains("unread", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    static Contact? Known(string who) => Store.Data.Contacts.FirstOrDefault(c => Same(c.Name, who) || c.TeamsName != "" && Same(c.TeamsName, who))
        ?? (Store.Data.Contacts.Where(c => Fits(c.Name, who)).Take(2).ToList() is [var one] ? one : null);

    async Task<string> Pick(string who, List<string> names)
    {
        if (names.Count == 1) return names[0];
        var shown = names.Take(8).ToList();
        var a = await ask.Choose("Which person?", $"More than one chat fits \"{who}\".", [.. shown, "None of these"]);
        return a >= 0 && a < shown.Count ? shown[a] : throw new Declined($"choosing a chat for {who}");
    }

    static async Task<bool> Opened(nint h, string name, int seconds, CancellationToken ct)
    {
        for (int i = 0; i < seconds * 4; i++) { if (Same(ChatIn(Native.Title(h)), name)) return true; await Task.Delay(250, ct); }
        return false;
    }

    /// <summary>Opens the right chat and returns the name Teams shows for it.</summary>
    public async Task<string> OpenChat(string who, CancellationToken ct)
    {
        var person = Known(who);
        var want = person == null ? who : person.TeamsName != "" ? person.TeamsName : person.Name;
        var h = await Ensure(ct);
        if (Same(ChatIn(Native.Title(h)), want)) return ChatIn(Native.Title(h));
        Engine.Status($"Finding {want} in Teams");

        if (person != null && person.Email.Contains('@'))
        {
            var before = Native.Title(h);
            Launcher.Open("msteams:/l/chat/0/0?users=" + Uri.EscapeDataString(person.Email.Trim()));
            if (await Opened(h, want, 15, ct)) return ChatIn(Native.Title(h));
            var now = ChatIn(Native.Title(h));
            if (Native.Title(h) != before && now != "" && await ask.Confirm("Is this the right chat?", $"Teams opened \"{now}\" for {person.Name}."))
            {
                person.TeamsName = now; Store.Save();
                return now;
            }
        }

        var chats = Chats(h);
        if (chats.Count == 0)
        {
            // Teams may be on Calendar or Activity.
            var tab = Scan(h, ControlType.Button).FirstOrDefault(b => Regex.IsMatch(b.Name, @"^Chat\b"));
            if (tab != null) { Ui.ClickOn(tab.El, h); await Task.Delay(2000, ct); chats = Chats(h); }
        }
        var exact = chats.Where(c => Same(c.Name, want)).ToList();
        var fits = exact.Count > 0 ? exact : chats.Where(c => c.Person && Fits(c.Name, want)).ToList();
        if (fits.Count > 0)
        {
            var name = await Pick(want, fits.Select(c => c.Name).Distinct().ToList());
            Ui.ClickOn(fits.First(c => c.Name == name).Row.El, h);
            if (await Opened(h, name, 10, ct)) return name;
        }

        // Not in the recent list: use Teams' own search.
        var box = Scan(h, ControlType.ComboBox, ControlType.Edit).FirstOrDefault(i => i.Id == "ms-searchux-input" || i.Name.StartsWith("Search", StringComparison.OrdinalIgnoreCase)) ?? throw new NotFound("the search box in Teams");
        var old = Scan(h, ControlType.ListItem, ControlType.DataItem, ControlType.TreeItem, ControlType.Button).Select(i => i.Key).ToHashSet();
        Ui.ClickOn(box.El, h); await Task.Delay(300, ct);
        Native.Press("Ctrl+A"); Native.TypeText(want, false, ct);
        List<Ui.Item> found = [];
        for (int i = 0; i < 14 && found.Count == 0; i++)
        {
            await Task.Delay(500, ct);
            found = Scan(h, ControlType.ListItem, ControlType.DataItem, ControlType.Button).Where(x => !old.Contains(x.Key) && Fits(x.Name, want) && !Regex.IsMatch(x.Name, "search|see all|messages", RegexOptions.IgnoreCase)).ToList();
        }
        if (found.Count == 0) { Native.Press("Esc"); throw new NotFound($"\"{want}\" in Teams. Add their email in the Teams page and I will open the chat directly"); }
        var chosen = await Pick(want, found.Select(f => f.Name).Distinct().ToList());
        var was = Native.Title(h);
        Ui.ClickOn(found.First(f => f.Name == chosen).El, h);
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250, ct);
            var now = ChatIn(Native.Title(h));
            if (Native.Title(h) != was && now != "" && (Fits(now, want) || Fits(chosen, now))) return now;
        }
        throw new InvalidOperationException($"Teams did not open the chat with {want}, so I sent nothing.");
    }

    /// <summary>Sends one message. The chat name is checked again right before sending.</summary>
    public async Task<string> Send(string who, string message, bool askFirst, CancellationToken ct, bool always = false)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new InvalidOperationException("The message is empty.");
        await Engine.Ready(ct);
        var back = Native.GetForegroundWindow();
        var chat = await OpenChat(who, ct);
        var trusted = Known(who)?.Trusted == true;
        if ((always || askFirst && !trusted) && !await ask.Confirm("Send this on Teams?", $"To: {chat}\n\n{message}", "Send", "Don't send")) throw new Declined($"sending to {chat}");
        var h = Window();
        Native.BringToFront(h);
        if (!Same(ChatIn(Native.Title(h)), chat)) throw new InvalidOperationException($"Teams is no longer on the chat with {chat}, so I sent nothing.");

        var box = Box(h) ?? throw new NotFound("the message box in Teams");
        var draft = Clean(box);
        if (draft != "" && !await ask.Confirm("There is an unsent draft", $"The chat with {chat} already has this text:\n\n{draft}\n\nReplace it?", "Replace", "Leave it")) throw new Declined("replacing your draft");
        var last = Messages(h).LastOrDefault()?.Id;
        Engine.Status($"Typing to {chat}");
        Ui.ClickOn(box.El, h); await Task.Delay(200, ct);
        if (draft != "") { Native.Press("Ctrl+A"); Native.Press("Delete"); }
        Native.TypeText(message, true, ct);
        await Task.Delay(500, ct);
        if (!Same(ChatIn(Native.Title(h)), chat)) throw new InvalidOperationException($"Teams moved away from {chat} while I was typing, so I did not press Send.");
        var send = Scan(h, ControlType.Button).LastOrDefault(b => Regex.IsMatch(b.Name, @"^Send( \(|$)") && b.Enabled);
        if (send != null) Ui.ClickOn(send.El, h); else Native.Press("Enter");

        // Only report success when the message shows up as ours, or the box is empty again.
        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(400, ct);
            var now = Messages(h).LastOrDefault();
            if (now is { Mine: true } && now.Id != last)
            {
                ReplyWatcher.Sent(chat, now.Id);
                Store.Log($"Teams message sent to {chat}: {message}");
                if (back != h) Native.BringToFront(back);   // so Teams shows a notification when they answer
                return chat;
            }
        }
        throw new InvalidOperationException($"I typed the message to {chat} but could not see it arrive in the chat. Please check Teams.");
    }

    public static Ui.Item? Box(nint h) => Scan(h, ControlType.Edit).LastOrDefault(e => e.Id.StartsWith("new-message-") || Regex.IsMatch(e.Name, "^type a (new )?message", RegexOptions.IgnoreCase));

    static string Clean(Ui.Item box)
    {
        var v = (box.Value ?? "").Replace("\u200b", "").Replace("\ufeff", "").Trim();
        return Regex.IsMatch(v, "^type a (new )?message", RegexOptions.IgnoreCase) || v == box.Name ? "" : v;
    }

    /// <summary>The messages visible in the open chat, oldest first. Text is read only when asked for.</summary>
    public static List<Msg> Messages(nint h, bool withText = false) => Scan(h, ControlType.Group).Where(g => g.Id.StartsWith("message-body-"))
        .Select(g => new Msg(g.Id, g.Class.Contains("MyMessage"), withText ? Body(g) : "")).ToList();

    static string Body(Ui.Item g)
    {
        var parts = Ui.Scan(g.El, ControlType.Group, ControlType.Text, ControlType.Image);
        var content = parts.FirstOrDefault(p => p.Id.StartsWith("content-"));
        if (content == null) return g.Name;
        var texts = Ui.Scan(content.El, ControlType.Text, ControlType.Image).Select(t => t.Name.Trim()).Where(t => t != "").ToList();
        var lines = new List<string>();
        foreach (var t in texts) if (lines.LastOrDefault() != t) lines.Add(t);
        return lines.Count > 0 ? string.Join(" ", lines) : content.Name != "" ? content.Name : g.Name;
    }

    /// <summary>The latest messages from the open chat, for "what did they say".</summary>
    public async Task<string> Read(string who, int count, CancellationToken ct)
    {
        var chat = await OpenChat(who, ct);
        await Task.Delay(1200, ct);
        var all = Messages(Window(), true).TakeLast(count).ToList();
        return all.Count == 0 ? $"I see no messages in the chat with {chat}." : string.Join("\n", all.Select(m => $"{(m.Mine ? "You" : chat)}: {m.Text}"));
    }
}

public sealed record Reply(string From, string Text, string App, bool CanReply);

/// <summary>Keeps an eye out for replies, from Windows notifications and from the open Teams chat.</summary>
public class ReplyWatcher
{
    public event Action<Reply>? Got;
    public string Access { get; private set; } = "not checked yet";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Last = new();
    /// <summary>Marks our own message, so even an instant answer after it is noticed.</summary>
    public static void Sent(string chat, string id) => Last[chat] = id;
    readonly HashSet<uint> _seen = [];
    readonly List<(string key, long at)> _recent = [];
    bool _first = true;
    string _error = "";

    static bool Watched(string name) => Store.S.WatchEveryone || Store.Data.Contacts.Any(c => c.Watch && (TeamsBot.Same(c.Name, name) || c.TeamsName != "" && TeamsBot.Same(c.TeamsName, name) || TeamsBot.Fits(name, c.Name)));

    public static void Watch(string name)
    {
        var c = Store.Data.Contacts.FirstOrDefault(c => TeamsBot.Same(c.Name, name) || TeamsBot.Same(c.TeamsName, name));
        if (c == null) Store.Data.Contacts.Add(new Contact { Name = name, Watch = true }); else c.Watch = true;
        Store.Save();
    }

    public async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Store.S.WatchTeams) { await FromNotifications(); FromOpenChat(); }
                _error = "";
            }
            catch (Exception e) when (e is not OperationCanceledException) { if (_error != e.Message) Store.Log("While watching for replies: " + e.Message); _error = e.Message; }
            await Task.Delay(3000, ct);
        }
    }

    public async Task FromNotifications()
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

    public void FromOpenChat()
    {
        if (Engine.Busy && TeamsBot.ProcessName == "ms-teams") return;
        var h = TeamsBot.Window();
        if (h == 0) return;
        var chat = TeamsBot.ChatIn(Native.Title(h));
        if (chat == "" || !Watched(chat)) return;
        var last = TeamsBot.Messages(h).LastOrDefault();
        if (last == null) return;
        var known = Last.TryGetValue(chat, out var old);
        Last[chat] = last.Id;
        if (!known || old == last.Id || last.Mine) return;
        var text = TeamsBot.Messages(h, true).LastOrDefault(m => m.Id == last.Id)?.Text ?? "";
        Raise(new Reply(chat, text, "Microsoft Teams", true));
    }

    void Raise(Reply r)
    {
        // The same message can arrive both ways; tell the user once.
        var now = Environment.TickCount64;
        var text = r.Text.Length > 40 ? r.Text[..40] : r.Text;
        var key = (r.From.Split(' ')[0] + "|" + text).ToLowerInvariant();
        _recent.RemoveAll(x => now - x.at > 90_000);
        if (_recent.Any(x => x.key == key)) return;
        _recent.Add((key, now));
        Store.Log($"New message from {r.From} ({r.App})");
        Got?.Invoke(r);
    }
}
