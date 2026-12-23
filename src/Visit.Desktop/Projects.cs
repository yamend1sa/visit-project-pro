using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Вкладка открытого проекта: сам проект и то, как его оставили на экране.</summary>
public sealed partial class ProjectTab(OpenProject project) : ObservableObject
{
    public OpenProject Project { get; } = project;
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string? Path { get; private set; }
    public ViewState? View { get; set; }
    public PlanPlace? Place { get; set; }
    public SceneEye? Eye { get; set; }

    /// <summary>Пояснение к имени: какая это копия. После сохранения под своим именем не нужно.</summary>
    public string? Label { get; init; }

    public string Name => Project.Path is { } p ? System.IO.Path.GetFileNameWithoutExtension(p) : Project.Editor.State.Name + Label;
    public void Refresh() => (Title, Path) = ($"{(Project.Editor.IsDirty ? "● " : "")}{Name}{(Project.ReadOnly ? Tr.T(" (только чтение)") : "")}", Project.Path ?? Tr.T("Файл ещё не выбран"));
}

/// <summary>Открытые проекты. Окно показывает один из них; остальные ждут на своих вкладках и не меняются.</summary>
public partial class MainWindow
{
    private readonly List<ProjectTab> _tabs = [];
    private ProjectTab _tab = null!;
    private bool _switching;

    private RecoveryStore NewRecovery() => new(Path.Combine(App.DataDir, "Autosave"));

