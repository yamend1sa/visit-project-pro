using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Клиенты, объекты, договоры, работы и обслуживание. Окно не блокирует проектирование.</summary>
public sealed partial class CrmWindow : Window
{
    private readonly MainWindow _main;
    private readonly MainViewModel _vm;
    private readonly CrmStore _store;
    private readonly TreeView _tree = new() { BorderThickness = new(0), Margin = new(0, 6, 0, 6) };
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new(12, 10, 12, 2), TextTrimming = TextTrimming.CharacterEllipsis }, _status = new() { Margin = new(10, 5, 10, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TabControl _tabs = new() { Margin = new(8, 4, 8, 0) };
    private readonly Dictionary<string, Guid> _selected = [];
    private Guid? _client, _site;
    private bool _loading;

    private CrmState S => _store.State;
    private Client? Client => _client is { } id ? S.Clients.GetValueOrDefault(id) : null;
    private Site? Site => _site is { } id ? S.Sites.GetValueOrDefault(id) : null;
    private Site NeedSite => Site ?? throw new DomainException(Tr.T("Выберите объект в списке слева."));
    private Client NeedClient => Client ?? throw new DomainException(Tr.T("Выберите клиента в списке слева."));

    public CrmWindow(MainWindow main, MainViewModel vm, CrmStore store, Guid? site)
    {
        (_main, _vm, _store) = (main, vm, store);
        (Title, Owner, Width, Height, MinWidth, MinHeight) = (Tr.T("Клиенты и объекты"), main, 1300, 790, 1000, 560);
        (WindowStartupLocation, FontFamily, FontSize) = (WindowStartupLocation.CenterOwner, new("Segoe UI"), 13);
        this.Use(BackgroundProperty, "Panel");
        Theme.Changed += Refresh;
        Closed += (_, _) => Theme.Changed -= Refresh;
        foreach (var name in new[] { Tr.T("Объект"), Tr.T("Договор и платежи"), Tr.T("Работы и прибыль"), Tr.T("Календарь"), Tr.T("Обслуживание"), Tr.T("Отчёты") }) _tabs.Items.Add(new TabItem { Header = name, Padding = new(12, 5, 12, 5) });
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, _tabs)) { Say(""); ShowPage(); } };
        _tree.SelectedItemChanged += (_, e) =>
        {
            if (_loading || e.NewValue is not TreeViewItem { Tag: Guid id }) return;
            (_client, _site) = S.Sites.TryGetValue(id, out var x) ? (x.ClientId, id) : (id, (Guid?)null);
            Say("");
            ShowPage();
        };
        var menu = new Menu { Padding = new(4, 2, 4, 2) };
        var file = new MenuItem { Header = Tr.T("_База") };
        foreach (var (text, act) in new (string, Action)[] { (Tr.T("Сохранить резервную копию…"), BackupTo), (Tr.T("Проверить и восстановить копию…"), RestoreFrom), (Tr.T("Журнал изменений…"), ShowJournal) })
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => Run(act);
            file.Items.Add(item);
        }
        menu.Items.Add(file);
        var left = new DockPanel { Width = 270 }.Use(Panel.BackgroundProperty, "Surface");
        var top = Bar((Tr.T("Клиент…"), () => EditClient(null)), (Tr.T("Объект…"), () => EditSite(null)));
        top.Margin = new(8, 8, 8, 0);
        DockPanel.SetDock(top, Dock.Top);
        var bottom = Bar((Tr.T("Изменить…"), () => { if (Site is { } x) EditSite(x); else EditClient(NeedClient); }), (Tr.T("Удалить"), Remove));
        bottom.Margin = new(8, 0, 8, 8);
        DockPanel.SetDock(bottom, Dock.Bottom);
        left.Children.Add(top); left.Children.Add(bottom); left.Children.Add(_tree);
        var right = new DockPanel();
        DockPanel.SetDock(_title, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        right.Children.Add(_title); right.Children.Add(_status); right.Children.Add(_tabs);
        var root = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left); root.Children.Add(right);
        Content = root;
        if (site is { } wanted) Select(wanted);
        Refresh();
    }

    public void Select(Guid site) { if (S.Sites.TryGetValue(site, out var x)) (_client, _site) = (x.ClientId, site); }
    public void Say(string text) => _status.Text = text;

    // ---------- Общие приёмы ----------

    private void Run(Action action)
    {
        App.CommitFocusedInput();
        try { action(); }
        catch (DomainException e) { Say(Tr.Text(e.Message)); }
        catch (VisitFileException e) { Refresh(); Message.Tell(this, App.ProductName, Tr.Text(e.Message), true); }
    }

    private void Apply(string title, Func<CrmState, CrmState> change) { _store.Apply(title, change); Say(Tr.F($"{Tr.Text(title)}: записано.")); Refresh(); }

    /// <summary>Форма, ответ которой сразу записывается в базу. Недопустимое значение оставляет форму открытой.</summary>
    private void Form(string title, string note, Field[] fields, Func<string[], Func<CrmState, CrmState>> read, int width = 500) => Run(() =>
    {
        if (FormDialog.Ask(this, Tr.Text(title), note, Tr.T("Сохранить"), fields, a => { Commit(title, read(a)); return a; }, width) is not null) { Say(Tr.F($"{Tr.Text(title)}: записано.")); Refresh(); }
    });

    /// <summary>Запись из формы: отказ базы показывается в самой форме и не закрывает её.</summary>
    private void Commit(string title, Func<CrmState, CrmState> change)
    {
        try { _store.Apply(title, change); }
        catch (VisitFileException e) { throw new DomainException(Tr.Text(e.Message)); }
    }

    private bool Sure(string text) => Message.Agree(this, App.ProductName, text);

    private StackPanel Bar(params (string Text, Action Do)[] items)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, act) in items) { var b = new Button { Content = text }; b.Click += (_, _) => Run(act); bar.Children.Add(b); }
        return bar;
    }

    private static TextBlock Note(string text, bool bold = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 6), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
    // Длинный текст обрезается многоточием и читается целиком в подсказке.
    private static readonly Style Trimmed = new(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis), new Setter(ToolTipProperty, new Binding("Text") { RelativeSource = new(RelativeSourceMode.Self) }) } };
    private static readonly Style Right_ = new(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right), new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch) } };

    /// <summary>Таблица с заголовком и кнопками. Выделенная строка сохраняется при обновлении; двойной щелчок выполняет первое действие со строкой.</summary>
    private FrameworkElement Section<T>(string title, (string Header, double Width)[] columns, IEnumerable<T> items, Func<T, Guid> id, Func<T, string[]> cells, double height, (string Text, Action<T?> Do, bool Row)[] actions, Action<T>? selected = null, bool wide = false) where T : class
    {
        var rows = items.Select(x => new PickDialog.Row<T>(x, cells(x))).ToList();
        var grid = new DataGrid { ItemsSource = rows, Height = wide ? double.NaN : height, Margin = new(0, 2, 0, 10), BorderThickness = new(1), BorderBrush = Theme.Get("Border") };
        for (int i = 0; i < columns.Length; i++)
            grid.Columns.Add(new DataGridTextColumn { Header = columns[i].Header, Width = columns[i].Width > 0 ? columns[i].Width : new DataGridLength(1, DataGridLengthUnitType.Star), Binding = new Binding($"Cells[{i}]") { Mode = BindingMode.OneTime }, ElementStyle = columns[i].Header.EndsWith('₸') ? Right_ : Trimmed });
        // Прокрутка колесом продолжается на странице, когда строк в таблице мало.
        if (!wide) grid.PreviewMouseWheel += (_, e) => { if (rows.Count * 25 < height - 30) { e.Handled = true; (grid.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent }); } };
        var buttons = new List<(Button B, bool Row)>();
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        void Fire(Action<T?> act, bool row) => Run(() =>
        {
            var x = (grid.SelectedItem as PickDialog.Row<T>)?.Item;
            if (row && x is null) throw new DomainException(Tr.F($"{title}: выберите строку."));
            act(x);
        });
        foreach (var (text, act, row) in actions)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => Fire(act, row);
            buttons.Add((b, row));
            bar.Children.Add(b);
        }
        grid.SelectionChanged += (_, _) =>
        {
            foreach (var (b, row) in buttons) if (row) b.IsEnabled = grid.SelectedItem is not null;
            if (grid.SelectedItem is not PickDialog.Row<T> r) return;
            _selected[title] = id(r.Item);
            selected?.Invoke(r.Item);
        };
        foreach (var (b, row) in buttons) if (row) b.IsEnabled = false;
        if (actions.FirstOrDefault(a => a.Row) is { Do: { } main }) grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject o && PickDialog.Ancestor<DataGridRow>(o) is not null) Fire(main, true); };
        if (_selected.TryGetValue(title, out var last)) grid.SelectedItem = rows.FirstOrDefault(r => id(r.Item) == last);
        var head = new DockPanel { Margin = new(0, 4, 0, 0) };
        DockPanel.SetDock(bar, Dock.Right);
        head.Children.Add(bar);
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (!wide) return new StackPanel { Children = { head, grid } };
        var panel = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        panel.Children.Add(grid);
        return panel;
    }

    private static ScrollViewer Page(params FrameworkElement[] parts)
    {
        var p = new StackPanel { Margin = new(12, 8, 12, 8) };
        foreach (var x in parts) p.Children.Add(x);
        return new() { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // ---------- Разбор ввода ----------

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static string D(DateOnly? d) => d?.ToString("dd.MM.yyyy", Ru) ?? "";
    private static DateOnly? OptionalDate(string text, string what) => text.Trim().Length == 0 ? null
        : DateOnly.TryParseExact(text.Trim(), ["dd.MM.yyyy", "d.M.yyyy", "d.M.yy"], Ru, DateTimeStyles.None, out var d) ? d : throw new DomainException(Tr.F($"{what}: введите дату, например 25.12.2026."));
    private static DateOnly Date(string text, string what) => OptionalDate(text, what) ?? throw new DomainException(Tr.F($"{what}: введите дату."));
    private static DateTime Moment(string text, string what) => DateTime.TryParseExact(text.Trim(), ["dd.MM.yyyy HH:mm", "d.M.yyyy H:mm"], Ru, DateTimeStyles.None, out var d) ? d : throw new DomainException(Tr.F($"{what}: введите дату и время, например 25.12.2026 09:00."));
    private static decimal Sum(string text, string what) => TableDialog.Dec(text, what) ?? throw new DomainException(Tr.F($"{what}: введите сумму."));
    private static string M(decimal v) => v.ToString("#,0.00", Ru);

    /// <summary>Однозначные подписи для списка: одинаковые названия получают номер.</summary>
    private static (string[] Names, Func<string, T?> Find) Choice<T>(IReadOnlyList<T> items, Func<T, string> name, string? empty = null) where T : class
    {
        var map = new Dictionary<string, T?>();
        if (empty is not null) map[empty] = null;
        foreach (var x in items) { string n = name(x); for (int i = 2; map.ContainsKey(n); i++) n = $"{name(x)} ({i})"; map[n] = x; }
        return ([.. map.Keys], n => map.GetValueOrDefault(n));
    }

    // ---------- Обновление ----------

    /// <summary>В главном окне показан другой проект.</summary>
    public void Follow() => Refresh();

    private void Refresh()
    {
        _loading = true;
        if (_site is { } gone && !S.Sites.ContainsKey(gone)) _site = null;
        if (_client is { } lost && !S.Clients.ContainsKey(lost)) _client = null;
        // Проект уже связан с объектом: показываем его, иначе первого клиента.
        if (_client is null)
            if (S.Projects.TryGetValue(_vm.State.Id, out var link)) Select(link.SiteId);
            else _client = S.Clients.Values.OrderBy(c => c.Name, StringComparer.CurrentCulture).FirstOrDefault()?.Id;
        _tree.Items.Clear();
        foreach (var c in S.Clients.Values.OrderBy(c => c.Name, StringComparer.CurrentCulture))
        {
            var node = new TreeViewItem { Header = c.Name, Tag = c.Id, IsExpanded = true, FontWeight = FontWeights.SemiBold, IsSelected = _client == c.Id && _site is null };
            foreach (var x in S.Sites.Values.Where(x => x.ClientId == c.Id).OrderBy(x => x.Name, StringComparer.CurrentCulture))
                node.Items.Add(new TreeViewItem { Header = $"{x.Name} · {Tr.Low(Visit.Core.Site.StatusName(x.Status))}", Tag = x.Id, FontWeight = FontWeights.Normal, IsSelected = _site == x.Id });
            _tree.Items.Add(node);
        }
        _loading = false;
        ShowPage();
    }

    private void ShowPage()
    {
        _title.Text = Site is { } x ? S.SiteTitle(x.Id) : Client?.Name ?? Tr.T("Добавьте первого клиента кнопкой «Клиент…»");
        if (_tabs.SelectedItem is not TabItem tab) return;
        tab.Content = _tabs.SelectedIndex switch { 0 => SitePage(), 1 => ContractPage(), 2 => ProfitPage(), 3 => CalendarPage(), 4 => ServicePage(), _ => ReportPage() };
    }

    // ---------- Клиент и объект ----------

    private void EditClient(Client? c) => Form(c is null ? "Новый клиент" : "Клиент", "", [new(Tr.T("Название"), c?.Name ?? ""), new(Tr.T("БИН / ИИН"), c?.Bin ?? ""), new(Tr.T("Адрес"), c?.Address ?? ""), new(Tr.T("Телефон"), c?.Phone ?? ""), new(Tr.T("Почта"), c?.Email ?? ""), new(Tr.T("Банковские реквизиты"), c?.Bank ?? "", null, 2), new(Tr.T("Внутренняя заметка"), c?.Note ?? "", null, 3)],
        a => s => { var x = new Client(c?.Id ?? Guid.NewGuid(), a[0], a[1], a[2], a[3], a[4], a[5], a[6]); s = CrmEditor.Put(s, x); (_client, _site) = (x.Id, c is null ? null : _site); return s; });

    private static readonly string[] Statuses_ = [.. Enum.GetValues<SiteStatus>().Select(x => Tr.Text(Visit.Core.Site.StatusName(x)))];
    private static decimal LocalOffset => (decimal)DateTimeOffset.Now.Offset.TotalHours;

    private void EditSite(Site? x) => Run(() =>
    {
        var c = NeedClient;
        Form(x is null ? $"Новый объект клиента «{c.Name}»" : "Объект", Tr.T("Часовой пояс объекта определяет, когда наступает день оплаты и срок напоминания."),
            [new(Tr.T("Название"), x?.Name ?? ""), new(Tr.T("Адрес"), x?.Address ?? ""), new(Tr.T("Состояние"), Tr.Text(Visit.Core.Site.StatusName(x?.Status ?? SiteStatus.Request)), Statuses_), new(Tr.T("Часы от UTC"), TableDialog.M(x?.UtcOffset ?? LocalOffset)), new(Tr.T("Внутренняя заметка"), x?.Note ?? "", null, 3)],
            a => s => { var n = new Site(x?.Id ?? Guid.NewGuid(), c.Id, a[0], a[1], (SiteStatus)Array.IndexOf(Statuses_, a[2]), TableDialog.Dec(a[3], Tr.T("Часы от UTC"), -12, 14) ?? 0, a[4]); s = CrmEditor.Put(s, n); _site = n.Id; return s; });
    });

    private void Remove()
    {
        if (Site is { } x) { if (Sure(Tr.F($"Удалить объект «{x.Name}» вместе с его файлами и напоминаниями? Файлы проектов .visit останутся на месте."))) Apply($"Удалён объект «{x.Name}»", s => CrmEditor.RemoveSite(s, x.Id)); }
        else if (NeedClient is { } c && Sure(Tr.F($"Удалить клиента «{c.Name}» и его контакты?"))) Apply($"Удалён клиент «{c.Name}»", s => CrmEditor.RemoveClient(s, c.Id));
    }

    private FrameworkElement SitePage()
    {
        if (Client is not { } c) return Page(Note(Tr.T("Клиенты, договоры и платежи хранятся на этом компьютере отдельно от проектов.")));
        var parts = new List<FrameworkElement>
        {
            Note(string.Join("   ", new[] { c.Bin.Length > 0 ? Tr.F($"БИН {c.Bin}") : "", c.Phone, c.Email, c.Address }.Where(t => t.Length > 0)) is { Length: > 0 } text ? text : Tr.T("Реквизиты клиента не заполнены.")),
        };
        if (c.Note.Length > 0) parts.Add(Note(Tr.F($"Заметка: {c.Note}")));
        if (Site is { } x)
        {
            parts.Add(Note(Tr.F($"{(x.Address.Length > 0 ? x.Address : Tr.T("Адрес объекта не указан"))}. Состояние: {Tr.Low(Visit.Core.Site.StatusName(x.Status))}. Местное время {x.Local(DateTimeOffset.Now):dd.MM.yyyy HH:mm} (UTC{x.UtcOffset:+0.##;-0.##;+0}).{(x.Note.Length > 0 ? Tr.F($" Заметка: {x.Note}") : "")}")));
            parts.Add(Section(Tr.T("Проекты"), [(Tr.T("Проект"), 220), (Tr.T("Файл"), 0), (Tr.T("Утверждённых редакций"), 160)], S.Projects.Values.Where(p => p.SiteId == x.Id).OrderBy(p => p.LinkedAt), p => p.Id, p => [p.Name + (p.Id == _vm.State.Id ? Tr.T(" (открыт)") : ""), p.Path.Length > 0 && !File.Exists(p.Path) ? Tr.F($"не найден: {p.Path}") : p.Path, $"{p.Offers.Length}"], 110,
            [
                (Tr.T("Открыть"), p => { if (_main.OpenLinked(p!)) Refresh(); }, true), (Tr.T("Новый по заявке…"), _ => { if (_main.CreateFor(x, c) is { } made) Link(x, made); }, false),
                (Tr.T("Связать открытый"), _ => Link(x, _main.SavedProject()), false), (Tr.T("Снять связь"), p => { if (Sure(Tr.F($"Снять связь с проектом «{p!.Name}»? Файл проекта не изменится."))) Apply("Связь с проектом снята", s => CrmEditor.UnlinkProject(s, p.Id)); }, true),
            ]));
        }
        parts.Add(Section(Tr.T("Контакты"), [(Tr.T("Имя"), 180), (Tr.T("Должность"), 150), (Tr.T("Телефон"), 140), (Tr.T("Почта"), 180), (Tr.T("Заметка"), 0)], S.Contacts.Values.Where(k => k.ClientId == c.Id).OrderBy(k => k.Name, StringComparer.CurrentCulture), k => k.Id, k => [k.Name, k.Role, k.Phone, k.Email, k.Note], 110,
        [
            (Tr.T("Изменить…"), k => EditContact(c, k), true), (Tr.T("Добавить…"), _ => EditContact(c, null), false), (Tr.T("Удалить"), k => Apply("Контакт удалён", s => s with { Contacts = s.Contacts.Remove(k!.Id) }), true),
        ]));
        parts.Add(Section(Tr.T("Обращения и разговоры"), [(Tr.T("Когда"), 120), (Tr.T("Вид"), 90), (Tr.T("Объект"), 170), (Tr.T("Содержание"), 0)], S.Talks.Values.Where(t => t.ClientId == c.Id && (Site is null || t.SiteId is null || t.SiteId == Site.Id)).OrderByDescending(t => t.At), t => t.Id,
            t => [$"{(t.SiteId is { } id ? S.Sites[id].Local(t.At) : t.At.LocalDateTime):dd.MM.yyyy HH:mm}", Tr.Text(t.Kind), t.SiteId is { } id2 ? S.Sites[id2].Name : "", t.Text], 130,
        [
            (Tr.T("Изменить…"), t => EditTalk(c, t), true), (Tr.T("Добавить…"), _ => EditTalk(c, null), false), (Tr.T("Удалить"), t => Apply("Обращение удалено", s => s with { Talks = s.Talks.Remove(t!.Id) }), true),
        ]));
        if (Site is { } at)
            parts.Add(Section(Tr.T("Фото и документы"), [(Tr.T("Файл"), 260), (Tr.T("Добавлен"), 90), (Tr.T("Размер"), 90), (Tr.T("Описание"), 0)], S.Files.Values.Where(f => f.SiteId == at.Id).OrderByDescending(f => f.Added), f => f.Id, f => [f.FileName, D(f.Added), Tr.F($"{f.Size / 1024.0:#,0} КБ"), f.Note], 130,
            [
                (Tr.T("Показать"), f => Preview(f!), true), (Tr.T("Добавить…"), _ => AddFiles(at), false), (Tr.T("Сохранить как…"), f => Extract(f!), true), (Tr.T("Удалить"), f => { if (Sure(Tr.F($"Удалить «{f!.FileName}» из карточки объекта?"))) Apply("Файл удалён", s => s with { Files = s.Files.Remove(f.Id) }); }, true),
            ]));
        return Page([.. parts]);
    }

    private void Link(Site x, (ProjectState State, string Path) p)
    {
        Apply("Проект связан с объектом", s => CrmEditor.LinkProject(s, x.Id, p.State, p.Path, DateTimeOffset.Now));
        Say(Tr.F($"Проект «{p.State.Name}» связан с объектом. Утверждённых редакций КП: {p.State.Revisions.Count}."));
    }

    private void EditContact(Client c, Contact? k) => Form("Контакт", "", [new(Tr.T("Имя"), k?.Name ?? ""), new(Tr.T("Должность"), k?.Role ?? ""), new(Tr.T("Телефон"), k?.Phone ?? ""), new(Tr.T("Почта"), k?.Email ?? ""), new(Tr.T("Заметка"), k?.Note ?? "", null, 2)],
        a => s => CrmEditor.Put(s, new Contact(k?.Id ?? Guid.NewGuid(), c.Id, a[0], a[1], a[2], a[3], a[4])));

    private static readonly string[] TalkKinds = ["Заявка", "Звонок", "Встреча", "Письмо", "Другое"];

    private void EditTalk(Client c, Talk? t)
    {
        var (names, find) = Choice([.. S.Sites.Values.Where(x => x.ClientId == c.Id)], x => x.Name, Tr.T("без объекта"));
        var site = t is null ? Site : t.SiteId is { } id ? S.Sites[id] : null;
        DateTime when = t is null ? site?.Local(DateTimeOffset.Now) ?? DateTime.Now : site?.Local(t.At) ?? t.At.LocalDateTime;
        Form("Обращение", Tr.T("Внутренняя запись: в документы заказчика не попадает."), [new(Tr.T("Когда"), $"{when:dd.MM.yyyy HH:mm}"), new(Tr.T("Вид"), Tr.Text(t?.Kind ?? TalkKinds[0]), [.. Tr.Text(TalkKinds)]), new(Tr.T("Объект"), site?.Name ?? Tr.T("без объекта"), names), new(Tr.T("Содержание"), t?.Text ?? "", null, 5)],
            a => s => { var x = find(a[2]); var local = Moment(a[0], Tr.T("Когда")); return CrmEditor.Put(s, new Talk(t?.Id ?? Guid.NewGuid(), c.Id, x?.Id, x?.At(local) ?? new DateTimeOffset(local), Tr.Stored(a[1], TalkKinds), a[3])); });
    }

    private void AddFiles(Site x)
    {
        var d = new OpenFileDialog { Title = Tr.T("Фото и документы объекта"), Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        foreach (var path in d.FileNames)
        {
            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException(Tr.F($"Файл не прочитан: {Tr.Text(e.Message)}")); }
            _store.AddFile(x.Id, Path.GetFileName(path), data, "", x.Today(DateTimeOffset.Now));
        }
        Say(Tr.F($"Добавлено файлов: {d.FileNames.Length}. Они хранятся в базе программы и попадают в резервную копию."));
        Refresh();
    }

    private void Preview(SiteFile f)
    {
        byte[] data = _store.ReadFile(f);
        ImageSource image;
        try
        {
            if (data.AsSpan().StartsWith("%PDF"u8)) { using var pdf = new PdfDocument(data); image = PlanImages.ToBitmap(pdf.Render(0, 2, 1600)); }
            else { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 1600; b.StreamSource = new MemoryStream(data); b.EndInit(); image = b; }
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException) { throw new DomainException(Tr.T("Этот вид файла в программе не показывается. Сохраните его и откройте своей программой.")); }
        var panel = new StackPanel { Margin = new(14), Children = { new Image { Source = image, MaxWidth = 900, MaxHeight = 620, Margin = new(0, 0, 0, 10) }, Note($"{f.FileName}, {D(f.Added)}. {f.Note}") } };
        InputDialog.Shell(this, f.FileName, panel, Tr.T("Закрыть")).ShowDialog();
    }

    private void Extract(SiteFile f)
    {
        var d = new SaveFileDialog { FileName = f.FileName };
        if (d.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(d.FileName, _store.ReadFile(f)); Say(Tr.F($"Сохранено: {d.FileName}")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException(Tr.F($"Файл не записан: {Tr.Text(e.Message)}")); }
    }
}
