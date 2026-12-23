using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>История версий: копии проекта с итогами, сравнение с текущим состоянием, открытие и сохранение копии.</summary>
public static partial class HistoryDialog
{
    private const int NamesShown = 12;

    private sealed partial class Row(ProjectVersion v) : ObservableObject
    {
        public ProjectVersion Version => v;
        public string When => v.SavedAt.ToString("dd.MM.yyyy HH:mm:ss");
        public string Size => $"{v.Size / 1048576.0:0.00}";
        public string Note => v.Format is { } f ? Tr.F($"перед обновлением формата {f}") : "";
        public ProjectState? State { get; private set; }
        public string? Error { get; private set; }
        [ObservableProperty] public partial string Cable { get; private set; } = "…";
        [ObservableProperty] public partial string Devices { get; private set; } = "…";
        [ObservableProperty] public partial string Lines { get; private set; } = "…";

        public async Task Read()
        {
            var (state, total, error) = await Task.Run(() =>
            {
                try { var s = VersionHistory.Read(v.Path); return (s, SavedTotals.Of(s)?.Total, (string?)null); }
                catch (VisitFileException e) { return ((ProjectState?)null, (double?)null, Tr.Text(e.Message)); }
            });
            (State, Error) = (state, error);
            (Cable, Devices, Lines) = state is null ? (Tr.T("не читается"), "—", "—") : (total is { } t ? $"{t:0.##}" : "—", $"{state.Devices.Count}", $"{state.Lines.Count}");
        }
    }

    private sealed record Line(string Name, string Then, string Now, string Change);

    /// <param name="saveAs">Сохраняет копию отдельным файлом.</param>
    /// <returns>Копия, которую нужно открыть; null — окно закрыто.</returns>
    public static ProjectVersion? Ask(Window owner, ProjectState now, string backups, Action<ProjectVersion> saveAs)
    {
        var rows = new ObservableCollection<Row>(VersionHistory.List(backups, now.Id).Select(v => new Row(v)));
        if (rows.Count == 0)
        {
            Message.Tell(owner, Tr.T("История версий"), Tr.T("Прежних версий пока нет. Копия создаётся каждый раз, когда вы сохраняете уже существующий файл. Хранятся десять последних."));
            return null;
        }
        static DataGridTextColumn Col(string header, string path, double width) => new() { Header = header, Width = width, Binding = new Binding(path) { Mode = BindingMode.OneWay } };
        var list = new DataGrid { ItemsSource = rows, Height = 210, Margin = new(0, 10, 0, 10) };
        foreach (var c in new[] { Col(Tr.T("Сохранена"), "When", 150), Col(Tr.T("Кабель с запасом, м"), "Cable", 145), Col(Tr.T("Устройства"), "Devices", 90), Col(Tr.T("Линии"), "Lines", 70), Col(Tr.T("Размер, МБ"), "Size", 90), Col(Tr.T("Примечание"), "Note", 235) }) list.Columns.Add(c);
        var table = new DataGrid { Height = 210, SelectionMode = DataGridSelectionMode.Single };
        foreach (var c in new[] { Col(Tr.T("Показатель"), "Name", 260), Col(Tr.T("В копии"), "Then", 150), Col(Tr.T("Сейчас"), "Now", 150), Col(Tr.T("Разница"), "Change", 150) }) table.Columns.Add(c);
        var names = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8), MinHeight = 52, Foreground = Theme.Get("Muted") };
        var save = new Button { Content = Tr.T("Сохранить копию как…"), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        var panel = new StackPanel
        {
            Margin = new(18), Width = 800,
            Children =
            {
                new TextBlock { Text = Tr.T("Выберите версию, чтобы сравнить её с проектом на экране. Копия открывается на новой вкладке без имени файла: текущий проект и сама копия не меняются."), TextWrapping = TextWrapping.Wrap },
                list, table, names, save,
            },
        };
        var window = InputDialog.Shell(owner, Tr.F($"История версий — {now.Name}"), panel, Tr.T("Открыть копию"));
        ProjectVersion? chosen = null;

        static string Some(string title, IReadOnlyList<string> all) => all.Count == 0 ? ""
            : all.Count <= NamesShown ? $"{title}: {string.Join(", ", all)}" : Tr.F($"{title}: {string.Join(", ", all.Take(NamesShown))} и ещё {all.Count - NamesShown}");
        async void Show()
        {
            var row = list.SelectedItem as Row;
            save.IsEnabled = row?.State is not null;
            (table.ItemsSource, names.Text) = (null, row is null ? "" : row.Error is { } bad ? Tr.Text(bad) : Tr.T("Сравнение…"));
            if (row?.State is not { } then) return;
            var d = await Task.Run(() => VersionHistory.Compare(then, now));
            if (list.SelectedItem != row) return;
            table.ItemsSource = d.Figures.Select(f => new Line(Tr.Text(f.Name), $"{f.Then:#,0.##}", $"{f.Now:#,0.##}", Math.Abs(f.Change) < 0.005 ? "" : $"{f.Change:+#,0.##;−#,0.##}")).ToList();
            var text = new[] { Some(Tr.T("Добавлены после копии"), d.Added), Some(Tr.T("Удалены после копии"), d.Removed), Some(Tr.T("Изменены"), d.Changed) }.Where(x => x.Length > 0).ToList();
            names.Text = text.Count == 0 ? Tr.T("Устройства не отличаются.") : string.Join("\n", text);
        }
        list.SelectionChanged += (_, _) => Show();
        save.Click += (_, _) => { if (list.SelectedItem is Row { State: not null } r) saveAs(r.Version); };
        window.Loaded += async (_, _) =>
        {
            list.SelectedIndex = 0;
            list.Focus();
            foreach (var r in rows)
            {
                await r.Read();
                if (!window.IsVisible) return;
                if (list.SelectedItem == r) Show();
            }
        };
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            if (list.SelectedItem is Row { State: not null } r) chosen = r.Version; else e.Cancel = true;
        };
        window.ShowDialog();
        return chosen;
    }
}
