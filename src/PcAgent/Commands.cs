using System.Text.RegularExpressions;

namespace PcAgent;

public enum Do { Routine, Things, Message, Site, App, Watch, Tidy, Speak, Read }
/// <summary>Unsure: part of the sentence was left out of the message, so always show it before sending.</summary>
public sealed record Command(Do What, string A, string B = "", bool Unsure = false);

/// <summary>Understands simple instructions without any AI. Anything else goes to the AI.</summary>
public static class Commands
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.Singleline;
    const string Answers = @"(?:repl(?:y|ies|ied)|answer(?:s|ed)?|respond(?:s|ed)?)\b";

    static readonly Regex Cut = new(@"\s*(,?\s*\band then\b|,?\s*\bthen\b|;|\n|,)\s*", I);
    // Apps are opened by name, so going through the Start menu is not needed.
    static readonly Regex Start = new(@"^(?:go\s+to|open|click(?:\s+on)?|press)\s+(?:the\s+)?start(?:\s+(?:menu|button))?$", I);
    // Watching for the answer, telling the user, reading it out and offering a reply all happen by themselves after sending.
    static readonly Regex Waiting = new(@"^(?:and\s+)?(?:if|when|once|(?:be|stay)\s+live|check|see|wait|tell\s+me|notify\s+me|let\s+me\s+know)\b.*\b" + Answers, I);
    static readonly Regex Afterwards = new(@"^(?:and\s+)?(?:(?:tell|notify|inform|alert)\s+me|let\s+me\s+know|read\b.*|reply\s+back)$", I);
    static readonly Regex Tail = new(@"(?:\s*[,.;]\s*(?:(?:and|then)\s+)*|\s+(?:and|then)\s+(?:then\s+)?)(?:(?:tell|notify|inform|alert)\s+me|let\s+me\s+know|(?:(?:be|stay)\s+live\s+and\s+)?(?:check|see))\s+(?:(?:when|if|whether|once|that)\s+)?(?:he|she|they)\s+(?:has\s+|have\s+)?" + Answers + @"(?:\s+or\s+not)?$", I);

    /// <param name="noAi">Without the AI, "check demo courses" becomes a web search instead of being handed over.</param>
    public static List<Command>? Parse(string text, Func<string, bool> isApp, IEnumerable<string> routines, bool noAi = false)
    {
        text = Regex.Replace(text.Trim(), @"^(please|hey|ok|can you|could you)[, ]+", "", I).Trim().TrimEnd('.', '?').Trim();
        if (text == "") return null;
        var names = routines.ToList();
        if (One(text, isApp, names, false) is { } single) return single;

        var bits = Cut.Split(text); // instructions at even places, what separated them at odd ones
        var all = new List<Command>(); bool waiting = false;
        for (int i = 0; i < bits.Length; i += 2)
        {
            var p = bits[i].Trim();
            if (p == "" || Start.IsMatch(p) || waiting && Afterwards.IsMatch(p)) continue;
            if (One(p, isApp, names, false) is { } c) { all.AddRange(c); continue; }
            if (Waiting.IsMatch(p)) { waiting = true; continue; }
            if (noAi && One(p, isApp, names, true) is { } search) { all.AddRange(search); continue; }
            // A comma inside the message, not a new instruction.
            if (i > 0 && bits[i - 1].Trim() == "," && all.LastOrDefault() is { What: Do.Message } last && !waiting) { all[^1] = last with { B = $"{last.B}, {p}" }; continue; }
            return null;
        }
        return all.Count == 0 || waiting && !all.Any(c => c.What == Do.Message) ? null : all;
    }

    static Command Search(string what) => new(Do.Site, "https://www.google.com/search?q=" + Uri.EscapeDataString(what.Trim()));

    static List<Command>? One(string t, Func<string, bool> isApp, List<string> routines, bool noAi)
    {
        Match m;
        if ((m = Regex.Match(t, @"^(?:run|do|start|repeat)\s+(?:the\s+)?(?:routine\s+)?(.+)$", I)).Success && routines.FirstOrDefault(r => r.Equals(m.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name) return [new(Do.Routine, name)];
        if (Regex.IsMatch(t, @"^(open|restore|start)\s+(all\s+)?my\s+(things|apps|stuff|work|day)$", I)) return [new(Do.Things, "")];
        if (Regex.IsMatch(t, @"^(tidy|clean)(\s+up)?\s+(my\s+)?downloads$", I)) return [new(Do.Tidy, "")];
        if ((m = Regex.Match(t, @"^(?:send\s+(?:a\s+)?(?:teams\s+)?message\s+to|message|msg|tell|text|ping)\s+(?<who>[^:,\n]{2,50}?)(?:\s+(?:on|in)\s+teams)?\s*(?::|,?\s+saying\s+(?:that\s+)?|,?\s+that\s+)\s*(?<msg>.+)$", I)).Success)
        {
            var who = m.Groups["who"].Value.Trim(); var msg = m.Groups["msg"].Value.Trim();
            var tail = Tail.Match(msg);
            bool left = tail.Success && tail.Index > 0;
            if (left) msg = msg[..tail.Index].Trim();
            // More instructions after the message: take them apart first.
            bool more = Regex.IsMatch(msg, @"\b(and|then)\s+(then|check|wait|open|tell me|notify|let me know|read)\b", I)
                || msg.Split(',').Skip(1).Any(x => Waiting.IsMatch(x.Trim()) || One(x.Trim(), isApp, routines, false) != null);
            if (!more && !Regex.IsMatch(who, @"^(me|us)$", I) && who.Split(' ').Length <= 4) return [new(Do.Message, who, msg.Trim('"', '\u201c', '\u201d'), left)];
            return null;
        }
        if ((m = Regex.Match(t, @"^(?:watch|wait)\s+for\s+(?:a\s+)?(?:reply|replies|message|messages)\s+from\s+(.{2,50})$", I)).Success || (m = Regex.Match(t, @"^(?:watch|wait)\s+for\s+(.{2,50}?)(?:'s)?\s+(?:reply|replies|message|messages)$", I)).Success)
            return Regex.IsMatch(m.Groups[1].Value, @"^(a|the|his|her|their|any)$", I) ? null : [new(Do.Watch, m.Groups[1].Value.Trim())];
        if ((m = Regex.Match(t, @"^read\s+(?:the\s+)?(?:last\s+)?(?:messages?|chat)\s+(?:from|with)\s+(.{2,50})$", I)).Success) return [new(Do.Read, m.Groups[1].Value.Trim())];
        if ((m = Regex.Match(t, @"^(?:say|read out)\s+(.+)$", I)).Success) return [new(Do.Speak, m.Groups[1].Value.Trim('"', ' '))];
        if ((m = Regex.Match(t, @"^(?:search|google)\s+(?:for\s+)?(.+?)(?:\s+(?:on|in)\s+(?:chrome|google))?$", I)).Success && !Regex.IsMatch(m.Groups[1].Value, @"\band\b.*\b(open|click|tell|send|compare|list|find)\b", I)) return [Search(m.Groups[1].Value)];
        if ((m = Regex.Match(t, @"^(?:go\s+to|open|visit)\s+(.+)$", I)).Success)
        {
            var what = m.Groups[1].Value.Trim();
            if (Launcher.LooksLikeSite(what)) return [new(Do.Site, what)];
            if (isApp(what)) return [new(Do.App, what)];
            var many = Regex.Split(what, @"\s*(?:,|\band\b)\s*", I).Where(x => x != "").Select(x => Launcher.LooksLikeSite(x) ? new Command(Do.Site, x) : isApp(x) ? new Command(Do.App, x) : noAi ? One(x, isApp, routines, true)?.FirstOrDefault() : null).ToList();
            if (many.Count > 1 && many.All(x => x != null)) return many.Select(x => x!).ToList();
        }
        if (noAi && (m = Regex.Match(t, @"^(?:check|find|look\s+(?:up|for)|show\s+me|see)\s+(?:out\s+)?(?:for\s+)?(?:some\s+|the\s+)?(.{3,80})$", I)).Success) return [Search(m.Groups[1].Value)];
        return null;
    }
}
