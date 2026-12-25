using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PcAgent;

public partial class MainWindow : Window
{
    static readonly Dictionary<StepKind, string> KindNames = new()
    {
        [StepKind.OpenApp] = "Open an app", [StepKind.OpenUrl] = "Open a website", [StepKind.Click] = "Click", [StepKind.DoubleClick] = "Double-click", [StepKind.RightClick] = "Right-click",
        [StepKind.Type] = "Type", [StepKind.Key] = "Press a key", [StepKind.Wait] = "Wait (seconds)", [StepKind.WaitFor] = "Wait for text", [StepKind.Notify] = "Show a message", [StepKind.Speak] = "Say aloud",
        [StepKind.AskMe] = "Let me do a part", [StepKind.TeamsMessage] = "Teams message", [StepKind.RunRoutine] = "Run a routine", [StepKind.AskAi] = "Ask the AI"
    };
    public static string NameOf(StepKind k) => KindNames[k];

    Routine? _r;
    DataTable? _table;
    bool _filling;
    string _saved = "";

    public MainWindow()
    {
        InitializeComponent();
        KindBox.ItemsSource = KindNames.Where(k => k.Key is not (StepKind.Click or StepKind.DoubleClick or StepKind.RightClick)).ToList();
        KindBox.SelectedIndex = 0;
        FollowCol.ItemsSource = new Dictionary<Follow, string> { [Follow.Same] = "The same one", [Follow.Next] = "Next in the list", [Follow.SamePlace] = "Same place in the list" };
        ModelBox.ItemsSource = new Dictionary<string, string> { ["claude-opus-5-6"] = "Claude Opus 5.6", ["claude-sonnet-5-6"] = "Claude Sonnet 5.6", ["claude-haiku-5-5"] = "Claude Haiku 5.5" };
        BrowserBox.ItemsSource = new[] { "Chrome", "Windows default" };
        VoiceBox.ItemsSource = new[] { "" }.Concat(VoiceNames()).ToList();
        LoadAll();
        Engine.OnStatus += s => Dispatcher.BeginInvoke(() => AddLine(s));
        Engine.OnChange += () => Dispatcher.BeginInvoke(() => { StopButton.IsEnabled = Engine.Busy; GoButton.IsEnabled = RunButton.IsEnabled = !Engine.Busy; });
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => SaveIfChanged();
        t.Start();
        Nav.SelectedIndex = 0;
    }

    static List<string> VoiceNames() { try { return Voice.Names(); } catch (Exception e) { Store.Log("No voices: " + e.Message); return []; } }

    void LoadAll()
    {
        var s = Store.S;
        PageSettings.DataContext = TeamsOptions.DataContext = AutoOpen.DataContext = SchedulesOn.DataContext = s;
        AutoStart.IsChecked = s.StartWithWindows;
        People.ItemsSource = Store.Data.Contacts; StartGrid.ItemsSource = Store.Data.Startup; ScheduleGrid.ItemsSource = Store.Data.Schedule;
        TidyBox.Text = Extras.Folder; VersionInfo.Text = "PC Agent " + typeof(App).Assembly.GetName().Version?.ToString(3);
        Fresh();
        ListRoutines(Store.Data.Routines.FirstOrDefault());
    }

    void Fresh()
    {
        AiHint.Text = AiAgent.Ready && Store.S.UseAi ? "Say it the way you would tell a person. I ask before sending or deleting anything."
            : "Simple instructions work now: open, search, message, read, run a routine. For anything else, add your AI key in Settings.";
        KeyInfo.Text = Store.ApiKey != null ? "A key is saved." : "No key saved yet.";
        KeysHint.Text = $"Stop everything: {Store.S.StopKey}";
        Listening.Text = "Keep Teams open so I can see replies. It can be behind other windows or minimised. When it is closed, I can only go by its pop-ups, which is less reliable. Windows notifications: " + Hub.Watcher.Access.TrimEnd((char)46) + ".";
        Who.ItemsSource = Store.Data.Contacts.Select(c => c.Name).ToList();
        RoutineCol.ItemsSource = Store.Data.Routines.Select(r => r.Name).ToList();
    }

    void SaveIfChanged()
    {
        try
        {
            var now = Store.ToJson(Store.Data);
            if (now == _saved) return;
            if (_saved != "") Store.Save();
            _saved = now;
        }
        catch (InvalidOperationException) { } // a list was being changed; the next tick saves it
    }

