namespace PcAgent;

/// <summary>Connects the parts: one place that receives instructions and runs them.</summary>
public static class Hub
{
    public static IAsk Ask { get; private set; } = null!;
    public static TeamsBot Teams { get; private set; } = null!;
    public static Runner Runner { get; private set; } = null!;
    public static ReplyWatcher Watcher { get; } = new();
    /// <summary>Steps of the last AI job, so it can be kept as a routine.</summary>
    public static List<Step> LastSteps { get; private set; } = [];

    public static void Setup(IAsk ask)
    {
        Ask = ask;
        Teams = new TeamsBot(ask);
        Runner = new Runner(ask, Teams, Ai);
    }

    static async Task<string> Ai(string task, CancellationToken ct)
    {
        var a = new AiAgent(Ask, Teams, RunByName);
        try { return await a.Run(task, ct); }
        finally { LastSteps = a.Did; }
    }

    static async Task RunByName(string name, CancellationToken ct)
    {
        var r = Store.Data.Routines.FirstOrDefault(x => x.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new NotFound($"a routine called \"{name}\"");
        await Runner.Run(r, 0, r.Columns.Count > 0 ? r.Rows.Count : r.Times, false, ct, 1);
    }

    static string Short(string s) => s.Length > 90 ? s[..90] + "..." : s;

    public static async Task<string> Instruct(string text)
    {
        var answer = "";
        LastSteps = [];
        var ran = await Engine.Run(Short(text.Replace('\n', ' ')), async ct =>
        {
            var list = Commands.Parse(text, a => Launcher.FindApp(a) != null, Store.Data.Routines.Select(r => r.Name), !AiAgent.Ready || !Store.S.UseAi);
            if (list == null) { answer = await Ai(text, ct); return; }
            foreach (var c in list) { await Engine.Ready(ct); answer = (answer + "\n" + await One(c, ct)).Trim(); }
        });
        return ran ? answer : "I'm still busy with the last job. Press Stop first.";
    }

    static async Task<string> One(Command c, CancellationToken ct)
    {
        switch (c.What)
        {
            case Do.App: Launcher.Open(c.A); return $"Opened {c.A}.";
            case Do.Site: Launcher.OpenUrl(c.A); return "Opened it in the browser.";
            case Do.Things: await Workspace.Restore(Store.Data.Startup, ct); return "Your things are open.";
            case Do.Speak: Voice.Say(c.A); return c.A;
            case Do.Watch: ReplyWatcher.Watch(c.A); return $"I'll tell you when {c.A} writes.";
            case Do.Read: return await Teams.Read(c.A, 5, ct);
            case Do.Message:
                var chat = await Teams.Send(c.A, c.B, Store.S.AskBeforeSending, ct, c.Unsure);
                ReplyWatcher.Watch(chat);
                return $"Sent to {chat}. I'll tell you when they reply.";
            case Do.Routine: await RunByName(c.A, ct); return $"Finished {c.A}.";
            case Do.Tidy:
                var plan = Extras.Plan(Extras.Folder);
                if (plan.Count == 0) return "There is nothing to tidy.";
                if (!await Ask.Confirm("Tidy this folder?", $"{plan.Count} files in {Extras.Folder} will move into folders by type. You can undo it.", "Tidy", "Not now")) return "Left everything as it was.";
                return $"Tidied {Extras.Tidy(plan)} files.";
        }
        return "";
    }

    /// <summary>Runs a routine from the given item (counting from 0) and says how it went.</summary>
    public static async Task RunRoutine(Routine r, int from, bool quiet = false)
    {
        var total = Runner.Total(r);
        if (r.Steps.Count(s => s.On) == 0) { Ask.Tell("Nothing to run", "Show me the job first, or add steps."); return; }
        if (from >= total) { Ask.Tell("All items are done", "Add more items to the list, or set \"Start from item\" to an earlier one."); return; }
        var risky = r.Steps.Where(s => s.On && !s.AskFirst && s.Kind is StepKind.Click && Store.S.SensitiveWords.Split(',').Any(w => w.Trim() != "" && System.Text.RegularExpressions.Regex.IsMatch(s.Target?.Name ?? "", $@"\b{System.Text.RegularExpressions.Regex.Escape(w.Trim())}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))).Select(s => $"\"{s.Target!.Name}\"").Distinct().ToList();
        var many = r.UntilNoMore ? "every remaining item" : $"{total - from} item{(total - from == 1 ? "" : "s")}";
        if (!quiet && risky.Count > 0 && Store.S.AskBeforeSending && !await Ask.Confirm("Before I start", $"This will press {string.Join(" and ", risky)} for {many}, without asking each time.", "Start", "Cancel")) return;
        Runner.Result? res = null;
        var ran = await Engine.Run(r.Name, async ct => res = await Runner.Run(r, from, total, r.CheckFirst && !quiet, ct));
        if (!ran) { Ask.Tell("Busy", "I'm still busy with the last job."); return; }
        if (res == null) return;
        var text = $"{res.Done} done" + (res.Skipped.Count > 0 ? $", {res.Skipped.Count} skipped: {string.Join(", ", res.Skipped.Take(10))}" : "") + "." + (res.NoMore ? " There were no more items in the list." : "");
        Ask.Tell($"{r.Name} finished", text);
        Engine.Status($"{r.Name} finished: {text}");
    }
}