    /// <summary>После показа окна: восстановление после сбоя и файлы из командной строки. Показан последний.</summary>
    public void Start(IReadOnlyList<string> files)
    {
        PlanArea.Fit();
        if (_vm.Catalog.Load() is { } broken) Warn(broken);
        if (_vm.Prices.Load() is { } lost) Warn(lost);
        // Список читается один раз, до записи своих копий.
        var store = NewRecovery();
        foreach (var copy in store.FindAbandoned())
        {
            if (Total(copy.AutosavePath) is not { } total)
            {
                Warn(Tr.F($"Автосохранённая копия от {copy.SavedAt:g} повреждена и не может быть открыта. Файл оставлен: {copy.AutosavePath}"));
                continue;
            }
            string manual = copy.OriginalPath is null ? Tr.T("Вручную проект не сохранялся.")
                : Tr.F($"Сохранённый вами файл: {copy.OriginalPath}\n{(File.Exists(copy.OriginalPath) && Total(copy.OriginalPath) is { } t ? Tr.F($"от {File.GetLastWriteTime(copy.OriginalPath):g}, кабель с запасом {t:0.##} м") : Tr.T("сейчас недоступен"))}");
            var answer = Message.YesNo(this, App.ProductName,
                Tr.F($"Программа была закрыта с несохранёнными изменениями.\n\nАвтосохранённая копия от {copy.SavedAt:g}, кабель с запасом {total:0.##} м\n\n{manual}\nОн останется как есть, пока вы не сохраните проект.\n\nОткрыть автосохранённую копию?"),
                Tr.T("Открыть копию"), Tr.T("Удалить копию"), Tr.T("Решить позже"));
            if (answer is null) continue;
            if (answer == false) { store.Discard(copy.AutosavePath); continue; }
            // Исходный файл уже занят другой вкладкой: копия сохраняется под новым именем.
            string? target = copy.OriginalPath is { } o && FindTab(o) is null ? o : null;
            if (!Load(copy.AutosavePath, target, dirty: true)) continue;
            if (Autosave(_tab)) store.Discard(copy.AutosavePath); // своя копия пишется до удаления найденной
        }
        foreach (var file in files) Load(file, file, dirty: false);
        // База клиентов открывается последней: её состояние и напоминания не задерживают проект.
        Dispatcher.BeginInvoke(StartCrm, DispatcherPriority.ApplicationIdle);
        CheckAtFirstStart();
    }

    private static double? Total(string path)
    {
        try { return Calculator.Calculate(VisitFile.Load(path).State).Total; }
        catch (VisitFileException) { return null; }
    }

    private ProjectTab? FindTab(string path) => _tabs.FirstOrDefault(t => t.Project.Path is { } p && OpenProject.Same(p, path));

    // ---------- Вкладки ----------

    /// <summary>Добавляет вкладку и показывает её. Пустой нетронутый проект уступает ей место.</summary>
    private void Add(OpenProject project, string? label = null)
    {
        var old = _tab;
        var next = new ProjectTab(project) { Label = label };
        _tabs.Insert(_tabs.IndexOf(old) + 1, next);
        Switch(next);
        if (old.Project.IsBlank && old.View is { Report: null }) { _tabs.Remove(old); old.Project.Dispose(); }
        ShowTabs();
    }

    private void Switch(ProjectTab to)
    {
        if (to == _tab) return;
        App.CommitFocusedInput();
        PlanArea.Reset();
        (_tab.View, _tab.Place, _tab.Eye) = (_vm.Capture(), PlanArea.Place, SceneArea.Eye);
        _tab = to;
        var p = to.Project;
        _vm.Open(p.Editor, p.Path, p.ReadOnly, to.View);
        if (to.Place is { } place) PlanArea.Place = place; else PlanArea.Fit();
        SceneArea.Eye = to.Eye;
        if (to.View is { } v) _vm.View = v.View;
        _vm.Status = Tr.F($"Проект «{to.Name}»");
        ShowTabs();
        _assistant?.Follow();
        _crmWindow?.Follow();
        Dispatcher.BeginInvoke(() =>
        {
            // Открытому вопросу фокус нужнее.
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) return;
            Activate();
            (_vm.IsPlan ? (IInputElement)PlanArea : SceneArea).Focus();
        }, DispatcherPriority.Input);
    }

    private void ShowTabs()
    {
        _switching = true;
        foreach (var t in _tabs) t.Refresh();
        if (ProjectTabs.ItemsSource is not IEnumerable<ProjectTab> shown || !shown.SequenceEqual(_tabs)) ProjectTabs.ItemsSource = _tabs.ToList();
        ProjectTabs.SelectedItem = _tab;
        ProjectTabs.ScrollIntoView(_tab);
        _switching = false;
    }

    private void OnProjectTab(object sender, SelectionChangedEventArgs e)
    {
        if (!_switching && ProjectTabs.SelectedItem is ProjectTab t) Switch(t);
    }

    private void Step(int by) => Switch(_tabs[(_tabs.IndexOf(_tab) + by + _tabs.Count) % _tabs.Count]);

    private void OnCloseTab(object sender, RoutedEventArgs e) => CloseTab((ProjectTab)((FrameworkElement)sender).DataContext);
    private void OnCloseProject(object sender, RoutedEventArgs e) => CloseTab(_tab);

    private void CloseTab(ProjectTab t)
    {
        if (_tabs.Count == 1 && t.Project.IsBlank || !ConfirmClose(t)) return;
        int at = _tabs.IndexOf(t);
        if (_tabs.Count == 1) _tabs.Add(new(Blank()));
        var next = t != _tab ? _tab : _tabs[at + 1 < _tabs.Count ? at + 1 : at - 1];
        Switch(next);
        _tabs.Remove(t);
        t.Project.Dispose();
        ShowTabs();
        _vm.Status = Tr.F($"Проект «{t.Name}» закрыт.");
    }

    /// <summary>Спрашивает о несохранённых правках. Проект при этом показан: видно, о чём вопрос.</summary>
    private bool ConfirmClose(ProjectTab t)
    {
        if (t == _tab) { App.CommitFocusedInput(); PlanArea.Reset(); }
        if (!t.Project.Editor.IsDirty) return true;
        Switch(t);
        return Message.YesNo(this, App.ProductName, Tr.F($"Сохранить изменения в проекте «{t.Name}»?"), Tr.T("Сохранить"), Tr.T("Не сохранять")) switch
        {
            true => Save(false),
            false => true,
            _ => false,
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // До последнего ответа ничего не закрывается: «Отмена» оставляет открытыми все проекты.
        foreach (var t in _tabs.ToList()) if (!ConfirmClose(t)) { e.Cancel = true; break; }
        if (!e.Cancel)
        {
            foreach (var t in _tabs) t.Project.Dispose();
            KeepPanels();
            SaveSettings();
            _assistant?.Close();
            _ai.Dispose();
            // Текущий проект назван последним: уже открытый файл просто показывается.
            (System.Windows.Application.Current as App)?.LetNextStart();
            if (_restart) Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [.. _tabs.Append(_tab).Select(t => t.Project.Path).OfType<string>()]));
        }
        base.OnClosing(e);
    }

