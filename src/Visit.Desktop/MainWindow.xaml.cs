using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

public partial class MainWindow : Window
{
    private static readonly string Filter = Tr.T("Проект VISIT (*.visit)|*.visit");
    private static readonly string BackupDir = Path.Combine(App.DataDir, "Backups"), SettingsPath = Path.Combine(App.DataDir, "settings.json");

    /// <param name="LightScene">Режим 3D; null — ещё не выбран.</param>
    /// <param name="Checked">Ресурсы компьютера проверены при первом запуске.</param>
    private sealed record Settings(int AutosaveMinutes = 5, bool? LightScene = null, bool Dark = false, Layout? Panels = null, bool Checked = false, string? Language = null, Drafting? Drafting = null, bool RibbonFolded = false)
    {
        [System.Text.Json.Serialization.JsonIgnore] public Layout Place => Panels ?? new();
        [System.Text.Json.Serialization.JsonIgnore] public Drafting Draw => Drafting ?? new();
    }

    /// <summary>Поле чертежа: сетка, линейки, перекрестие, «Орто» и тёмный чертёж в тёмной теме.</summary>
    private sealed record Drafting(bool Grid = true, bool Rulers = true, bool Cross = true, bool Ortho = false, bool DarkSheet = true);

    /// <summary>Видимость и размеры панелей.</summary>
    private sealed record Layout(bool Left = true, bool Right = true, bool Bottom = true, double LeftWidth = 236, double RightWidth = 288, double BottomHeight = 210);

    private readonly MainViewModel _vm = new();
    private readonly DispatcherTimer _autosave = new();
    private Settings _settings = LoadSettings();
    private bool _restart;

