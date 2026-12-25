using System.Text.RegularExpressions;

namespace PcAgent;

public enum Do { Routine, Things, Message, Site, App, Watch, Tidy, Speak, Read }
public sealed record Command(Do What, string A, string B = "");

/// <summary>Understands simple instructions without any AI. Anything else goes to the AI.</summary>
public static class Commands
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    public static List<Command>? Parse(string text, Func<string, bool> isApp, IEnumerable<string> routines)
    {
        text = Regex.Replace(text.Trim(), @"^(please|hey|ok|can you|could you)[, ]+", "", I).Trim().TrimEnd('.', '?').Trim();
        if (text == "") return null;
        var names = routines.ToList();
        if (One(text, isApp, names) is { } single) return single;
        var parts = Regex.Split(text, @"\s*(?:,?\s*\band then\b|,?\s*\bthen\b|;|\n)\s*", I).Where(p => p != "").ToList();
        if (parts.Count < 2) return null;
        var all = new List<Command>();
        foreach (var p in parts) { if (One(p, isApp, names) is not { } c) return null; all.AddRange(c); }
        return all;
    }

    static List<Command>? One(string t, Func<string, bool> isApp, List<string> routines)
    {
        Match m;
        if ((m = Regex.Match(t, @"^(?:run|do|start|repeat)\s+(?:the\s+)?(?:routine\s+)?(.+)$", I)).Success && routines.FirstOrDefault(r => r.Equals(m.Groups[1].Value.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name) return [new(Do.Routine, name)];
        if (Regex.IsMatch(t, @"^(open|restore|start)\s+(all\s+)?my\s+(things|apps|stuff|work|day)$", I)) return [new(Do.Things, "")];
        if (Regex.IsMatch(t, @"^(tidy|clean)(\s+up)?\s+(my\s+)?downloads$", I)) return [new(Do.Tidy, "")];
        if ((m = Regex.Match(t, @"^(?:send\s+(?:a\s+)?(?:teams\s+)?message\s+to|message|msg|tell|text|ping)\s+(?<who>[^:,\n]{2,50}?)(?:\s+(?:on|in)\s+teams)?\s*(?::|,?\s+saying\s+(?:that\s+)?|,?\s+that\s+)\s*(?<msg>.+)$", I)).Success)
        {
            var who = m.Groups["who"].Value.Trim(); var msg = m.Groups["msg"].Value.Trim();
            // "... and then tell me when he replies" is more than a message.
            bool more = Regex.IsMatch(msg, @"\b(and|then)\s+(then|check|wait|open|tell me|notify|let me know|read)\b", I);
            if (!more && !Regex.IsMatch(who, @"^(me|us)$", I) && who.Split(' ').Length <= 4) return [new(Do.Message, who, msg.Trim('"', '\u201c', '\u201d'))];
            return null;
        }
        if ((m = Regex.Match(t, @"^(?:watch|wait)\s+for\s+(?:a\s+)?(?:reply|replies|message|messages)\s+from\s+(.{2,50})$", I)).Success || (m = Regex.Match(t, @"^(?:watch|wait)\s+for\s+(.{2,50}?)(?:'s)?\s+(?:reply|replies|message|messages)$", I)).Success) return [new(Do.Watch, m.Groups[1].Value.Trim())];
        if ((m = Regex.Match(t, @"^read\s+(?:the\s+)?(?:last\s+)?(?:messages?|chat)\s+(?:from|with)\s+(.{2,50})$", I)).Success) return [new(Do.Read, m.Groups[1].Value.Trim())];
        if ((m = Regex.Match(t, @"^(?:say|read out)\s+(.+)$", I)).Success) return [new(Do.Speak, m.Groups[1].Value.Trim('"', ' '))];
        if ((m = Regex.Match(t, @"^(?:search|google)\s+(?:for\s+)?(.+?)(?:\s+(?:on|in)\s+(?:chrome|google))?$", I)).Success && !Regex.IsMatch(m.Groups[1].Value, @"\band\b.*\b(open|click|tell|send|compare|list|find)\b", I)) return [new(Do.Site, "https://www.google.com/search?q=" + Uri.EscapeDataString(m.Groups[1].Value.Trim()))];
        if ((m = Regex.Match(t, @"^(?:go\s+to|open|visit)\s+(.+)$", I)).Success)
        {
            var what = m.Groups[1].Value.Trim();
            if (Launcher.LooksLikeSite(what)) return [new(Do.Site, what)];
            if (isApp(what)) return [new(Do.App, what)];
            var many = Regex.Split(what, @"\s*(?:,|\band\b)\s*", I).Where(x => x != "").ToList();
            if (many.Count > 1 && many.All(x => Launcher.LooksLikeSite(x) || isApp(x))) return many.Select(x => new Command(Launcher.LooksLikeSite(x) ? Do.Site : Do.App, x)).ToList();
        }
        return null;
    }
}