    // ---------- Файл ----------

    private OpenProject Blank()
    {
        const string name = "Новый проект";
        string free = name;
        for (int n = 2; _tabs.Any(t => t.Name == free); n++) free = $"{name} {n}";
        return new(new(ProjectState.CreateNew(free)), null, NewRecovery());
    }

    /// <summary>Открывает файл на своей вкладке. Уже открытый файл второй раз не открывается: показывается его вкладка.</summary>
    /// <param name="target">Файл, в который пойдёт сохранение; null — ещё не выбран.</param>
    private bool Load(string path, string? target, bool dirty, string? label = null)
    {
        if (target is not null && FindTab(target) is { } open)
        {
            Switch(open);
            _vm.Status = Tr.F($"Проект «{open.Name}» уже открыт.");
            return true;
        }
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var (project, warnings) = OpenProject.Load(path, target, dirty, NewRecovery());
            Add(project, label);
            Mouse.OverrideCursor = null;
            _vm.Status = Tr.F($"Открыт проект «{_vm.State.Name}»{(_vm.ReadOnly ? Tr.T(" только для чтения") : "")}");
            if (warnings.Count > 0) Warn(string.Join("\n\n", warnings));
            CheckFiles(project);
            if (_vm.ReadOnly) Warn(Tr.T("Проект уже открыт в другом окне или папка недоступна для записи.\n\nОн открыт только для чтения: сохранить правки можно под другим именем."));
            return true;
        }
        catch (VisitFileException e)
        {
            Mouse.OverrideCursor = null;
            Warn(Tr.Text(e.Message));
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>Дочитывает планы остальных этажей, когда нужный уже показан, и сообщает о повреждённых.</summary>
    private async void CheckFiles(OpenProject project)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var warnings = await project.Finish();
        if (warnings.Count == 0) return;
        // Сообщение не должно появляться поверх открытого вопроса.
        while (System.Windows.Interop.ComponentDispatcher.IsThreadModal) await Task.Delay(300);
        if (_tabs.Any(t => t.Project == project)) Warn(string.Join("\n\n", warnings));
    }

    private bool Save(bool choosePath)
    {
        App.CommitFocusedInput();
        var project = _tab.Project;
        if (project.ReadOnly && !choosePath)
        {
            Warn(Tr.T("Проект открыт только для чтения. Сохраните правки под другим именем."));
            choosePath = true;
        }
        var path = project.Path;
        var state = _vm.State;
        if (choosePath || path is null)
        {
            var d = new SaveFileDialog { Filter = Filter, DefaultExt = ".visit", FileName = path is null ? state.Name : Path.GetFileName(path) };
            if (d.ShowDialog(this) != true) return false;
            path = d.FileName;
            if (FindTab(path) is { } other && other != _tab) { Warn(Tr.F($"Этот файл открыт на вкладке «{other.Name}». Выберите другое имя.")); return false; }
            state = state with { Name = Path.GetFileNameWithoutExtension(path) };
        }
        string? warning;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            warning = project.Save(path, state, BackupDir, replace: choosePath || project.Path is null);
        }
        catch (VisitFileConflictException e)
        {
            Mouse.OverrideCursor = null;
            Warn(Tr.F($"{Tr.Text(e.Message)}\n\nВаши правки остаются в этом окне. Сохраните их под другим именем и сравните файлы."));
            return Save(true);
        }
        catch (VisitFileException e)
        {
            Mouse.OverrideCursor = null;
            Warn(Tr.Text(e.Message));
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
        (_vm.FilePath, _vm.ReadOnly) = (path, project.ReadOnly);
        _vm.Status = Tr.F($"Сохранено: {path}{(warning is null ? "" : $". {warning}")}");
        ShowTabs();
        Relink(path);
        return true;
    }

