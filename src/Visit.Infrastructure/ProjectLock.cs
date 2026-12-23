namespace Visit.Infrastructure;

/// <summary>
/// Право записи в файл проекта. Рядом с проектом держится открытый файл-замок; пока он занят, второе окно
/// открывает проект только для чтения. После сбоя замок освобождает операционная система.
/// </summary>
public sealed class ProjectLock : IDisposable
{
    private readonly FileStream? _file;

    private ProjectLock(FileStream? file, bool readOnly) { _file = file; IsReadOnly = readOnly; }

    public bool IsReadOnly { get; }

    public static ProjectLock Acquire(string projectPath)
    {
        projectPath = Path.GetFullPath(projectPath);
        string path = Path.Combine(Path.GetDirectoryName(projectPath)!, $".{Path.GetFileName(projectPath)}.lock");
        try
        {
            var f = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
            return new(f, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Замок занят другим окном либо в папку нельзя писать: в обоих случаях сохранять сюда нельзя.
            return new(null, true);
        }
    }

    public void Dispose() => _file?.Dispose();
}
