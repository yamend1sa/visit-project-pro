using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Содержимое ленты и командная строка главного окна.</summary>
public partial class MainWindow
{
    private static readonly RoutedEventArgs NoArgs = new();

    private RibbonCommand C(string title, string icon, RoutedEventHandler run, string? key = null, string? about = null, Func<bool>? on = null) => new(title, icon, () => run(this, NoArgs), key, about, on);
    private RibbonCommand T(Tool t) => new(Tools.Title(t), Tools.Icon(t), () => { _vm.Tool = t; }, On: () => _vm.Tool == t, Tip: Tools.Tip(t));

    private ComboBox Choice(string source, string value, double width)
    {
        var box = new ComboBox { Width = width, MinHeight = 21, SelectedValuePath = "Value", DisplayMemberPath = "Text", Padding = new(6, 0, 6, 0) };
        box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(source));
        box.SetBinding(Selector.SelectedValueProperty, new Binding(value));
        return box;
    }

    private UIElement RouteFields()
    {
        var height = new TextBox { Width = 60, MinHeight = 21, HorizontalAlignment = HorizontalAlignment.Left, Padding = new(4, 0, 4, 0), ToolTip = Tr.T("Высота новых участков. Подъёмы и спуски к устройствам добавляются автоматически.") };
        height.SetBinding(TextBox.TextProperty, new Binding(nameof(MainViewModel.RouteHeight)) { Converter = new NumberConverter() });
        return Ribbon.Fields((Tr.T("Кабель"), Choice(nameof(MainViewModel.CableTypes), nameof(MainViewModel.CableTypeId), 146)), (Tr.T("Лоток"), Choice(nameof(MainViewModel.TrayTypes), nameof(MainViewModel.TrayTypeId), 146)), (Tr.T("Трасса, м"), height));
    }

    private void BuildRibbon()
    {
        var r = MainRibbon;
        UIElement[] Bigs(params Tool[] tools) => [.. tools.Select(t => r.Big(T(t)))];
        RibbonCommand[] Smalls(params Tool[] tools) => [.. tools.Select(T)];
        var check = C(Tr.T("Проверить проект"), "check", OnCheckProject, "check", Tr.T("Полная проверка всех зданий, этажей и систем (F9)"));
        var set = C(Tr.T("Выпустить комплект"), "releaseset", OnReleaseSet);
        var fit = C(Tr.T("Показать целиком"), "fit", OnFit, "fit");
        var import = C(Tr.T("Загрузить план…"), "import", OnImport, "import", Tr.T("PDF, DWG, DXF, JPG или PNG"));
        var walls = C(Tr.T("Найти стены"), "findwalls", OnFindWalls, "findWalls", Tr.T("Найти на подложке стены, двери и окна. Найденное сначала показывается для проверки"));

        r.Add(Tr.T("Главная"),
            r.Group(Tr.T("Правка"), "cursor", r.Big(T(Tool.Select)), r.Small(C(Tr.T("Копировать"), "copy", OnCopy, "copy"), C(Tr.T("Вставить"), "paste", OnPaste, "paste"), C(Tr.T("Удалить"), "trash", OnDelete, "delete"))),
            r.Group(Tr.T("План"), "import", r.Big(import), r.Big(walls)),
            r.Group(Tr.T("Оборудование"), "camera", [.. Bigs(Tool.Camera, Tool.Cabinet, Tool.Switch), r.Small(Smalls(Tool.Socket, Tool.AccessPoint, Tool.Recorder))]),
            r.Group(Tr.T("Трассы"), "cableline", [.. Bigs(Tool.Auto, Tool.Tray, Tool.Line), RouteFields()]),
            r.Group(Tr.T("Измерения"), "ruler", r.Small(Smalls(Tool.Calibrate, Tool.Check, Tool.Ruler))),
            r.Group(Tr.T("Итог"), "check", r.Big(check), r.Big(set)));

        r.Add(Tr.T("Оборудование"),
            r.Group(Tr.T("Каталог"), "catalog", r.Big(C(Tr.T("Каталог INTANT…"), "catalog", OnGoods, "catalog", Tr.T("Весь прайс INTANT по разделам: фото, цены, установка на план и в смету"))), r.Big(C(Tr.T("Мои модели…"), "model", OnCatalog)), r.Small(C(Tr.T("Подобрать камеру…"), "findcam", OnPickCamera), C(Tr.T("Расставить камеры в зоне…"), "spread", OnLayout), C(Tr.T("Подобрать оборудование шкафа…"), "advice", OnAdvice),
                C(Tr.T("Импорт из Excel…"), "excel", OnImportEquipment), C(Tr.T("Сохранить шаблон Excel…"), "template", OnImportTemplate))),
            r.Group(Tr.T("Установить на план"), "camera", [.. Bigs(Tool.Camera, Tool.Cabinet), r.Small(Smalls(Tool.Switch, Tool.Socket, Tool.AccessPoint))]),
            r.Group(Tr.T("Шкаф, запись, питание"), "cabinet", r.Small(Smalls(Tool.Recorder, Tool.Server, Tool.Ups, Tool.PatchPanel, Tool.Organizer, Tool.OpticalCross, Tool.Pdu, Tool.Fan, Tool.Shelf, Tool.RadioBridge, Tool.PoeExtender))),
            r.Group(Tr.T("Другие системы"), "reader", r.Small(Smalls(Tool.Reader, Tool.DoorPhone, Tool.FireDetector, Tool.MotionDetector, Tool.Speaker, Tool.Phone, Tool.PowerPoint))));

        r.Add(Tr.T("Здание"),
            r.Group(Tr.T("План"), "import", r.Big(import), r.Big(walls), r.Small(C(Tr.T("Повернуть на 90°"), "rotate", OnRotate), C(Tr.T("Масштаб чертежа 1:N…"), "scale", OnDrawingScale), C(Tr.T("Исправить перспективу фото"), "perspective", OnPerspective))),
            r.Group(Tr.T("Этажи"), "floors", r.Big(C(Tr.T("Добавить этаж…"), "addfloor", OnAddFloor)), r.Small(C(Tr.T("Добавить здание или территорию…"), "building", OnAddBuilding), C(Tr.T("Свойства этажа и здания…"), "adjust", OnEditFloor), C(Tr.T("Удалить пустой этаж"), "floordel", OnDeleteFloor))),
            r.Group(Tr.T("Помещения и зоны"), "room", [.. Bigs(Tool.Wall, Tool.Room), r.Small(Smalls(Tool.Door, Tool.Window, Tool.Column, Tool.Stairs, Tool.Forbidden, Tool.Passage))]),
            r.Group(Tr.T("Обзор и Wi-Fi"), "zone", [.. Bigs(Tool.Zone), r.Small(Smalls(Tool.Obstacle, Tool.WifiPoint))]),
            r.Group(Tr.T("Измерения"), "ruler", Bigs(Tool.Calibrate, Tool.Check, Tool.Ruler)));

        r.Add(Tr.T("Трассы"),
            r.Group(Tr.T("Проложить"), "cableline", [.. Bigs(Tool.Auto, Tool.Tray, Tool.Line, Tool.Shaft), RouteFields()]),
            r.Group(Tr.T("Кабель"), "cable", r.Big(C(Tr.T("Запас кабеля…"), "slack", OnSlack)), r.Small(C(Tr.T("Обновить маркировку линий"), "mark", OnMark), C(Tr.T("Типы кабеля…"), "cable", OnCables), C(Tr.T("Лотки, каналы и трубы…"), "tray", OnTrayTypes))),
            r.Group(Tr.T("Материалы"), "stock", r.Small(C(Tr.T("Нормы расхода…"), "norms", OnNorms), C(Tr.T("Бухты и отрезки…"), "stock", OnStock), C(Tr.T("Цены проходов…"), "costs", OnCosts))),
            r.Group(Tr.T("После монтажа"), "factlines", r.Big(C(Tr.T("Фактические длины линий…"), "factlines", OnFactLines)), r.Big(C(Tr.T("Установленное оборудование…"), "factdevices", OnFactDevices))));

        r.Add(Tr.T("Сеть"),
            r.Group(Tr.T("Порты"), "ports", r.Big(C(Tr.T("Назначить порты"), "ports", OnAssignPorts)), r.Small(C(Tr.T("Соединить порты…"), "patchcord", OnConnectPorts), C(Tr.T("Патч-корды и радиоканалы…"), "links", OnLinks))),
            r.Group(Tr.T("Схема"), "scheme", r.Big(C(Tr.T("Схема сети…"), "scheme", OnDiagram))),
            r.Group(Tr.T("Адреса"), "address", r.Big(C(Tr.T("Сети…"), "networks", OnNetworks)), r.Big(C(Tr.T("Предложить IP-адреса"), "address", OnAddresses))),
            r.Group(Tr.T("Видеоархив"), "storage", r.Big(C(Tr.T("Создать потоки камер"), "addstreams", OnAddStreams)), r.Big(C(Tr.T("Потоки записи…"), "streams", OnStreams)), r.Big(C(Tr.T("Хранилище…"), "storage", OnStorages))));

        r.Add(Tr.T("Смета"),
            r.Group(Tr.T("Вариант"), "variant", r.Big(C(Tr.T("Создать вариант…"), "variant", OnNewVariant)), r.Big(C(Tr.T("Сравнить варианты"), "compare", OnCompare, about: Tr.T("Сравнить варианты и редакции"))), r.Small(C(Tr.T("Переименовать вариант…"), "rename", OnRenameVariant), C(Tr.T("Удалить вариант"), "delvariant", OnDeleteVariant))),
            r.Group(Tr.T("Расчёт"), "money", r.Big(C(Tr.T("Наценки, налог и платежи…"), "money", OnSettings)), r.Small(C(Tr.T("Расценки работ…"), "rates", OnRates), C(Tr.T("Условия сложности…"), "adjust", OnConditionTable), C(Tr.T("Условия выделенного, этажа, проекта…"), "condsel", OnConditions),
                C(Tr.T("Транспорт, аренда и прочее…"), "extras", OnExtras), C(Tr.T("Бригада…"), "crew", OnCrew), C(Tr.T("Замены моделей в варианте…"), "swap", OnSubstitute), C(Tr.T("Материалы, которые уже есть…"), "supplies", OnSupplies))),
            r.Group(Tr.T("Цены"), "prices", r.Big(C(Tr.T("Цены варианта…"), "prices", OnVariantPrices)), r.Small(C(Tr.T("Загрузить прайс поставщика…"), "pricelist", OnImportPrices), C(Tr.T("Подобрать цены поставщиков…"), "matchprices", OnMatchPrices), C(Tr.T("Курсы валют…"), "currency", OnCurrency), C(Tr.T("Загрузить курсы из Excel…"), "excel", OnImportRates))),
            r.Group(Tr.T("Предложение"), "offer", r.Small(C(Tr.T("Реквизиты и условия предложения…"), "offer", OnProposal), C(Tr.T("Логотип…"), "logo", OnLogo), C(Tr.T("Сохранить расценки и реквизиты как шаблон"), "template", OnSaveTemplate))));

        r.Add(Tr.T("Выпуск"),
            r.Group(Tr.T("Проверка"), "check", r.Big(check), r.Small(C(Tr.T("Профиль правил…"), "rules", OnRules), C(Tr.T("Название и согласование профиля…"), "profile", OnProfile))),
            r.Group(Tr.T("Утверждение"), "approve", r.Big(C(Tr.T("Утвердить вариант…"), "approve", OnApprove)), r.Big(C(Tr.T("Новая редакция"), "reopen", OnReopen, about: Tr.T("Новая рабочая редакция из утверждённой")))),
            r.Group(Tr.T("Документы"), "releaseset", r.Big(set), r.Big(C(Tr.T("Выпустить КП или смету…"), "release", OnRelease)), r.Big(C(Tr.T("Печать…"), "print", OnPrint, "print")), r.Small(C(Tr.T("Журнал выпусков…"), "log", OnReleases), C(Tr.T("Выгрузить открытую таблицу в CSV…"), "csv", OnExport))));

        // «Вид» без знака меню в словаре — вид записи, а не вид окна.
        r.Add(Tr.T("_Вид").Replace("_", ""),
            r.Group(Tr.T("Показать"), "plan", r.Big(C(Tr.T("План 2D"), "plan", (_, _) => _vm.View = CenterView.Plan, on: () => _vm.IsPlan)), r.Big(C(Tr.T("Модель 3D"), "model", (_, _) => _vm.View = CenterView.Model, "model", on: () => _vm.View == CenterView.Model)),
                r.Big(C(Tr.T("Вид с камеры"), "view", OnCameraView, "camera", on: () => _vm.IsCamera))),
            r.Group(Tr.T("Масштаб"), "fit", r.Big(fit), r.Small(C(Tr.T("Приблизить"), "zoomin", OnZoomIn), C(Tr.T("Отдалить"), "zoomout", OnZoomOut))),
            r.Group(Tr.T("Поле чертежа"), "grid", r.Small(C(Tr.T("Сетка"), "grid", OnGrid, "grid", on: () => _settings.Draw.Grid), C(Tr.T("Линейки"), "rulers", OnRulers, "rulers", on: () => _settings.Draw.Rulers), C(Tr.T("Перекрестие"), "cross", OnCross, on: () => _settings.Draw.Cross),
                C(Tr.T("Орто"), "ortho", OnOrtho, "ortho", Tr.T("Орто: только по горизонтали и вертикали"), () => _settings.Draw.Ortho), C(Tr.T("Тёмный чертёж"), "darksheet", OnDarkSheet, about: Tr.T("План показан светлыми линиями на тёмном поле, фотография — как есть. Файл и печать не меняются."), on: () => _settings.Draw.DarkSheet))),
            r.Group(Tr.T("Панели"), "leftpanel", r.Small(C(Tr.T("Слои и каталог"), "leftpanel", OnLeftPanel, "leftPanel", on: () => _settings.Place.Left && !_wide), C(Tr.T("Свойства"), "rightpanel", OnRightPanel, "rightPanel", on: () => _settings.Place.Right && !_wide),
                C(Tr.T("Таблицы"), "bottompanel", OnBottomPanel, "bottomPanel", on: () => _settings.Place.Bottom || _wide), C(Tr.T("Таблица на всё окно"), "wide", OnWideTable, "wide", on: () => _wide), C(Tr.T("Вернуть обычное расположение"), "reset", OnResetPanels))),
            r.Group(Tr.T("Тема"), "dark", r.Big(C(Tr.T("Тёмная тема"), "dark", OnDarkTheme, on: () => Theme.IsDark)), r.Big(C(Tr.T("Светлая тема"), "lighttheme", OnLightTheme, on: () => !Theme.IsDark))));

        r.Add(Tr.T("Сервис"),
            r.Group(Tr.T("Клиенты"), "clients", r.Big(C(Tr.T("База клиентов"), "clients", OnCrm))),
            r.Group(Tr.T("Файл проекта"), "history", r.Small(C(Tr.T("История версий…"), "history", OnHistory), C(Tr.T("Открыть резервную копию…"), "backup", OnOpenBackup), C(Tr.T("Интервал автосохранения…"), "autosave", OnAutosaveInterval))),
            r.Group(Tr.T("Справка"), "keyboard", r.Big(C(Tr.T("Горячие клавиши"), "keyboard", OnHotKeys, "help")), r.Small(C(Tr.T("Замер быстродействия…"), "speed", OnBenchmark), C(Tr.T("О программе"), "about", OnAbout))));

        r.Used += () => { if (Keyboard.FocusedElement is ButtonBase) (_vm.IsPlan ? (IInputElement)PlanArea : SceneArea).Focus(); };
        r.Folded += folded => { _settings = _settings with { RibbonFolded = folded }; SaveSettings(); };
        r.Fold(_settings.RibbonFolded, false);
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainViewModel.Tool) or nameof(MainViewModel.View)) r.Refresh(); };
        r.Refresh();
    }

    // ---------- Заголовок окна и командная строка ----------

    private void BindFrame()
    {
        Commands.Source = AllCommands;
        Commands.Done += () => (_vm.IsPlan ? (IInputElement)PlanArea : SceneArea).Focus();
        void ShowTool() => Prompt.Text = Tools.Title(_vm.Tool) + ":";
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Tool)) ShowTool(); };
        ShowTool();
        void Fit()
        {
            bool full = WindowState == WindowState.Maximized;
            // Развёрнутое окно без рамки Windows заходит за края экрана на толщину рамки изменения размера.
            var edge = SystemParameters.WindowResizeBorderThickness;
            Frame.Margin = full ? new(edge.Left + 4, edge.Top + 4, edge.Right + 4, edge.Bottom + 4) : new(0);
            Frame.BorderThickness = new(full ? 0 : 1);
            SizeIcon.Kind = full ? "wrestore" : "wmax";
        }
        StateChanged += (_, _) => Fit();
        Fit();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Всё, что можно вызвать по названию: инструменты, пункты меню и кнопки ленты.</summary>
    private List<CommandItem> AllCommands()
    {
        List<CommandItem> all = [.. Enum.GetValues<Tool>().Where(t => t != Tool.Perspective).Select(t => new CommandItem(Tools.Title(t), Tr.T("Инструменты"), HotKeys.Of($"tool.{t}"), Tools.Icon(t), () => _vm.Tool = t))];
        void Walk(ItemsControl menu, string path)
        {
            foreach (var i in menu.Items.OfType<MenuItem>())
            {
                if (i.Header is not string head) { Walk(i, path); continue; }
                string title = head.Replace("_", "");
                if (i.HasItems) { Walk(i, title); continue; }
                all.Add(new(title.TrimEnd('…'), path, i.InputGestureText, null, () => i.RaiseEvent(new(MenuItem.ClickEvent, i))));
            }
        }
        Walk(MainMenu, "");
        // На ленте команда может называться короче, чем в меню: находится по обоим названиям.
        all.AddRange(MainRibbon.Commands.Select(c => new CommandItem(c.Command.Label, c.Tab, c.Command.Key is { } key ? HotKeys.Of(key) : "", c.Command.Icon, c.Command.Run)));
        return all;
    }
}