    /// <summary>Пишет копию на случай сбоя. Неудача одного проекта не мешает остальным.</summary>
    private bool Autosave(ProjectTab t)
    {
        try { t.Project.Autosave(); return true; }
        catch (Exception e) when (e is VisitFileException or IOException or UnauthorizedAccessException) { _vm.Status = Tr.F($"Автосохранение проекта «{t.Name}» не выполнено: {Tr.Text(e.Message)}"); return false; }
    }

    private void OnNew(object sender, RoutedEventArgs e)
    {
        var next = new ProjectTab(Blank());
        _tabs.Insert(_tabs.IndexOf(_tab) + 1, next);
        Switch(next);
        _vm.Status = Tr.T("Создан новый проект");
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        App.CommitFocusedInput();
        var d = new OpenFileDialog { Filter = Filter, Multiselect = true };
        if (d.ShowDialog(this) == true) foreach (var file in d.FileNames) Load(file, file, dirty: false);
    }

    private void OnOpenBackup(object sender, RoutedEventArgs e)
    {
        App.CommitFocusedInput();
        var own = Path.Combine(BackupDir, _vm.State.Id.ToString("D"));
        Directory.CreateDirectory(BackupDir);
        var d = new OpenFileDialog { Filter = Filter, Title = Tr.T("Резервные копии"), InitialDirectory = Directory.Exists(own) ? own : BackupDir };
        // Копия открывается без пути, чтобы сохранение не перезаписало её или текущий файл.
        if (d.ShowDialog(this) == true) Load(d.FileName, null, dirty: true);
    }

    private void OnHistory(object sender, RoutedEventArgs e)
    {
        App.CommitFocusedInput();
        if (HistoryDialog.Ask(this, _vm.State, BackupDir, SaveCopyAs) is { } v) Load(v.Path, null, dirty: true, Tr.F($" (копия {v.SavedAt:dd.MM.yyyy HH:mm})"));
    }

    private void SaveCopyAs(ProjectVersion v)
    {
        var d = new SaveFileDialog { Filter = Filter, DefaultExt = ".visit", FileName = v.FileName };
        if (d.ShowDialog(this) != true) return;
        if (FindTab(d.FileName) is { } open) { Warn(Tr.F($"Этот файл открыт на вкладке «{open.Name}». Выберите другое имя.")); return; }
        try { File.Copy(v.Path, d.FileName, overwrite: true); _vm.Status = Tr.F($"Копия сохранена: {d.FileName}"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Warn(Tr.F($"Копия не сохранена: {Tr.Text(x.Message)}")); }
    }

    // ---------- Повторный запуск ----------

    /// <summary>Файлы, которые передал повторный запуск программы. Открываются, когда закрыт текущий вопрос.</summary>
    public async void OpenFromOutside(IReadOnlyList<string> files)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        while (System.Windows.Interop.ComponentDispatcher.IsThreadModal) await Task.Delay(300);
        App.CommitFocusedInput();
        foreach (var file in files) Load(file, file, dirty: false);
    }

    private void OnSave(object sender, RoutedEventArgs e) => Save(false);
    private void OnSaveAs(object sender, RoutedEventArgs e) => Save(true);
    private void OnExit(object sender, RoutedEventArgs e) => Close();
}
