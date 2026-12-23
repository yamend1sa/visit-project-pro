using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Команды этапа 3: каталог, подбор, сеть, архив, шкафы, импорт и исправления.</summary>
public partial class MainWindow
{
    private Device? Current => _vm.Selection.Kind == SelectionKind.Device ? _vm.State.Devices.GetValueOrDefault(_vm.Selection.Id) : null;

    /// <summary>Открывает окно; причину отказа показывает в строке состояния.</summary>
    private void Run(Action action)
    {
        App.CommitFocusedInput();
        try { action(); }
        catch (DomainException x) { _vm.Status = Tr.Text(x.Message); }
    }

    private void OnCatalog(object sender, RoutedEventArgs e) => Run(() => CatalogWindow.Browse(this, _vm));

    private void SetModel(Device d, EquipmentModel m, double? focal = null)
    {
        if (!_vm.Try(Tr.F($"Модель: {m.Title}"), s =>
        {
            s = EquipmentEditor.SetModel(s, d.Id, m, _vm.Catalog.Photo(m));
            return focal is null ? s : s with { Devices = s.Devices.SetItem(d.Id, s.Devices[d.Id] with { Info = s.Devices[d.Id].Info with { FocalMm = focal } }) };
        })) return;
        _vm.LastModels[m.Type] = m;
        _vm.Status = Tr.F($"{d.Name}: {m.Title}. Следующие устройства этого типа получат ту же модель.");
    }

