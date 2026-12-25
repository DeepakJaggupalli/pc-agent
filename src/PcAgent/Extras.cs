using System.IO;

namespace PcAgent;

/// <summary>Tidy a folder (with undo) and a short summary of the day.</summary>
public static class Extras
{
    static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["Pictures"] = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp", ".svg"],
        ["Documents"] = [".pdf", ".doc", ".docx", ".txt", ".rtf", ".odt", ".md", ".ppt", ".pptx"],
        ["Sheets"] = [".xls", ".xlsx", ".csv", ".ods"],
        ["Zips"] = [".zip", ".rar", ".7z", ".tar", ".gz"],
        ["Installers"] = [".exe", ".msi", ".msix", ".apk"],
        ["Videos"] = [".mp4", ".mkv", ".mov", ".avi", ".webm"],
        ["Music"] = [".mp3", ".wav", ".m4a", ".flac", ".ogg"]
    };
    static string UndoFile => Path.Combine(Store.Dir, "tidy-undo.json");
    public static string Folder => Store.S.TidyFolder != "" ? Store.S.TidyFolder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    public sealed record Move(string From, string To);

    public static List<Move> Plan(string folder)
    {
        if (!Directory.Exists(folder)) throw new NotFound($"the folder {folder}");
        var plan = new List<Move>();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
        {
            // Leave hidden files and anything that may still be downloading.
            if (f.Attributes.HasFlag(FileAttributes.Hidden) || DateTime.Now - f.LastWriteTime < TimeSpan.FromMinutes(10)) continue;
            var kind = Kinds.FirstOrDefault(k => k.Value.Contains(f.Extension.ToLowerInvariant())).Key;
            if (kind != null) plan.Add(new Move(f.FullName, Path.Combine(folder, kind, f.Name)));
        }
        return plan;
    }

    public static int Tidy(List<Move> plan)
    {
        var done = new List<Move>();
        foreach (var m in plan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(m.To)!);
            if (File.Exists(m.To) || !File.Exists(m.From)) continue; // never overwrite
            try { File.Move(m.From, m.To); done.Add(m); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (done.Count > 0) { Directory.CreateDirectory(Store.Dir); File.WriteAllText(UndoFile, Store.ToJson(done)); }
        Store.Log($"Tidied {done.Count} files");
        return done.Count;
    }

    public static int Undo()
    {
        if (!File.Exists(UndoFile)) return 0;
        int n = 0;
        foreach (var m in Store.FromJson<List<Move>>(File.ReadAllText(UndoFile)) ?? [])
            if (File.Exists(m.To) && !File.Exists(m.From)) { File.Move(m.To, m.From); n++; }
        File.Delete(UndoFile);
        Store.Log($"Put {n} files back");
        return n;
    }

    public static string Summary()
    {
        var file = Path.Combine(Store.Dir, $"history-{DateTime.Now:yyyy-MM}.txt");
        if (!File.Exists(file)) return "Nothing done today yet.";
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var lines = File.ReadLines(file).Where(l => l.StartsWith(today)).ToList();
        int Count(string s) => lines.Count(l => l.Contains(s));
        int jobs = Count("  Finished: "), items = Count(": done "), sent = Count("Teams message sent to"), got = Count("New message from"), failed = Count("Could not finish: ");
        if (jobs + items + sent + got + failed == 0) return "Nothing done today yet.";
        return $"Today: {jobs} jobs finished, {items} items done, {sent} Teams messages sent, {got} new messages noticed" + (failed > 0 ? $", {failed} jobs not finished." : ".");
    }
}
