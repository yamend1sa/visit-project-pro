using Visit.Application;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Открытый проект: своя история правок, файл, замок и копия на случай сбоя.</summary>
public sealed class OpenProject(ProjectEditor editor, string? path, RecoveryStore recovery) : IDisposable
{
    private ProjectState? _copied;
    private ProjectLock? _lock;
    private AttachmentReader? _files;

    public ProjectEditor Editor { get; } = editor;
    public string? Path { get; private set; } = path;
    /// <summary>Отпечаток файла при открытии или последней записи: чужая правка файла не затирается.</summary>
    public string? Stamp { get; private set; }
    public bool ReadOnly => _lock?.IsReadOnly ?? false;

    /// <summary>Пустой проект без имени файла и правок.</summary>
    public bool IsBlank => Path is null && !Editor.IsDirty && Editor.UndoTitle is null && Editor.RedoTitle is null;

    /// <param name="target">Файл, в который пойдёт сохранение; null — ещё не выбран.</param>
    /// <exception cref="VisitFileException">Файл не прочитан.</exception>
    public static (OpenProject Project, IReadOnlyList<string> Warnings) Load(string file, string? target, bool dirty, RecoveryStore recovery)
    {
        // Свой файл открывается сразу, а тяжёлые планы дочитываются следом. Чужая копия читается целиком: её могут удалить.
        if (target is not null && Same(file, target)) return Open(file, dirty, recovery);
        // Отпечаток берётся до разбора и сверяется перед каждой записью.
        string? stamp;
        try { stamp = target is not null && File.Exists(target) ? VisitFile.Stamp(target) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Файл не открыт. {e.Message}", e); }
        var (state, warnings) = VisitFile.Load(file);
        var p = new OpenProject(new(state, dirty), target, recovery) { Stamp = stamp };
        if (target is not null) p._lock = ProjectLock.Acquire(target);
        return (p, warnings);
    }

    private static (OpenProject, IReadOnlyList<string>) Open(string file, bool dirty, RecoveryStore recovery)
    {
        AttachmentReader files;
        try { files = new(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Не удалось открыть проект: {e.Message}", e); }
        catch (InvalidDataException e) { throw VisitFile.Broken(e.Message, e); }
        try
        {
            var (state, warnings) = VisitFile.Load(file, files);
            return (new(new(state, dirty), file, recovery) { _files = files, _lock = ProjectLock.Acquire(file) }, warnings);
        }
        catch { files.Dispose(); throw; }
    }

    /// <summary>Дочитывает и проверяет вложения, которые ещё не понадобились.</summary>
    /// <returns>Сообщения о повреждённых и непрочитанных вложениях.</returns>
    public async Task<IReadOnlyList<string>> Finish()
    {
        if (_files is not { } files) return [];
        await files.Finish().ConfigureAwait(false);
        Stamp ??= files.Stamp;
        return files.Failure is { } why ? [.. files.Broken, $"Файл «{System.IO.Path.GetFileName(Path)}» прочитан не до конца: {why}\n\nЧасть планов недоступна. Верните диск с файлом и откройте проект заново. Правки можно сохранить под другим именем."] : files.Broken;
    }

    /// <summary>Записывает проект. Копия на случай сбоя после записи не нужна.</summary>
    /// <param name="replace">Имя файла выбрано заново: прежнее содержимое заменяется без сверки отпечатка.</param>
    /// <returns>Предупреждение, если запись прошла не полностью.</returns>
    /// <exception cref="VisitFileException">Файл не записан, проект не изменён.</exception>
    public string? Save(string file, ProjectState state, string backups, bool replace)
    {
        // Запись заменяет файл, поэтому сначала из него забирается всё.
        Finish().GetAwaiter().GetResult();
        bool partial = _files?.Failure is not null;
        if (partial && Path is not null && Same(Path, file))
            throw new VisitFileException("При открытии файл прочитан не до конца, поэтому он не перезаписан: в нём остались недочитанные планы. Сохраните правки под другим именем.");
        var next = Path is not null && Same(Path, file) ? null : ProjectLock.Acquire(file);
        if (next?.IsReadOnly ?? ReadOnly)
        {
            next?.Dispose();
            throw new VisitFileException("Этот файл открыт в другом окне или папка недоступна для записи. Выберите другое имя.");
        }
        string? warning;
        try { warning = VisitFile.Save(file, state, backups, replace ? null : Stamp); }
        catch { next?.Dispose(); throw; }
        if (partial && _files!.Unread.Where(state.Attachments.ContainsKey).Select(id => $"«{state.Attachments[id].FileName}»").ToList() is { Count: > 0 } lost)
            warning = $"{warning} Не записаны недочитанные планы: {string.Join(", ", lost)}. Они остались в прежнем файле {Path}.".TrimStart();
        _files = null;
        if (next is not null) { _lock?.Dispose(); _lock = next; }
        Stamp = VisitFile.Stamp(file);
        if (!ReferenceEquals(state, Editor.State)) Editor.Execute("Имя проекта", _ => state);
        Path = file;
        Editor.MarkSaved(state);
        Forget();
        return warning;
    }

    /// <summary>Записывает несохранённые правки в копию на случай сбоя.</summary>
    public void Autosave()
    {
        if (!Editor.IsDirty || ReferenceEquals(_copied, Editor.State)) return;
        recovery.Write(Editor.State, Path);
        _copied = Editor.State;
    }

    private void Forget() { recovery.Clear(); _copied = null; }

    /// <summary>Закрывает проект: убирает копию на случай сбоя и освобождает файл.</summary>
    public void Dispose()
    {
        Forget();
        // Скопированное из этого проекта ещё могут вставить в другой, поэтому файл дочитывается.
        _ = _files?.Finish();
        _lock?.Dispose();
        _lock = null;
    }

    public static bool Same(string a, string b) => string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
