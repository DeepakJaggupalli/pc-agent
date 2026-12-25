using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcAgent;

public enum StepKind { OpenApp, OpenUrl, Click, DoubleClick, RightClick, Type, Key, Wait, WaitFor, Notify, Speak, AskMe, TeamsMessage, RunRoutine, AskAi }

/// <summary>What a click does on the 2nd, 3rd... repeat.</summary>
public enum Follow
{
    /// <summary>The very same button or field.</summary>
    Same,
    /// <summary>The next one down the list.</summary>
    Next,
    /// <summary>The same position, for lists where finished items disappear.</summary>
    SamePlace
}

/// <summary>Where a job is in a list on screen. The next row is recognised by what it says, so finished rows may stay, leave, or leave late.</summary>
public sealed class Place
{
    /// <summary>The item, counting from 0, this row was used for.</summary>
    public int Turn { get; set; }
    public int Index { get; set; }
    public int Count { get; set; }
    public string Text { get; set; } = "";
    public string NextText { get; set; } = "";
    /// <summary>Finished rows leave the list, so the next one comes into their place. Empty means not known yet.</summary>
    public bool? Leaves { get; set; }
    // Windows' own numbers for the rows: exact, but only until the page is loaded again.
    [JsonIgnore] public string Key { get; set; } = "";
    [JsonIgnore] public string NextKey { get; set; } = "";
    [JsonIgnore] public string List { get; set; } = "";
    /// <summary>The last row did not go away, so do it once more.</summary>
    [JsonIgnore] public bool Redo { get; set; }
    public void Again() { NextText = Text; NextKey = Key; Text = Key = ""; Index--; Redo = true; }

    /// <summary>The place right after the job was shown.</summary>
    public static Place Shown(Target t) => t.RowType != "" ? new() { Index = t.RowIndex, Count = t.RowCount, Text = t.RowText, NextText = t.NextRow } : new() { Index = t.Index, Count = t.Count };
}

/// <summary>How to find one control again. Names are used first, position only when a control has no name.</summary>
public class Target
{
    public string Process { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string AppId { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string AutomationId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string ClassName { get; set; } = "";
    public int Index { get; set; }
    /// <summary>How many controls had this same name when the job was shown.</summary>
    public int Count { get; set; }
    // The repeating row this control sits in, if any.
    public string RowType { get; set; } = "";
    public int RowIndex { get; set; }
    public string ListId { get; set; } = "";
    public string ListName { get; set; } = "";
    public string ListType { get; set; } = "";
    public int ListIndex { get; set; }
    public bool IsRow { get; set; }
    public int InnerIndex { get; set; }
    /// <summary>The rows beside it have a control with the same name, such as "Approve".</summary>
    public bool SameInEachRow { get; set; }
    public int RowCount { get; set; }
    public string RowText { get; set; } = "";
    public string NextRow { get; set; } = "";
    public Place? Place { get; set; }
    public bool ByPosition { get; set; }
    public double RelX { get; set; }
    public double RelY { get; set; }

    [JsonIgnore] public bool CanFollow => RowType != "" || Ui.IsCell(Name) || Ui.IsCell(AutomationId);
    public Target Copy() => (Target)MemberwiseClone();
    public override string ToString() =>
        (ByPosition ? $"a spot in {Process}" : Name != "" ? $"\"{Trim(Name)}\"" : AutomationId != "" ? AutomationId : Type) +
        (Process != "" && !ByPosition ? $" in {Process}" : "");
    static string Trim(string s) => s.Length > 50 ? s[..50] + "..." : s;
}

public class Step
{
    public bool On { get; set; } = true;
    public StepKind Kind { get; set; }
    public Target? Target { get; set; }
    public string Text { get; set; } = "";
    public Follow Follow { get; set; }
    public bool AskFirst { get; set; }
    public bool Replace { get; set; } = true;
    /// <summary>The box still showed the text when the user went on, so it can be checked again before a button is pressed.</summary>
    public bool Holds { get; set; }
    public int WaitMs { get; set; }

    /// <summary>Editable in the step table; for clicks this is the control's name.</summary>
    [JsonIgnore]
    public string Detail
    {
        get => Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick ? Target?.Name ?? "" : Text;
        set
        {
            if (Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick) { Target ??= new(); Target.Name = value; Target.AutomationId = ""; }
            else Text = value;
        }
    }
    [JsonIgnore] public string KindName => MainWindow.NameOf(Kind);
    [JsonIgnore] public string Where => Target == null ? "" : Target.ByPosition ? Target.ToString() : Kind == StepKind.Type && Target.Name != "" ? $"{Target.Name}, {Target.Process}" : Target.Process;
    public string Describe() => Kind switch
    {
        StepKind.Click => $"Click {Target}",
        StepKind.DoubleClick => $"Double-click {Target}",
        StepKind.RightClick => $"Right-click {Target}",
        StepKind.Type => $"Type \"{Text}\"" + (Target != null ? $" into {Target}" : ""),
        StepKind.Key => $"Press {Text}",
        StepKind.OpenApp => $"Open {Text}",
        StepKind.OpenUrl => $"Go to {Text}",
        StepKind.Wait => $"Wait {Text} seconds",
        StepKind.WaitFor => $"Wait until \"{Text}\" appears",
        StepKind.TeamsMessage => $"Teams message: {Text}",
        StepKind.RunRoutine => $"Run routine {Text}",
        _ => $"{Kind}: {Text}"
    };
    public Step Copy() { var s = (Step)MemberwiseClone(); s.Target = Target?.Copy(); return s; }
}

public class Routine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New routine";
    public List<Step> Steps { get; set; } = [];
    public List<string> Columns { get; set; } = [];
    /// <summary>What was typed when the job was shown. A blank cell in the list means "same as shown".</summary>
    public Dictionary<string, string> Example { get; set; } = [];
    public List<Dictionary<string, string>> Rows { get; set; } = [];
    public int Times { get; set; } = 1;
    public bool UntilNoMore { get; set; }
    public bool CheckFirst { get; set; } = true;
    /// <summary>How many items are finished, so a stopped run can carry on.</summary>
    public int Done { get; set; }
    public override string ToString() => Name;
}

public class Contact
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>The name Teams shows, when it differs from the name used here.</summary>
    public string TeamsName { get; set; } = "";
    public bool Trusted { get; set; }
    public bool Watch { get; set; } = true;
}