    private void OnPickModel(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Current is not { } d) return;
        // Дополнения к типу каталога: у каждого типа свой раздел.
        if (CatalogWindow.Pick(this, _vm, d.Type) is { } m) SetModel(d, m);
    });

    private void OnEditModel(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Current is not { } d || _vm.State.ModelOf(d) is not { } m) return;
        int count = _vm.State.Devices.Values.Count(x => x.Info.ModelId == m.Id);
        if (CatalogWindow.Edit(this, m, count) is { } next) _vm.Try(Tr.T("Характеристики модели"), s => s with { Models = s.Models.SetItem(m.Id, next) });
    });

    private void OnPickCamera(object sender, RoutedEventArgs e) => Run(() =>
    {
        var camera = Current is { Type: DeviceType.Camera } c ? c : null;
        var zone = _vm.Selection.Kind == SelectionKind.PlanObject && _vm.State.PlanObjects.GetValueOrDefault(_vm.Selection.Id) is { Kind: PlanObjectKind.Zone } z ? z
            : camera is null ? null : _vm.State.PlanObjects.Values.FirstOrDefault(o => o.Kind == PlanObjectKind.Zone && o.FloorId == camera.FloorId && Shapes.Contains(o.Points, new(camera.X, camera.Y)));
        // Расстояние по умолчанию — до самого дальнего угла зоны.
        double distance = zone is null ? 10 : zone.Points.Max(p => p.DistanceTo(camera is null ? zone.Points[0] : new(camera.X, camera.Y)));
        if (PlannerDialogs.Cameras(this, _vm, Math.Round(distance, 1), zone?.Purpose ?? ViewLevel.Recognition, zone?.Dark == true) is not { } v) return;
        if (v.Fits == false && !_vm.Confirm(Tr.F($"«{v.Model.Title}» не подходит по условиям: {string.Join("; ", Tr.Text(v.Reasons))}.\n\nВсё равно выбрать?"))) return;
        if (camera is not null) { SetModel(camera, v.Model, v.FocalMm); return; }
        _vm.LastModels[DeviceType.Camera] = v.Model;
        _vm.Tool = Tool.Camera;
        _vm.Status = Tr.F($"Выбрана {v.Model.Title}. Щёлкните места установки, Esc — закончить.");
    });

    private void OnLayout(object sender, RoutedEventArgs e) => Run(() =>
    {
        var zones = _vm.State.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone && o.FloorId == _vm.FloorId).ToList();
        var zone = zones.FirstOrDefault(z => _vm.Selection == new Selection(SelectionKind.PlanObject, z.Id)) ?? (zones.Count == 1 ? zones[0] : null);
        if (zone is null) throw new DomainException(zones.Count == 0 ? Tr.T("Сначала начертите зону наблюдения (N).") : Tr.T("Выделите зону наблюдения: щёлкните её границу или подпись."));
        if (PlannerDialogs.Layout(this, _vm, zone) is { } v && _vm.Try(Tr.F($"Расстановка камер: {v.Cameras.Count}"), s => ProjectCommands.AddCameras(s, zone.FloorId, v))) _vm.LastModels[DeviceType.Camera] = v.Model;
    });

    private void OnAdvice(object sender, RoutedEventArgs e) => Run(() =>
    {
        var advice = CabinetAdvice.For(_vm.State, _vm.AllModels);
        string title = Tr.T("Оборудование шкафа"), notes = string.Join("\n\n", advice.Notes.Select(Tr.Text));
        if (advice.Items.Count == 0) { Message.Tell(this, title, notes); return; }
        static TextBlock Line(string text, bool muted) => muted ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) }.Use(TextBlock.ForegroundProperty, "Muted") : new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        var panel = new StackPanel { Margin = new(18), Width = 560 };
        var boxes = advice.Items.Select(i => new CheckBox { IsChecked = true, Tag = i, Margin = new(0, 0, 0, 12), VerticalContentAlignment = VerticalAlignment.Top, Content = new StackPanel { Width = 530, Children = { Line(Tr.Text(i.Title), false), Line(Tr.Text(i.Why), true) } } }).ToList();
        foreach (var b in boxes) panel.Children.Add(b);
        if (notes.Length > 0) { var t = Line(notes, true); t.Margin = new(0, 0, 0, 14); panel.Children.Add(t); }
        if (InputDialog.Shell(this, title, panel, Tr.T("Добавить в шкаф")).ShowDialog() != true) return;
        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (CabinetAdvice.Item)b.Tag).ToList();
        if (chosen.Count > 0) _vm.Try(Tr.F($"Оборудование шкафа: {chosen.Count}"), s => advice.Apply(s, chosen));
    });

    private void OnPickBattery(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Current is not { Type: DeviceType.Ups } d || CatalogWindow.Pick(this, _vm, DeviceType.Battery) is not { } m) return;
        _vm.Try(Tr.T("Аккумулятор ИБП"), s =>
        {
            s = EquipmentEditor.AddModel(s, m, _vm.Catalog.Photo(m));
            var x = s.Devices[d.Id];
            return EquipmentEditor.Prune(s with { Devices = s.Devices.SetItem(d.Id, x with { Info = x.Info with { BatteryModelId = m.Id, BatteryCount = Math.Max(1, x.Info.BatteryCount) } }) });
        });
    });

    private void OnPickSfp(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.Selection.Kind != SelectionKind.Line || CatalogWindow.Pick(this, _vm, DeviceType.Sfp) is not { } m) return;
        var id = _vm.Selection.Id;
        _vm.Try(Tr.T("SFP-модули линии"), s => { s = EquipmentEditor.AddModel(s, m, _vm.Catalog.Photo(m)); return EquipmentEditor.Prune(s with { Lines = s.Lines.SetItem(id, s.Lines[id] with { SfpModelId = m.Id }) }); });
    });

    private void OnReplaceDevice(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Current is not { } d) return;
        if (EquipmentEditor.IsPart(d.Type) || CatalogWindow.Pick(this, _vm, d.Type) is not { } m) return;
        Guid fresh = default;
        if (_vm.Try(Tr.F($"Замена: {d.Name}"), s => { (s, fresh) = EquipmentEditor.Replace(EquipmentEditor.AddModel(s, m, _vm.Catalog.Photo(m)), d.Id, m); return s; })) _vm.GoTo(fresh);
    });

    private void OnRack(object sender, RoutedEventArgs e) => Run(() => { if (Current is { Type: DeviceType.Cabinet } d) OpenRack(d.Id); });
    private void OpenRack(Guid id) => new RackWindow(this, _vm, id).ShowDialog();

    // ---------- Сеть ----------

    private void OnAssignPorts(object sender, RoutedEventArgs e) => Run(() =>
    {
        var (_, balances) = NetworkEditor.AssignAll(_vm.State);
        if (balances.Count == 0) { _vm.Status = Tr.T("Линий без порта нет."); return; }
        if (!_vm.Confirm(Tr.F($"{string.Join("\n", balances.Select(b => Tr.F($"{b.Location.Name}: нужно {b.Need}, будет назначено {b.Assigned}{(b.Deficit > 0 ? Tr.F($", не хватает {b.Deficit}") : "")}")))}\n\nПорты, назначенные вручную, не изменятся. Назначить?"))) return;
        if (_vm.Try(Tr.T("Назначение портов"), s => NetworkEditor.AssignAll(s).State)) _vm.Status = Tr.F($"Назначено портов: {balances.Sum(b => b.Assigned)}, не хватает: {balances.Sum(b => b.Deficit)}.");
    });

    private void OnClearPort(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (PortGrid.SelectedItem is not PortRow row) throw new DomainException(Tr.T("Выделите занятый порт."));
        var p = row.Port.Ref;
        if (row.State == PortState.Reserved) throw new DomainException(Tr.T("Порт занят оборудованием вне проекта. Измените список занятых портов в свойствах устройства."));
        if (!_vm.State.Lines.Values.Any(l => l.FromPort == p || l.ToPort == p) && !_vm.State.Links.Values.Any(k => k.A == p || k.B == p)) throw new DomainException(Tr.T("Порт уже свободен."));
        _vm.Try(Tr.T("Снятие назначения порта"), s => s with
        {
            Lines = s.Lines.SetItems(s.Lines.Values.Where(l => l.FromPort == p || l.ToPort == p).Select(l => KeyValuePair.Create(l.Id, l with { FromPort = l.FromPort == p ? null : l.FromPort, ToPort = l.ToPort == p ? null : l.ToPort }))),
            Links = s.Links.RemoveRange(s.Links.Values.Where(k => k.A == p || k.B == p).Select(k => k.Id)),
        });
    });

    private void OnConnectPorts(object sender, RoutedEventArgs e) => Run(() =>
    {
        var s = _vm.State;
        var net = _vm.Net;
        var devices = s.Devices.Values.Where(d => d.IsActive() && (d.Type == DeviceType.RadioBridge || net.Ports(d.Id) is { Count: > 0 })).OrderBy(d => d.Type).ThenBy(d => d.Number).Select(d => new Choice<Guid>(d.Id, d.Name)).ToList();
        if (devices.Count < 2) throw new DomainException(Tr.T("Нужны два устройства с портами. Выберите им модели."));
        var panel = new StackPanel { Margin = new(18), Width = 380 };
        var kind = new ComboBox { ItemsSource = new[] { Tr.T("Патч-корд"), Tr.T("Радиоканал") }, SelectedIndex = 0, Margin = new(0, 0, 0, 10) };
        panel.Children.Add(kind);
        (ComboBox Device, ComboBox Port) End(string text)
        {
            var d = new ComboBox { ItemsSource = devices, DisplayMemberPath = "Text", SelectedValuePath = "Value", Margin = new(0, 3, 0, 4) };
            var p = new ComboBox { DisplayMemberPath = "Text", SelectedValuePath = "Value", Margin = new(0, 0, 0, 10) };
            void Fill()
            {
                p.ItemsSource = kind.SelectedIndex == 1 || d.SelectedValue is not Guid id ? new List<Choice<int>> { new(0, Tr.T("радиоинтерфейс")) } : [.. (net.Ports(id) ?? []).Where(x => net.IsFree(x.Ref, forLine: false)).Select(x => new Choice<int>(x.Ref.Number, Tr.F($"порт {x.Ref.Number}")))];
                p.SelectedIndex = p.Items.Count > 0 ? 0 : -1;
                p.IsEnabled = kind.SelectedIndex == 0;
            }
            d.SelectionChanged += (_, _) => Fill();
            kind.SelectionChanged += (_, _) => Fill();
            panel.Children.Add(new TextBlock { Text = text });
            panel.Children.Add(d);
            panel.Children.Add(p);
            return (d, p);
        }
        var a = End(Tr.T("Начало"));
        var b = End(Tr.T("Конец"));
        if (Current is { } c) a.Device.SelectedValue = c.Id;
        if (_vm.SelectedPort is { } row && a.Device.SelectedValue is Guid owner && owner == row.Owner.Id && net.IsFree(row.Port.Ref, forLine: false)) a.Port.SelectedValue = row.Port.Ref.Number;
        var window = InputDialog.Shell(this, Tr.T("Соединение портов"), panel, Tr.T("Соединить"));
        if (window.ShowDialog() != true) return;
        if (a.Device.SelectedValue is not Guid x || b.Device.SelectedValue is not Guid y || a.Port.SelectedValue is not int m || b.Port.SelectedValue is not int n) throw new DomainException(Tr.T("Соединение не создано: выберите оба свободных порта."));
        _vm.Try(Tr.T("Соединение портов"), s => NetworkEditor.Connect(s, kind.SelectedIndex == 1 ? LinkKind.Radio : LinkKind.Patch, new(x, m), new(y, n)).State);
    });

    private void OnLinks(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.State.Links.IsEmpty) throw new DomainException(Tr.T("Патч-кордов и радиоканалов пока нет."));
        Edit(Tr.T("Патч-корды"), TableDialog.Links);
    });

    private void OnDiagram(object sender, RoutedEventArgs e) => Run(() => DiagramView.Show(this, _vm));
    private void OnNetworks(object sender, RoutedEventArgs e) => Run(() => Edit(Tr.T("Сети"), TableDialog.Networks));

    private void OnAddresses(object sender, RoutedEventArgs e) => Run(() =>
    {
        ProjectState Plan(ProjectState s) { foreach (var n in s.Networks.Keys) s = NetworkMap.PlanAddresses(s, n); return s; }
        var next = Plan(_vm.State);
        var list = next.Devices.Values.Where(d => d.Info.Ip != _vm.State.Devices[d.Id].Info.Ip).OrderBy(d => d.Type).ThenBy(d => d.Number).ToList();
        if (list.Count == 0) { _vm.Status = Tr.T("Адреса заданы у всех сетевых устройств."); return; }
        if (_vm.Confirm(Tr.F($"Предлагаемые адреса:\n{string.Join("\n", list.Take(20).Select(d => $"{d.Name}: {d.Info.Ip}"))}{(list.Count > 20 ? Tr.F($"\n…и ещё {list.Count - 20}") : "")}\n\nЗаданные адреса не меняются. Применить?"))) _vm.Try(Tr.T("План IP-адресов"), Plan);
    });

    // ---------- Архив ----------

    private void OnAddStreams(object sender, RoutedEventArgs e) => Run(() =>
    {
        var recorders = Archive.Recorders(_vm.State);
        if (recorders.Count == 0) throw new DomainException(Tr.T("Сначала поставьте регистратор или видеосервер."));
        var to = Current is { } c && recorders.Any(r => r.Id == c.Id) ? c : recorders[0];
        int before = _vm.State.Streams.Count;
        var next = Archive.AddStreams(_vm.State, to.Id);
        if (next.Streams.Count == before) { _vm.Status = Tr.T("Потоки есть у всех камер."); return; }
        if (_vm.Try(Tr.T("Потоки камер"), s => Archive.AddStreams(s, to.Id))) _vm.Status = Tr.F($"Создано потоков: {next.Streams.Count - before}, запись на «{to.Name}». Проверьте битрейт и расписание.");
    });

    private void OnStreams(object sender, RoutedEventArgs e) => Run(() => Edit(Tr.T("Потоки записи"), TableDialog.Streams));
    private void OnStorages(object sender, RoutedEventArgs e) => Run(() => Edit(Tr.T("Хранилище"), (o, s) => TableDialog.Storages(o, s, _vm.Catalog.Models)));

    private void OnPickDisks(object sender, RoutedEventArgs e) => Run(() =>
    {
        var s = _vm.State;
        var recorders = Archive.Recorders(s);
        if (recorders.Count == 0) throw new DomainException(Tr.T("В проекте нет регистратора или видеосервера."));
        var d = Current is { } c && recorders.Any(r => r.Id == c.Id) ? c : recorders.FirstOrDefault(r => Archive.Calculate(s, r).Short) ?? recorders[0];
        var a = Archive.Calculate(s, d);
        var options = Enum.GetValues<RaidLevel>().SelectMany(r => Archive.Options(s, d, _vm.AllModels, r)).OrderBy(o => o.Problem is not null).ThenBy(o => o.Raid).ThenBy(o => o.Count).ToList();
        if (options.Count == 0) throw new DomainException(Tr.T("В каталоге нет дисков с известной ёмкостью."));
        if (PickDialog.Ask(this, Tr.F($"Диски: {d.Name}"), Tr.F($"Нужно {Tr.Text(Archive.Show(a.Need))} на {a.Days:0.##} сут.{(a.Missing.Count > 0 ? Tr.F($" Данные неполные: {string.Join(", ", Tr.Text(a.Missing).Take(4))}.") : "")} Полезная ёмкость считается по RAID."),
            [("RAID", 130), (Tr.T("Дисков"), 60), (Tr.T("Модель"), 210), (Tr.T("Полезно"), 80), (Tr.T("Стоимость, ₸"), 100), (Tr.T("Совместимость"), 280)], options,
            o => [Tr.Text(Archive.RaidName(o.Raid)), $"{o.Count}", o.Disk.Title, Tr.Text(Archive.Show(o.UsableBytes)), o.Cost is { } p ? $"{p:#,0.##}" : Tr.T("нет цены"), Tr.Text(o.Problem) ?? Tr.T("противоречий нет")], Tr.T("Выбрать")) is not { } x) return;
        _vm.Try(Tr.T("Диски архива"), s => EquipmentEditor.Prune(Archive.SetStorage(EquipmentEditor.AddModel(s, x.Disk, _vm.Catalog.Photo(x.Disk)), d.Id, st => st with { DiskModelId = x.Disk.Id, DiskCount = x.Count, Raid = x.Raid })));
    });

    // ---------- Правила, импорт, исправления ----------

    private void OnRules(object sender, RoutedEventArgs e) => Run(() => Edit(Tr.T("Профиль правил"), (o, s) => TableDialog.Rules(o, s) is { } next && !ReferenceEquals(next, s) ? next : null));

    private void OnProfile(object sender, RoutedEventArgs e) => Run(() =>
    {
        var p = _vm.State.Profile;
        string yes = Tr.T("да"), no = Tr.T("нет");
        var a = InputDialog.Ask(this, Tr.T("Профиль правил"), Tr.T("Применить"), (Tr.T("Название профиля"), p.Name), (Tr.T("Согласован (да или нет)"), p.Approved ? yes : no));
        if (a is null) return;
        var agreed = a[1].Trim().ToLowerInvariant();
        if (a[0].Trim().Length == 0 || agreed != yes && agreed != no) throw new DomainException(Tr.T("Профиль не изменён: укажите название и «да» или «нет»."));
        _vm.Try(Tr.T("Профиль правил"), s => s with { Profile = s.Profile with { Name = a[0].Trim(), Approved = agreed == yes } });
    });

    private void OnImportEquipment(object sender, RoutedEventArgs e) => Run(() =>
    {
        var d = new OpenFileDialog { Filter = Tr.T("Книга Excel (*.xlsx)|*.xlsx"), Title = Tr.T("Оборудование объекта") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            string name = Path.GetFileName(d.FileName);
            var rows = EquipmentImport.Parse(Xlsx.Read(File.ReadAllBytes(d.FileName)), $"файл {name}");
            if (rows.Count == 0) throw new DomainException(Tr.T("В файле нет строк с оборудованием."));
            if (EquipmentImportDialog.Ask(this, _vm, rows, name) is { } next && _vm.Try(Tr.F($"Импорт оборудования: {name}"), _ => next)) _vm.Status = Tr.F($"Импортировано из {name}. Новые устройства стоят слева от плана: перетащите их на места.");
        }
        catch (Exception x) when (x is DomainException or VisitFileException or IOException or UnauthorizedAccessException) { Warn(Tr.Text(x.Message)); }
    });

    private void OnImportTemplate(object sender, RoutedEventArgs e) => Run(() =>
    {
        var d = new SaveFileDialog { Filter = Tr.T("Книга Excel (*.xlsx)|*.xlsx"), FileName = "Оборудование объекта.xlsx" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(d.FileName, Xlsx.Write("Оборудование", [.. EquipmentImport.Headers, Params.Name(Param.ResolutionX), Params.Name(Param.PoePortW)],
                [["ОБР-1", "Камера", "Бренд", "Модель", "Камера входа", "Холл", "Уже на объекте", "Исправно", "Не требуется", 1920.0, 6.0]]));
            _vm.Status = Tr.F($"Шаблон сохранён: {d.FileName}. Строка с ОБР-1 — образец, замените её.");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Warn(Tr.F($"Шаблон не сохранён. {Tr.Text(x.Message)}")); }
    });

    private void OnFix(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (e is MouseButtonEventArgs m && PickDialog.Ancestor<DataGridRow>(m.OriginalSource as DependencyObject) is null || _vm.SelectedIssue is not { Code: not IssueCode.None } issue) return;
        if (issue.Code == IssueCode.NoModel) { if (_vm.State.Devices.TryGetValue(issue.Id, out var d) && CatalogWindow.Pick(this, _vm, d.Type) is { } chosen) SetModel(d, chosen); return; }
        var fixes = Fixes.For(_vm.State, issue, _vm.Catalog.Models);
        if (fixes.Count == 0) throw new DomainException(Tr.T("В каталоге нет подходящей модели. Добавьте карточку или измените проект вручную."));
        if (PlannerDialogs.Fixing(this, _vm, issue, fixes) is not { } fix) return;
        _vm.Try(fix.Title, s => fix.Apply(fix.Model is { } model ? EquipmentEditor.AddModel(s, model, _vm.Catalog.Photo(model)) : s));
    });
}