    void AddLine(string s)
    {
        Steps.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}   {s}");
        while (Steps.Items.Count > 400) Steps.Items.RemoveAt(400);
    }

    public void Show(string page) => Nav.SelectedItem = Nav.Items.Cast<ListBoxItem>().First(i => (string)i.Tag == page);

    void Nav_Changed(object s, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem { Tag: string tag }) return;
        foreach (FrameworkElement p in Pages.Children) p.Visibility = p.Name == tag ? Visibility.Visible : Visibility.Collapsed;
        Fresh();
        if (tag == "PageHistory") LoadHistory();
        if (tag == "PageTeams") People.Items.Refresh();
    }

    async void Phone_Click(object s, RoutedEventArgs e)
    {
        PhoneButton.IsEnabled = false;
        try { PhoneSays.Text = await PhoneSetup.Run(t => Dispatcher.Invoke(() => PhoneSays.Text = t + "..."), CancellationToken.None); }
        catch (Exception x) { PhoneSays.Text = x.Message; Store.Log("Phone setup: " + x.Message); }
        PhoneButton.IsEnabled = true;
    }

    // ---- Do it ----

    async void Go_Click(object s, RoutedEventArgs e) => await Go();
    void Box_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (GoButton.IsEnabled) Go_Click(s, e);
    }

    async Task Go()
    {
        var text = Box.Text.Trim();
        if (text == "") { Box.Focus(); return; }
        Tries.Visibility = Visibility.Collapsed;
        AnswerHead.Visibility = Answer.Visibility = KeepButton.Visibility = Visibility.Collapsed;
        WindowState = WindowState.Minimized;
        var said = await Hub.Instruct(text);
        if (IsVisible) { WindowState = WindowState.Normal; Activate(); }
        if (said != "")
        {
            Answer.Text = said; AnswerHead.Visibility = Answer.Visibility = Visibility.Visible;
            if (Store.S.ReadAloud) Voice.Say(said);
        }
        KeepButton.Visibility = Hub.LastSteps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Stop_Click(object s, RoutedEventArgs e) => Engine.Stop();
    void Try_Click(object s, RoutedEventArgs e) { Box.Text = (string)((Button)s).Content; Box.Focus(); Box.CaretIndex = Box.Text.Length; }
    void Talk_Click(object s, RoutedEventArgs e) => Talk();

    public async void Talk()
    {
        Show("PageDo");
        TalkButton.IsEnabled = false; TalkButton.Content = "Listening...";
        try
        {
            var said = await Voice.Listen();
            if (said != null) { Box.Text = said; Box.Focus(); if (Store.S.RunSpoken && GoButton.IsEnabled) _ = Dispatcher.BeginInvoke(Go); } else AddLine("I did not hear anything");
        }
        catch (Exception x) { Hub.Ask.Tell("I could not listen", x.Message); }
        finally { TalkButton.IsEnabled = true; TalkButton.Content = "Speak"; }
    }

    void Keep_Click(object s, RoutedEventArgs e)
    {
        var name = Box.Text.Trim().Split('\n')[0];
        var r = new Routine { Name = name.Length > 50 ? name[..50] : name, Steps = Hub.LastSteps.Select(x => x.Copy()).ToList(), Times = 1, Done = 0 };
        Store.Data.Routines.Add(r);
        KeepButton.Visibility = Visibility.Collapsed;
        ListRoutines(r); Show("PageTeach");
    }

    // ---- Show and repeat ----

    void ListRoutines(Routine? pick)
    {
        Routines.ItemsSource = null; Routines.ItemsSource = Store.Data.Routines;
        Routines.SelectedItem = pick;
        ShowRoutine(pick);
    }

    void Routines_Changed(object s, SelectionChangedEventArgs e) { if (Routines.SelectedItem is Routine r && r != _r) { KeepItems(); ShowRoutine(r); } }

    void ShowRoutine(Routine? r)
    {
        _r = r;
        RoutineArea.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible;
        NoRoutine.Visibility = r == null ? Visibility.Visible : Visibility.Collapsed;
        RoutineArea.DataContext = r;
        if (r == null) return;
        RName.Text = r.Name;
        FromBox.Text = (r.Done + 1).ToString();
        ShowTwice.IsEnabled = r.Steps.Count > 0;
        PracticeButton.Visibility = r.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StepsGrid.ItemsSource = null; StepsGrid.ItemsSource = r.Steps;
        FillItems(r);
        var total = Runner.Total(r);
        RInfo.Text = r.Steps.Count == 0 ? "Press \"Show me the job\", do it once as usual, then press Done in the strip at the top of the screen."
            : $"{r.Steps.Count} steps. " + (r.UntilNoMore ? $"{r.Done} done so far; I continue until the list on screen ends." : r.Done >= total ? $"All {total} done. Add more items to continue." : $"{Math.Min(r.Done, total)} of {total} done.");
        ItemsHint.Text = r.Columns.Count == 0 ? "Nothing is typed in this job, so there is no list. Use \"How it repeats\" to say how many."
            : "One line per item. A blank cell uses what you showed me. Put - to leave a box empty.";
    }

    void FillItems(Routine r)
    {
        _filling = true;
        _table = new DataTable();
        ItemsGrid.Columns.Clear();
        for (int i = 0; i < r.Columns.Count; i++)
        {
            _table.Columns.Add("c" + i, typeof(string));
            ItemsGrid.Columns.Add(new DataGridTextColumn { Header = r.Columns[i], Binding = new Binding($"[c{i}]"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 110, ElementStyle = (Style)FindResource("Cell") });
        }
        foreach (var row in r.Rows) _table.Rows.Add(r.Columns.Select(c => (object)row.GetValueOrDefault(c, "")).ToArray());
        ItemsGrid.ItemsSource = r.Columns.Count == 0 ? null : _table.DefaultView;
        ItemsGrid.Visibility = r.Columns.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _filling = false;
    }

    void KeepItems()
    {
        if (_r == null || _table == null || _filling || _r.Columns.Count == 0 || _table.Columns.Count != _r.Columns.Count) return;
        ItemsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _r.Rows = _table.Rows.Cast<DataRow>().Where(d => d.RowState != DataRowState.Deleted)
            .Select(d => _r.Columns.Select((c, i) => (c, v: d[i] as string ?? "")).ToDictionary(x => x.c, x => x.v)).Where(d => d.Values.Any(v => v.Trim() != "")).ToList();
    }
    void Items_Edited(object s, DataGridCellEditEndingEventArgs e) => Dispatcher.BeginInvoke(KeepItems, DispatcherPriority.Background);

    void NewRoutine_Click(object s, RoutedEventArgs e)
    {
        int n = 1; while (Store.Data.Routines.Any(r => r.Name == $"Job {n}")) n++;
        var r = new Routine { Name = $"Job {n}" };
        Store.Data.Routines.Add(r); ListRoutines(r);
    }
    void CopyRoutine_Click(object s, RoutedEventArgs e)
    {
        if (_r == null) return;
        KeepItems();
        var c = Store.FromJson<Routine>(Store.ToJson(_r))!;
        c.Id = Guid.NewGuid().ToString("N"); c.Name += " copy";
        Store.Data.Routines.Add(c); ListRoutines(c);
    }
    async void DeleteRoutine_Click(object s, RoutedEventArgs e)
    {
        if (_r == null || !await Hub.Ask.Confirm("Delete this routine?", $"\"{_r.Name}\" and its list will be removed.", "Delete", "Keep")) return;
        Store.Data.Routines.Remove(_r);
        ListRoutines(Store.Data.Routines.FirstOrDefault());
    }
    void RName_Done(object s, RoutedEventArgs e)
    {
        if (_r == null || RName.Text.Trim() == "" || RName.Text.Trim() == _r.Name) return;
        foreach (var x in Store.Data.Schedule.Where(x => x.Routine == _r.Name)) x.Routine = RName.Text.Trim();
        _r.Name = RName.Text.Trim(); Routines.Items.Refresh();
    }
    void From_Done(object s, RoutedEventArgs e)
    {
        if (_r == null) return;
        if (int.TryParse(FromBox.Text, out var n) && n >= 1) _r.Done = n - 1; else FromBox.Text = (_r.Done + 1).ToString();
    }

    /// <summary>A harmless little form, to try teaching without touching real work.</summary>
    void Practice_Click(object s, RoutedEventArgs e) { Directory.CreateDirectory(Store.Dir); System.Diagnostics.Process.Start(Environment.ProcessPath!, ["--testwindow", "practice", Path.Combine(Store.Dir, "practice.txt")])?.Dispose(); }

    async void Show_Click(object s, RoutedEventArgs e)
    {
        if (_r == null) return;
        if (_r.Steps.Count > 0 && !await Hub.Ask.Confirm("Learn it again?", "This replaces the steps and the list of this routine.", "Learn again", "Keep")) return;
        Teach(steps =>
        {
            var b = Learner.Build(_r!.Name, steps);
            _r.Steps = b.Steps; _r.Columns = b.Columns; _r.Example = b.Example; _r.Rows = b.Rows; _r.Done = 1;
            return b.Columns.Count > 0 ? "Learned it. Add the other items below, then press \"Do the rest\"." : "Learned it. Say how many under \"How it repeats\", then press \"Do the rest\".";
        });
    }
    void ShowTwice_Click(object s, RoutedEventArgs e) { if (_r != null) { KeepItems(); Teach(steps => Learner.Merge(_r, steps)); } }

    void Teach(Func<List<Step>, string> learned)
    {
        if (Engine.Busy) { Hub.Ask.Tell("Busy", "Please stop the current job first."); return; }
        Recorder rec;
        try { rec = new Recorder(); } catch (InvalidOperationException x) { Hub.Ask.Tell("I could not start watching", x.Message); return; }
        WindowState = WindowState.Minimized;
        var bar = App.TheBar;
        rec.Learned += (n, d) => bar.Say($"{n}. {d}");
        bar.Teach("I'm watching. Do the job once, then press Done.", () => End(true), () => End(false));

        async void End(bool keep)
        {
            var steps = await Task.Run(rec.Finish);
            WindowState = WindowState.Normal; Activate();
            if (!keep) return;
            if (steps.Count == 0) { Hub.Ask.Tell("Nothing learned", "I did not see any clicks or typing."); return; }
            var said = learned(steps);
            Store.Save(); ShowRoutine(_r);
            RInfo.Text = said + (rec.Notes.Count > 0 ? "\n" + string.Join("\n", rec.Notes) : "");
        }
    }

    async void Run_Click(object s, RoutedEventArgs e)
    {
        if (_r == null) return;
        KeepItems(); From_Done(s, e);
        var r = _r;
        WindowState = WindowState.Minimized;
        await Hub.RunRoutine(r, r.Done);
        if (IsVisible) { WindowState = WindowState.Normal; Activate(); }
        if (_r == r) ShowRoutine(r);
    }

    void Paste_Click(object s, RoutedEventArgs e)
    {
        if (_r == null) return;
        if (_r.Columns.Count == 0) { Hub.Ask.Tell("No list needed", "This job types nothing that changes."); return; }
        KeepItems();
        var n = Clipboard.ContainsText() ? Learner.AddRows(_r, Clipboard.GetText()) : 0;
        ShowRoutine(_r);
        RInfo.Text = n == 0 ? "Copy some rows in Excel first, then press this." : $"Added {n} items.";
    }
    void ClearItems_Click(object s, RoutedEventArgs e) { if (_r == null) return; _r.Rows = _r.Columns.Count > 0 ? [new(_r.Example)] : []; _r.Done = Math.Min(_r.Done, 1); ShowRoutine(_r); }

    void AddStep_Click(object s, RoutedEventArgs e)
    {
        if (_r == null || KindBox.SelectedValue is not StepKind k) return;
        var at = StepsGrid.SelectedIndex >= 0 ? StepsGrid.SelectedIndex + 1 : _r.Steps.Count;
        _r.Steps.Insert(at, new Step { Kind = k, Replace = false, Text = k == StepKind.Wait ? "2" : "" });
        StepsGrid.Items.Refresh(); StepsGrid.SelectedIndex = at;
    }
    void MoveStep(int by)
    {
        int i = StepsGrid.SelectedIndex;
        if (_r == null || i < 0 || i + by < 0 || i + by >= _r.Steps.Count) return;
        StepsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        (_r.Steps[i], _r.Steps[i + by]) = (_r.Steps[i + by], _r.Steps[i]);
        StepsGrid.Items.Refresh(); StepsGrid.SelectedIndex = i + by;
    }
    void Up_Click(object s, RoutedEventArgs e) => MoveStep(-1);
    void Down_Click(object s, RoutedEventArgs e) => MoveStep(1);
    void RemoveStep_Click(object s, RoutedEventArgs e) { if (_r != null && StepsGrid.SelectedItem is Step x) { StepsGrid.CommitEdit(DataGridEditingUnit.Row, true); _r.Steps.Remove(x); StepsGrid.Items.Refresh(); } }

    // ---- Teams ----

    async void Send_Click(object s, RoutedEventArgs e)
    {
        var who = Who.Text.Trim(); var what = What.Text.Trim();
        if (who == "" || what == "") { Hub.Ask.Tell("Almost", "Fill in the person and the message."); return; }
        WindowState = WindowState.Minimized;
        string sent = "";
        var ran = await Engine.Run($"Teams message to {who}", async ct => { sent = await Hub.Teams.Send(who, what, Store.S.AskBeforeSending, ct); ReplyWatcher.Watch(sent); });
        if (IsVisible) WindowState = WindowState.Normal;
        if (sent != "") { What.Clear(); People.Items.Refresh(); Hub.Ask.Tell("Sent", $"To {sent}. I'll tell you when they reply."); }
        else if (!ran) Hub.Ask.Tell("Busy", "I'm still busy with the last job.");
    }
    void AddPerson_Click(object s, RoutedEventArgs e) { Store.Data.Contacts.Add(new Contact { Name = "New person" }); People.Items.Refresh(); People.SelectedIndex = Store.Data.Contacts.Count - 1; }
    void RemovePerson_Click(object s, RoutedEventArgs e) { if (People.SelectedItem is Contact c) { People.CommitEdit(DataGridEditingUnit.Row, true); Store.Data.Contacts.Remove(c); People.Items.Refresh(); } }
    void TryPopup_Click(object s, RoutedEventArgs e) => Dialogs.Message(new Reply("Example person", "This is how a reply looks. The Reply button is left out here, because this person is not real.", "Example", false));

    // ---- Sign in ----

    void AutoStart_Click(object s, RoutedEventArgs e) { Store.S.StartWithWindows = AutoStart.IsChecked == true; Workspace.StartWithWindows(Store.S.StartWithWindows); }
    async void Capture_Click(object s, RoutedEventArgs e)
    {
        var list = await Task.Run(Workspace.Capture);
        if (Store.Data.Startup.Count > 0 && !await Hub.Ask.Confirm("Replace the list?", $"I found {list.Count} open windows. They replace the {Store.Data.Startup.Count} saved now.", "Replace", "Keep the old list")) return;
        Store.Data.Startup.Clear(); Store.Data.Startup.AddRange(list); StartGrid.Items.Refresh();
    }
    async void Restore_Click(object s, RoutedEventArgs e) => await Engine.Run("Open my things", ct => Workspace.Restore(Store.Data.Startup, ct));
    void AddStart_Click(object s, RoutedEventArgs e) { Store.Data.Startup.Add(new StartupItem { Name = "New", Open = "" }); StartGrid.Items.Refresh(); }
    void RemoveStart_Click(object s, RoutedEventArgs e) { if (StartGrid.SelectedItem is StartupItem i) { StartGrid.CommitEdit(DataGridEditingUnit.Row, true); Store.Data.Startup.Remove(i); StartGrid.Items.Refresh(); } }

    // ---- Schedule ----

    void AddSchedule_Click(object s, RoutedEventArgs e)
    {
        if (Store.Data.Routines.Count == 0) { Hub.Ask.Tell("Teach me a job first", "Schedules run routines from Show and repeat."); return; }
        Store.Data.Schedule.Add(new ScheduleItem { Routine = Store.Data.Routines[0].Name }); ScheduleGrid.Items.Refresh();
    }
    void RemoveSchedule_Click(object s, RoutedEventArgs e) { if (ScheduleGrid.SelectedItem is ScheduleItem i) { ScheduleGrid.CommitEdit(DataGridEditingUnit.Row, true); Store.Data.Schedule.Remove(i); ScheduleGrid.Items.Refresh(); } }

    // ---- History and tidy ----

    void LoadHistory()
    {
        Today.Text = Extras.Summary();
        var f = Path.Combine(Store.Dir, $"history-{DateTime.Now:yyyy-MM}.txt");
        Log.Text = File.Exists(f) ? string.Join("\n", File.ReadLines(f).TakeLast(500).Reverse()) : "";
    }
    void TidyBox_Done(object s, RoutedEventArgs e) => Store.S.TidyFolder = TidyBox.Text.Trim();
    async void Tidy_Click(object s, RoutedEventArgs e)
    {
        try
        {
            TidyBox_Done(s, e);
            var plan = Extras.Plan(Extras.Folder);
            if (plan.Count == 0) { Hub.Ask.Tell("Nothing to tidy", "There are no loose files to move."); return; }
            var parts = plan.GroupBy(m => Path.GetFileName(Path.GetDirectoryName(m.To)!)).Select(g => $"{g.Count()} to {g.Key}");
            if (await Hub.Ask.Confirm("Tidy this folder?", $"{plan.Count} files in {Extras.Folder}: {string.Join(", ", parts)}.", "Tidy", "Not now")) { Hub.Ask.Tell("Tidy-up", $"Moved {Extras.Tidy(plan)} files."); LoadHistory(); }
        }
        catch (Exception x) when (x is NotFound or IOException or UnauthorizedAccessException) { Hub.Ask.Tell("I could not tidy", x.Message); }
    }
    void Undo_Click(object s, RoutedEventArgs e) { var n = Extras.Undo(); Hub.Ask.Tell("Undo", n == 0 ? "There is nothing to undo." : $"Put {n} files back."); LoadHistory(); }

    // ---- Settings ----

    void SaveKey_Click(object s, RoutedEventArgs e) { Store.ApiKey = KeyBox.Password; KeyBox.Clear(); Store.Save(); Fresh(); }
    async void CheckKey_Click(object s, RoutedEventArgs e)
    {
        if (KeyBox.Password != "") SaveKey_Click(s, e);
        if (!AiAgent.Ready) { KeyInfo.Text = "No key saved yet."; return; }
        KeyInfo.Text = "Checking...";
        try { KeyInfo.Text = await AiAgent.Check(); } catch (Exception x) { KeyInfo.Text = x.Message; }
    }
    void Keys_Click(object s, RoutedEventArgs e) { var bad = ((App)Application.Current).SetKeys(); Hub.Ask.Tell("Shortcuts", bad == "" ? "They are ready." : bad); Fresh(); }
    async void Check_Click(object s, RoutedEventArgs e)
    {
        CheckInfo.Text = "Looking...";
        CheckInfo.Text = string.Join("\n", (await Task.Run(Doctor.Run)).Select(f => (f.ok ? "\u2713  " : "\u2013  ") + f.text));
    }
    void TryVoice_Click(object s, RoutedEventArgs e) => Voice.Say("Hello. This is how I sound.");

    void Backup_Click(object s, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { FileName = $"pc-agent-backup-{DateTime.Now:yyyy-MM-dd}.json", Filter = "PC Agent backup|*.json" };
        if (d.ShowDialog(this) != true) return;
        KeepItems();
        var copy = Store.FromJson<Data>(Store.ToJson(Store.Data))!;
        copy.Settings.EncryptedKey = ""; // the key only works on this PC and does not belong in a backup
        File.WriteAllText(d.FileName, Store.ToJson(copy));
        Hub.Ask.Tell("Backup saved", d.FileName);
    }
    async void LoadBackup_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "PC Agent backup|*.json" };
        if (d.ShowDialog(this) != true || !await Hub.Ask.Confirm("Load this backup?", "It replaces your routines, people and settings.", "Load", "Cancel")) return;
        try { Store.Replace(Store.FromJson<Data>(File.ReadAllText(d.FileName)) ?? throw new System.Text.Json.JsonException("empty")); _r = null; LoadAll(); }
        catch (Exception x) when (x is System.Text.Json.JsonException or IOException) { Hub.Ask.Tell("I could not load it", "This is not a PC Agent backup."); }
    }
    void Newer_Click(object s, RoutedEventArgs e) => Launcher.Open("https://github.com/DeepakJaggupalli/pc-agent/releases/latest");
    void OpenData_Click(object s, RoutedEventArgs e) { Directory.CreateDirectory(Store.Dir); Launcher.Open(Store.Dir); }
}