public class StartupItem
{
    public bool On { get; set; } = true;
    public string Name { get; set; } = "";
    public string Open { get; set; } = "";
    public string Process { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximised { get; set; }
}

public class ScheduleItem
{
    public bool On { get; set; } = true;
    public string Routine { get; set; } = "";
    public string Time { get; set; } = "09:00";
    public string Days { get; set; } = "Mon,Tue,Wed,Thu,Fri";
    public string LastRun { get; set; } = "";
}

public class Settings
{
    public bool StartWithWindows { get; set; }
    public bool OpenThingsAtStart { get; set; } = true;
    public bool WatchTeams { get; set; } = true;
    public bool ReadAloud { get; set; }
    public bool WatchEveryone { get; set; }
    public bool RunSpoken { get; set; }
    public string WatchApps { get; set; } = "Microsoft Teams";
    public bool PauseWhenTouched { get; set; } = true;
    public bool ShowBar { get; set; } = true;
    public string Browser { get; set; } = "Chrome";
    public string TidyFolder { get; set; } = "";
    public bool Popups { get; set; } = true;
    public bool Schedules { get; set; } = true;
    public bool UseAi { get; set; } = true;
    public bool AiScreenshots { get; set; } = true;
    public bool AskBeforeSending { get; set; } = true;
    public bool KeepHistory { get; set; } = true;
    public string Model { get; set; } = "claude-opus-5-6";
    public int AiMaxTurns { get; set; } = 60;
    public string StopKey { get; set; } = "Ctrl+Alt+End";
    public string OpenKey { get; set; } = "Ctrl+Alt+Space";
    public string TalkKey { get; set; } = "Ctrl+Alt+V";
    public string Voice { get; set; } = "";
    public int VoiceSpeed { get; set; }
    public int StepDelayMs { get; set; } = 250;
    public int FindTimeoutSec { get; set; } = 12;
    public string SensitiveWords { get; set; } = "send,submit,delete,remove,pay,buy,purchase,order,transfer,confirm,approve,publish,post";
    public string EncryptedKey { get; set; } = "";
}

public class Data
{
    public Settings Settings { get; set; } = new();
    public List<Routine> Routines { get; set; } = [];
    public List<Contact> Contacts { get; set; } = [];
    public List<StartupItem> Startup { get; set; } = [];
    public List<ScheduleItem> Schedule { get; set; } = [];
}

/// <summary>Everything lives in a "data" folder beside the app, so it can be moved or deleted in one go.</summary>
public static class Store
{
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static readonly Lock Gate = new();
    public static string Dir { get; set; } = Path.Combine(AppContext.BaseDirectory, "data");
    static string FilePath => Path.Combine(Dir, "agent.json");
    public static Data Data { get; private set; } = new();
    public static Settings S => Data.Settings;
    public static event Action<string>? Logged;

    public static void Load()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(FilePath)) return;
        try { Data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath), Opt) ?? new(); }
        catch (JsonException)
        {
            // Keep the damaged file so nothing the user taught is lost silently.
            File.Copy(FilePath, FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Data = new();
            Log("Saved data could not be read. A copy was kept and settings were reset.");
        }
    }

    public static void Replace(Data d) { d.Settings.EncryptedKey = S.EncryptedKey; Data = d; Save(); }

    public static void Save()
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Opt));
            File.Move(tmp, FilePath, true);
        }
    }

    public static string ToJson<T>(T v) => JsonSerializer.Serialize(v, Opt);
    public static T? FromJson<T>(string s) => JsonSerializer.Deserialize<T>(s, Opt);

    public static void Log(string line)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}";
        if (S.KeepHistory)
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"history-{DateTime.Now:yyyy-MM}.txt"), text + Environment.NewLine);
            }
        Logged?.Invoke(text);
    }

    public static string? ApiKey
    {
        get
        {
            if (S.EncryptedKey == "") return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(S.EncryptedKey), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
        }
        set => S.EncryptedKey = string.IsNullOrWhiteSpace(value) ? "" :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
    }
}
