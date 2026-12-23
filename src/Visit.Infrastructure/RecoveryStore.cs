using System.Diagnostics;
using System.Text.Json;
using Visit.Core;

namespace Visit.Infrastructure;

public sealed record RecoveredProject(string AutosavePath, string? OriginalPath, DateTime SavedAt);

/// <summary>Автосохранение несохранённых правок и поиск копий, оставшихся после сбоя.</summary>
public sealed class RecoveryStore(string directory)
{
    private sealed record Info(string? OriginalPath, int ProcessId);

    // Отдельный файл на каждый запуск: два окна с одним проектом не затирают копии друг друга.
    private readonly string _session = Path.Combine(directory, Guid.NewGuid().ToString("N"));

    public void Write(ProjectState state, string? originalPath)
    {
        Directory.CreateDirectory(directory);
        VisitFile.Save(_session + ".visit", state);
        File.WriteAllText(_session + ".json", JsonSerializer.Serialize(new Info(originalPath, Environment.ProcessId)));
    }

    /// <summary>Удаляет копию текущего запуска после сохранения или штатного закрытия.</summary>
    public void Clear() => Discard(_session + ".visit");

    public void Discard(string autosavePath)
    {
        if (File.Exists(autosavePath)) File.Delete(autosavePath);
        string info = Path.ChangeExtension(autosavePath, ".json");
        if (File.Exists(info)) File.Delete(info);
    }

    public IReadOnlyList<RecoveredProject> FindAbandoned()
    {
        if (!Directory.Exists(directory)) return [];
        var found = new List<RecoveredProject>();
        foreach (var file in Directory.GetFiles(directory, "*.visit"))
        {
            Info? info = null;
            try { info = JsonSerializer.Deserialize<Info>(File.ReadAllText(Path.ChangeExtension(file, ".json"))); }
            catch (Exception e) when (e is IOException or JsonException) { }
            if (info is not null && info.ProcessId != Environment.ProcessId && IsRunning(info.ProcessId)) continue;
            found.Add(new(file, info?.OriginalPath, File.GetLastWriteTime(file)));
        }
        return [.. found.OrderByDescending(f => f.SavedAt)];
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            using var me = Process.GetCurrentProcess();
            return p.ProcessName == me.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }
}