    public MainWindow()
    {
        Theme.Apply(_settings.Dark);
        InitializeComponent();
        _tabs.Add(_tab = new(new(_vm.Editor, null, NewRecovery())));
        DataContext = _vm;
        PlanArea.Bind(_vm);
        SceneArea.Bind(_vm);
        _found.Bind(_vm);
        CatalogList.Bind(_vm);
        CatalogList.EstimateRequested = g => Run(() => AddGoods(this, g));
        CatalogList.DetailsRequested = OpenGoods;
        BuildRibbon();
        BindPlanField();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Title)) _tab.Refresh(); };
        Theme.Changed += () => { _vm.Repaint(); SceneArea.Repaint(); ShowDrafting(); };
        ShowTabs();
        ApplyPanels();
        BindKeys();
        BindFrame();
        _vm.LightScene = _settings.LightScene ?? false;
        _vm.BeforeScene = CheckComputer;
        _vm.AskPin = (segments, canKeep) => PinDialog.Ask(this, segments, canKeep);
        _vm.Confirm = text => Message.Agree(this, App.ProductName, text);
        // После пункта меню сочетания клавиш должны снова относиться к плану.
        AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => Dispatcher.BeginInvoke(() => (_vm.IsPlan ? (IInputElement)PlanArea : SceneArea).Focus(), DispatcherPriority.Input)), handledEventsToo: true);
        PlanArea.AutoRequested = OnAuto;
        PlanArea.PerspectiveRequested = OnCorners;
        PlanArea.RackRequested = OpenRack;
        PlanArea.ScaleSet = FindFirstWalls;
        foreach (var (code, name) in Phrases.Languages)
        {
            var item = new MenuItem { Header = name, IsChecked = code == Tr.Language };
            item.Click += (_, _) => ChooseLanguage(code);
            LanguageMenu.Items.Add(item);
        }
        // У клиента «объект» — место работ, здесь — предмет на плане; по-русски слово одно.
        if (!Tr.IsRussian) IssueColumn.Header = Tr.T("Объект плана");
        _vm.Redraw += UpdateCommands;
        UpdateCommands();
        _autosave.Tick += (_, _) => { foreach (var t in _tabs) Autosave(t); };
        _autosave.Interval = TimeSpan.FromMinutes(_settings.AutosaveMinutes);
        _autosave.Start();
    }

    private void UpdateCommands()
    {
        UndoButton.IsEnabled = _vm.Editor.UndoTitle is not null;
        UndoButton.ToolTip = Tr.Text(_vm.Editor.UndoTitle) is { } undo ? Tr.F($"Отменить: {undo} (Ctrl+Z)") : Tr.T("Отменить");
        RedoButton.IsEnabled = _vm.Editor.RedoTitle is not null;
        RedoButton.ToolTip = Tr.Text(_vm.Editor.RedoTitle) is { } redo ? Tr.F($"Повторить: {redo} (Ctrl+Y)") : Tr.T("Повторить");
        EmptyHint.Visibility = _vm.Plan is null && _vm.State.Devices.IsEmpty && _vm.Tool == Tool.Select && _vm.IsPlan ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- План ----------

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Tr.T("Планы и чертежи|*.pdf;*.dwg;*.dxf;*.jpg;*.jpeg;*.png"), Title = Tr.T("План этажа") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var data = File.ReadAllBytes(d.FileName);
            var file = new Attachment(Guid.NewGuid(), Path.GetFileName(d.FileName), VisitFile.Hash(data), data.LongLength) { Data = data };
            bool isPdf = data.AsSpan().StartsWith("%PDF"u8) || Path.GetExtension(d.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            using var pdf = isPdf ? new PdfDocument(data) : null;
            if (pdf is { PageCount: > 1 }) { ImportPages(pdf, file); return; }
            if (_vm.Plan is not null && !Message.Agree(this, App.ProductName, Tr.T("Заменить план этого этажа? Устройства и трассы сохранятся, масштаб нужно будет задать заново."), Tr.T("Заменить"))) return;
            PlanKind kind;
            double w, h;
            double? unit = null;
            if (CadImport.IsCad(d.FileName))
            {
                if (CadDialog.Ask(this, data, file.FileName) is not { } drawing) { _vm.Status = Tr.T("Импорт отменён, проект не изменён."); return; }
                (kind, w, h, unit) = (PlanKind.Cad, drawing.Width, drawing.Height, 1);
            }
            else if (pdf is not null)
            {
                kind = PlanKind.Pdf;
                (w, h) = pdf.PageSize(0);
            }
            else
            {
                kind = PlanKind.Image;
                (w, h) = PlanImages.Measure(data);
            }
            _vm.Try(Tr.T("План этажа"), s => ProjectCommands.SetPlan(s, _vm.FloorId, file, kind, 0, w, h, unit));
            PlanArea.Fit();
            _vm.Tool = unit is null ? Tool.Calibrate : Tool.Check;
            FindFirstWalls();
        }
        catch (Exception x) when (x is VisitFileException or IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException)
        {
            Warn(Tr.F($"План не загружен. {Tr.Text(x.Message)}"));
        }
    }

    /// <summary>Несколько страниц одного PDF ставятся на этажи одной правкой.</summary>
    private void ImportPages(PdfDocument pdf, Attachment file)
    {
        if (PdfPagesDialog.Ask(this, _vm.State, _vm.FloorId, pdf, file.FileName) is not { } pages) { _vm.Status = Tr.T("Импорт отменён, проект не изменён."); return; }
        var replaced = pages.Where(p => p.FloorId is { } f && _vm.State.PlanOf(f) is not null).Select(p => _vm.State.FloorTitle(p.FloorId!.Value)).ToList();
        if (replaced.Count > 0 && !Message.Agree(this, App.ProductName, Tr.F($"Заменить план: {string.Join(", ", replaced)}? Устройства и трассы сохранятся, масштаб нужно будет задать заново."), Tr.T("Заменить"))) return;
        IReadOnlyList<Guid> floors = [];
        if (!_vm.Try(pages.Count == 1 ? Tr.T("План этажа") : Tr.T("Планы этажей"), s => { (s, floors) = ProjectCommands.SetPages(s, file, s.Floors[_vm.FloorId].BuildingId, pages); return s; })) return;
        if (!floors.Contains(_vm.FloorId)) _vm.FloorId = floors[0];
        PlanArea.Fit();
        _vm.Tool = Tool.Calibrate;
        if (floors.Count > 1) _vm.Status = Tr.F($"Поставлено страниц: {floors.Count}. Задайте масштаб на каждом этаже: щёлкните два конца известного размера.");
    }

    private void OnRotate(object sender, RoutedEventArgs e)
    {
        if (_vm.Plan is not { } plan) { _vm.Status = Tr.T("Сначала загрузите план."); return; }
        _vm.Try(Tr.T("Поворот плана"), s => PlanGeometry.Rotate(s, plan.Id, 90), movesPins: true);
        PlanArea.Fit();
    }

    private void OnAddFloor(object sender, RoutedEventArgs e)
    {
        var a = InputDialog.Ask(this, Tr.T("Новый этаж"), Tr.T("Добавить"), (Tr.T("Название"), $"Этаж {_vm.State.Floors.Count + 1}"),
            (Tr.T("Отметка пола, м"), (_vm.State.Floors.Values.Max(f => f.Elevation) + 3).ToString("0.###")));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[1], out var z) || string.IsNullOrWhiteSpace(a[0])) { _vm.Status = Tr.T("Этаж не добавлен: проверьте название и отметку."); return; }
        Guid id = default;
        if (!_vm.Try(Tr.T("Новый этаж"), s => { (s, id) = ProjectCommands.AddFloor(s, a[0].Trim(), z, s.Floors[_vm.FloorId].BuildingId); return s; })) return;
        _vm.FloorId = id;
        PlanArea.Fit();
    }

    private void OnAddBuilding(object sender, RoutedEventArgs e)
    {
        var a = InputDialog.Ask(this, Tr.T("Новое здание или территория"), Tr.T("Добавить"), (Tr.T("Название"), $"Корпус {_vm.State.Buildings.Count + 1}"), (Tr.T("Первый этаж"), "Этаж 1"), (Tr.T("Отметка пола, м"), "0"));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[2], out var z) || string.IsNullOrWhiteSpace(a[0]) || string.IsNullOrWhiteSpace(a[1])) { _vm.Status = Tr.T("Здание не добавлено: проверьте названия и отметку."); return; }
        Guid id = default;
        if (!_vm.Try(Tr.T("Новое здание"), s => { (s, id) = ProjectCommands.AddBuilding(s, a[0].Trim(), a[1].Trim(), z); return s; })) return;
        _vm.FloorId = id;
        PlanArea.Fit();
    }

    private void OnEditFloor(object sender, RoutedEventArgs e)
    {
        var f = _vm.State.Floors[_vm.FloorId];
        var b = _vm.State.Buildings[f.BuildingId];
        var a = InputDialog.Ask(this, Tr.T("Этаж и здание"), Tr.T("Применить"), (Tr.T("Здание"), b.Name), (Tr.T("Этаж"), f.Name), (Tr.T("Отметка пола, м"), f.Elevation.ToString("0.###")));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[2], out var z) || string.IsNullOrWhiteSpace(a[0]) || string.IsNullOrWhiteSpace(a[1])) { _vm.Status = Tr.T("Этаж не изменён: проверьте названия и отметку."); return; }
        _vm.Try(Tr.T("Свойства этажа"), s => s with
        {
            Buildings = s.Buildings.SetItem(b.Id, b with { Name = a[0].Trim() }),
            Floors = s.Floors.SetItem(f.Id, f with { Name = a[1].Trim(), Elevation = z }),
        });
    }

    private void OnDeleteFloor(object sender, RoutedEventArgs e) => _vm.Try(Tr.T("Удаление этажа"), s => ProjectCommands.DeleteFloor(s, _vm.FloorId));

    private void OnDrawingScale(object sender, RoutedEventArgs e)
    {
        if (_vm.Plan is not { } plan) { _vm.Status = Tr.T("Сначала загрузите план."); return; }
        if (plan.Kind == PlanKind.Cad) { _vm.Status = Tr.T("Размеры чертежа DWG и DXF берутся из файла."); return; }
        // У PDF размер листа известен из файла: пункт — 1/72 дюйма.
        var a = InputDialog.Ask(this, Tr.T("Масштаб чертежа"), Tr.T("Задать масштаб"), (Tr.T("Знаменатель масштаба, 1:"), "100"),
            (Tr.T("Ширина листа целиком, мм"), plan.Kind == PlanKind.Pdf ? (plan.Width * 25.4 / 72).ToString("0.#") : "420"));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[0], out var n) || !NumberConverter.TryParse(a[1], out var mm)) { _vm.Status = Tr.T("Масштаб не изменён: введите числа."); return; }
        if (!_vm.Try(Tr.T("Масштаб чертежа"), s => PlanGeometry.SetDrawingScale(s, plan.Id, n, mm), movesPins: true)) return;
        PlanArea.Fit();
        _vm.Tool = Tool.Check;
        FindFirstWalls();
    }

    private void OnPerspective(object sender, RoutedEventArgs e)
    {
        if (_vm.Plan is not { Kind: PlanKind.Image }) { _vm.Status = Tr.T("Перспектива исправляется только у фотографии JPG или PNG."); return; }
        _vm.Tool = Tool.Perspective;
    }

    private void OnCorners(IReadOnlyList<Point2> corners)
    {
        var plan = _vm.Plan!;
        var a = InputDialog.Ask(this, Tr.T("Исправление перспективы"), Tr.T("Исправить"), (Tr.T("Ширина отмеченного прямоугольника, м (или мм, см)"), ""), (Tr.T("Высота прямоугольника, м (или мм, см)"), ""));
        if (a is null) return;
        if (!NumberConverter.TryParseLength(a[0], out var w) || !NumberConverter.TryParseLength(a[1], out var h) || w <= 0 || h <= 0) { _vm.Status = Tr.T("Фото не изменено: размеры не распознаны."); return; }
        var s = _vm.State;
        bool used = s.Devices.Values.Any(x => x.FloorId == plan.FloorId) || s.Nodes.Values.Any(x => x.FloorId == plan.FloorId) || s.PlanObjects.Values.Any(x => x.FloorId == plan.FloorId);
        if (used && !_vm.Confirm(Tr.T("На этаже уже есть объекты. После исправления фото они останутся на своих координатах и могут не совпасть с планом.\n\nПродолжить?"))) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var (data, pw, ph) = PlanImages.Rectify(s.Attachments[plan.AttachmentId].Data!, corners, w, h);
            var file = new Attachment(Guid.NewGuid(), Path.GetFileNameWithoutExtension(s.Attachments[plan.AttachmentId].FileName) + Tr.T(" (выпрямлено).jpg"), VisitFile.Hash(data), data.LongLength) { Data = data };
            _vm.Try(Tr.T("Исправление перспективы"), x => ProjectCommands.SetPlan(x, plan.FloorId, file, PlanKind.Image, 0, pw, ph, w / pw));
        }
        catch (Exception x) when (x is DomainException or NotSupportedException or IOException or OutOfMemoryException or FileFormatException) { _vm.Status = Tr.F($"Фото не изменено. {Tr.Text(x.Message)}"); return; }
        finally { Mouse.OverrideCursor = null; }
        _vm.Tool = Tool.Check;
        PlanArea.Fit();
    }

    private void OnFit(object sender, RoutedEventArgs e) => FitView();
    private void FitView() { if (_vm.IsPlan) PlanArea.Fit(); else SceneArea.Fit(); }

    // ---------- Модель и расчётный вид ----------

    private void OnToggleModel(object sender, RoutedEventArgs e) => _vm.View = _vm.IsPlan ? CenterView.Model : CenterView.Plan;
    private void OnCameraView(object sender, RoutedEventArgs e) => _vm.View = CenterView.Camera;
    private void OnFocusSelected(object sender, RoutedEventArgs e) => SceneArea.FocusSelected();
    private void OnTurnAround(object sender, RoutedEventArgs e) => SceneArea.TurnAround();
    private void OnLightScene(object sender, RoutedEventArgs e) { ComputerNote.Visibility = Visibility.Collapsed; _settings = _settings with { LightScene = _vm.LightScene }; SaveSettings(); }

    /// <summary>При первом запуске программы проверяет ресурсы. Замечания показаны полосой над планом и работе не мешают.</summary>
    private async void CheckAtFirstStart()
    {
        if (_settings.Checked || _settings.LightScene is not null) return;
        var why = (await Dispatcher.InvokeAsync(Computer.Read, DispatcherPriority.ApplicationIdle)).Weak(0);
        _settings = _settings with { Checked = true };
        SaveSettings();
        if (why.Count == 0) { _vm.Status = Tr.T("Компьютер проверен: для плана и 3D ресурсов достаточно."); return; }
        ComputerText.Text = Tr.F($"Компьютер проверен. 3D может работать медленно: {string.Join("; ", why)}. В облегчённом режиме объекты и порты те же, но нет подложки, прозрачности и сглаживания.");
        ComputerNote.Visibility = Visibility.Visible;
    }

    private void OnNoteLight(object sender, RoutedEventArgs e) => ChooseScene(true);
    private void OnNoteFull(object sender, RoutedEventArgs e) => ChooseScene(false);
    private void OnNoteClose(object sender, RoutedEventArgs e) => ComputerNote.Visibility = Visibility.Collapsed;

    private void ChooseScene(bool light)
    {
        ComputerNote.Visibility = Visibility.Collapsed;
        _vm.LightScene = light;
        _settings = _settings with { LightScene = light };
        if (SaveSettings()) _vm.Status = light ? Tr.T("3D откроется в облегчённом режиме. Режим можно сменить над моделью.") : Tr.T("3D откроется в обычном режиме. Режим можно сменить над моделью.");
    }

    /// <summary>При первом открытии 3D спрашивает о режиме, если он ещё не выбран: здесь учтён и размер проекта. Режим можно сменить над моделью.</summary>
    private void CheckComputer()
    {
        if (_settings.LightScene is not null) return;
        ComputerNote.Visibility = Visibility.Collapsed;
        var why = Computer.Read().Weak(_vm.State.Devices.Values.Count(d => d.Type == DeviceType.Camera));
        _vm.LightScene = why.Count > 0 && Message.YesNo(this, App.ProductName, Tr.F($"3D может работать медленно: {string.Join("; ", why)}.\n\nВключить облегчённый режим? Объекты и порты в нём те же, отключаются подложка, прозрачность и сглаживание. Режим можно сменить над моделью."), Tr.T("Включить"), Tr.T("Не включать"), cancel: null) == true;
        _settings = _settings with { LightScene = _vm.LightScene };
        SaveSettings();
    }

    private async void OnBenchmark(object sender, RoutedEventArgs e)
    {
        if (!_vm.Confirm(Tr.T("Замер займёт около минуты: сохранение и открытие копии, пересчёты, показ модели в двух режимах. Проект не изменится. Не пользуйтесь программой до окончания."))) return;
        CheckComputer();
        IsEnabled = false;
        string text;
        try { text = await Benchmark.Run(_vm, SceneArea, new Progress<string>(t => _vm.Status = Tr.F($"Замер: {t}"))); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or VisitFileException) { _vm.Status = Tr.F($"Замер не выполнен. {Tr.Text(x.Message)}"); return; }
        finally { IsEnabled = true; }
        _vm.Status = Tr.T("Замер выполнен.");
        var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Width = 760, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 0, 0, 12) };
        if (InputDialog.Shell(this, Tr.T("Замер быстродействия"), new StackPanel { Margin = new(18), Children = { box } }, Tr.T("Сохранить в файл…")).ShowDialog() != true) return;
        var d = new SaveFileDialog { Filter = Tr.T("Текст (*.txt)|*.txt"), FileName = $"Замер {_vm.State.Name}.txt".Replace(':', ' ') };
        if (d.ShowDialog(this) != true) return;
        try { File.WriteAllText(d.FileName, text, new System.Text.UTF8Encoding(true)); _vm.Status = Tr.F($"Сохранено: {d.FileName}"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { _vm.Status = Tr.F($"Отчёт не сохранён. {Tr.Text(x.Message)}"); }
    }

    // ---------- Правка и параметры ----------

    private void OnUndo(object sender, RoutedEventArgs e) { PlanArea.Reset(); _vm.Editor.Undo(); }
    private void OnRedo(object sender, RoutedEventArgs e) { PlanArea.Reset(); _vm.Editor.Redo(); }
    private void OnDelete(object sender, RoutedEventArgs e) => _vm.DeleteSelected();

    private void OnSlack(object sender, RoutedEventArgs e)
    {
        if (SlackDialog.Ask(this, _vm.State.Slack) is { } slack && slack != _vm.State.Slack) _vm.Try(Tr.T("Запас кабеля"), s => s with { Slack = slack });
    }

    private void OnAuto(Guid from, Guid to)
    {
        try
        {
            if (RouteDialog.Ask(this, _vm, from, to) is not { } v) return;
            if (_vm.Try(Tr.F($"Автотрасса: {Tr.Low(AutoRoute.ModeName(v.Mode))}"), _ => v.State)) _vm.Selection = new(SelectionKind.Line, v.LineId);
        }
        catch (DomainException x) { _vm.Status = Tr.Text(x.Message); }
    }

    private void Edit(string title, Func<Window, ProjectState, ProjectState?> ask)
    {
        if (ask(this, _vm.State) is { } next) _vm.Try(title, _ => next);
    }

    private void OnCables(object sender, RoutedEventArgs e) => Edit(Tr.T("Типы кабеля"), TableDialog.Cables);
    private void OnTrayTypes(object sender, RoutedEventArgs e) => Edit(Tr.T("Типы лотков"), TableDialog.Trays);
    private void OnNorms(object sender, RoutedEventArgs e) => Edit(Tr.T("Нормы расхода"), TableDialog.Norms);
    private void OnStock(object sender, RoutedEventArgs e) => Edit(Tr.T("Бухты и отрезки"), TableDialog.Stock);
    private void OnMark(object sender, RoutedEventArgs e) => _vm.Try(Tr.T("Маркировка линий"), ProjectCommands.MarkLines);

    private void OnCosts(object sender, RoutedEventArgs e)
    {
        var c = _vm.State.Costs;
        var a = InputDialog.Ask(this, Tr.T("Цены проходов"), Tr.T("Применить"), (Tr.T("Проход сквозь стену, ₸"), c.Wall.ToString("0.##")), (Tr.T("Проход сквозь перекрытие, ₸"), c.Slab.ToString("0.##")));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[0], out var wall) || !NumberConverter.TryParse(a[1], out var slab) || wall < 0 || slab < 0) { _vm.Status = Tr.T("Цены не изменены: нужны неотрицательные числа."); return; }
        _vm.Try(Tr.T("Цены проходов"), s => s with { Costs = new(wall, slab) });
    }

    private void OnAdjust(object sender, RoutedEventArgs e)
    {
        if (MaterialGrid.SelectedItem is not MaterialRow row) { _vm.Status = Tr.T("Выделите строку ведомости."); return; }
        var a = InputDialog.Ask(this, row.Name, Tr.T("Применить"), (Tr.F($"Поправка к расчёту {row.Calculated:0.##} {row.Unit} (0 — убрать)"), row.Adjustment.ToString("0.###")), (Tr.T("Причина"), row.Note));
        if (a is null) return;
        if (!NumberConverter.TryParse(a[0], out var delta)) { _vm.Status = Tr.T("Поправка не изменена: нужно число."); return; }
        _vm.Try(Tr.T("Поправка материала"), s => ProjectCommands.SetAdjustment(s, row, delta, a[1].Trim()));
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        var s = _vm.State;
        var r = _vm.Editor.Result;
        Export((Tabs.SelectedItem as TabItem)?.Tag switch
        {
            "trays" => Tables.Trays(r), "materials" => Tables.MaterialList(_vm.Materials), "cuts" => Tables.Cutting(_vm.Cuts), "issues" => Tables.Issues(_vm.Issues),
            "equipment" => Tables.Equipment(s), "ports" => Tables.Ports(s, _vm.Net), "archive" => Tables.Video(s), "estimate" => Tables.Estimate(_vm.Estimate), "purchase" => Tables.Purchases(_vm.Estimate), _ => Tables.Journal(s, r, _vm.Net),
        });
    }

    private void OnExportNeed(object sender, RoutedEventArgs e) => Export(Tables.Need(_vm.State));

    private void Export(Table table)
    {
        var d = new SaveFileDialog { Filter = Tr.T("Таблица CSV (*.csv)|*.csv"), FileName = $"{_vm.State.Name} — {table.Title}.csv", Title = Tr.F($"Выгрузка: {table.Title}") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(d.FileName, Tables.ToCsv(table));
            _vm.Status = Tr.F($"Выгружено: {Tr.Text(table.Title)}, строк {table.Rows.Count}");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Warn(Tr.F($"Таблица не сохранена. {Tr.Text(x.Message)}")); }
    }

    private void OnAutosaveInterval(object sender, RoutedEventArgs e)
    {
        var a = InputDialog.Ask(this, Tr.T("Автосохранение"), Tr.T("Применить"), (Tr.T("Интервал, минут (от 1 до 60)"), _settings.AutosaveMinutes.ToString()));
        if (a is null) return;
        if (!int.TryParse(a[0], out var m) || m is < 1 or > 60) { _vm.Status = Tr.T("Интервал не изменён: введите целое число от 1 до 60."); return; }
        _settings = _settings with { AutosaveMinutes = m };
        _autosave.Interval = TimeSpan.FromMinutes(m);
        if (SaveSettings()) _vm.Status = Tr.F($"Автосохранение каждые {m} мин.");
    }

    // Подписи берутся из словаря при создании окон, поэтому язык меняет перезапуск: несохранённую работу защищает обычный вопрос при закрытии.
    private void ChooseLanguage(string code)
    {
        if (code == (_settings.Language ?? Phrases.Russian) && code == Tr.Language) return;
        _settings = _settings with { Language = code };
        if (!SaveSettings()) return;
        if (code == Tr.Language) { _vm.Status = Tr.T("Язык программы не изменится."); return; }
        string name = Phrases.Languages.First(l => l.Code == code).Name;
        _vm.Status = Tr.F($"Язык «{name}» включится при следующем запуске.");
        if (!Message.Agree(this, App.ProductName, Tr.F($"Язык «{name}» включится после перезапуска программы.\n\nПерезапустить сейчас? Программа предложит сохранить правки и снова откроет эти проекты."), Tr.T("Перезапустить"), Tr.T("Позже"))) return;
        _restart = true;
        Close();
        _restart = false;
    }

    public static string? SavedLanguage => LoadSettings().Language;

    private bool SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings));
            return true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { _vm.Status = Tr.F($"Настройка действует до закрытия программы: {Tr.Text(x.Message)}"); return false; }
    }

    private static Settings LoadSettings()
    {
        try
        {
            if (JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) is { AutosaveMinutes: >= 1 and <= 60 } s) return s;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    private void OnAbout(object sender, RoutedEventArgs e) => Message.Tell(this, Tr.T("О программе"),
        Tr.F($"{App.ProductName}\nВерсия {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}\n\nРедактор планов и расчёт кабеля. Работает без интернета.\n\nVISIT SERVICE"));

    private void Warn(string text) => Message.Tell(this, App.ProductName, text, warning: true);
}
