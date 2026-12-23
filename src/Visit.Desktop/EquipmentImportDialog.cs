using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Сопоставление таблицы заказчика с проектом: для изменённых и неоднозначных строк решение принимает инженер.</summary>
public static partial class EquipmentImportDialog
{
    private static readonly string Undecided = Tr.T("выберите…");
    private static readonly Dictionary<string, ImportAction> Actions = new() { [Tr.T("пропустить")] = ImportAction.Skip, [Tr.T("создать новую запись")] = ImportAction.Create, [Tr.T("обновить запись")] = ImportAction.Update, [Tr.T("оформить замену")] = ImportAction.Replace };

    private sealed partial class Row : ObservableObject
    {
        public Row(ImportMatch m, ProjectState s)
        {
            M = m;
            Targets = m.Candidates.ToDictionary(d => $"{d.Name}{(d.Info.ExternalId is { } id ? $" [{id}]" : "")}, {s.ModelOf(d)?.Title ?? Tr.T("без модели")}", d => d.Id);
            Choices = m.State == ImportState.New ? [Tr.T("создать новую запись"), Tr.T("пропустить")] : m.State == ImportState.Same ? [Tr.T("пропустить"), Tr.T("обновить запись")] : [Undecided, .. Actions.Keys];
            Action = Choices[0];
            Target = Targets.Count == 1 || m.State != ImportState.Ambiguous ? Targets.Keys.FirstOrDefault("") : "";
        }

        public ImportMatch M { get; }
        public Dictionary<string, Guid> Targets { get; }
        public string[] Choices { get; }
        public IEnumerable<string> TargetNames => Targets.Keys;
        public string State => M.State switch { ImportState.New => Tr.T("новое"), ImportState.Same => Tr.T("уже есть"), ImportState.Changed => Tr.T("изменилось"), _ => Tr.T("неоднозначно") };
        public string Differences => M.State == ImportState.Ambiguous && M.Candidates.Count > 1 ? Tr.F($"подходит записей: {M.Candidates.Count}") : string.Join("; ", Tr.Text(M.Differences));
        [ObservableProperty] public partial string Action { get; set; }
        [ObservableProperty] public partial string Target { get; set; }
    }

    public static ProjectState? Ask(Window owner, MainViewModel vm, IReadOnlyList<ImportRow> rows, string file)
    {
        var s = vm.State;
        var matches = EquipmentImport.Match(s, rows);
        var items = new ObservableCollection<Row>(matches.Select(m => new Row(m, s)));
        var grid = new DataGrid { ItemsSource = items, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, Height = 400, Margin = new Thickness(0, 10, 0, 8), RowHeight = 30 };
        void Col(string header, string path, double width) => grid.Columns.Add(new DataGridTextColumn { Header = header, Width = width, IsReadOnly = true, Binding = new Binding(path) { Mode = BindingMode.OneWay } });
        Col(Tr.T("Строка"), "M.Row.Number", 60); Col(Tr.T("Идентификатор"), "M.Row.ExternalId", 115); Col(Tr.T("Модель"), "M.Row.Title", 170); Col(Tr.T("Место"), "M.Row.Place", 120); Col(Tr.T("Сопоставление"), "State", 112); Col(Tr.T("Отличия: в проекте → в файле"), "Differences", 270);
        Titles.Stretch(grid.Columns[^1]);
        DataGridTemplateColumn Combo(string header, string source, string value, double width)
        {
            var box = new FrameworkElementFactory(typeof(ComboBox));
            box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(source) { Mode = BindingMode.OneWay });
            box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(value) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 4, 2));
            return new() { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = box } };
        }
        grid.Columns.Add(Combo(Tr.T("Решение"), "Choices", "Action", 185));
        grid.Columns.Add(Combo(Tr.T("Запись проекта"), "TargetNames", "Target", 210));
        var error = new TextBlock { Foreground = Glyphs.Error, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        int N(ImportState x) => matches.Count(m => m.State == x);
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Width = 1260,
            Children =
            {
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Tr.F($"{file}: строк {rows.Count}. Новых {N(ImportState.New)}, без изменений {N(ImportState.Same)}, изменившихся {N(ImportState.Changed)}, неоднозначных {N(ImportState.Ambiguous)}. Для изменившихся и неоднозначных строк выберите решение. «Оформить замену» оставит старую запись и свяжет с ней новую.") },
                grid, error,
            },
        };
        ProjectState? result = null;
        var window = InputDialog.Shell(owner, Tr.T("Импорт оборудования"), panel, Tr.T("Импортировать"));
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            try
            {
                if (items.FirstOrDefault(r => r.Action == Undecided) is { } open) { grid.SelectedItem = open; grid.ScrollIntoView(open); throw new DomainException(Tr.F($"Строка {open.M.Row.Number}: выберите решение.")); }
                var chosen = items.Select(r => new ImportDecision(r.M, Actions[r.Action], r.Targets.TryGetValue(r.Target ?? "", out var id) ? id : null)).ToList();
                var twice = chosen.Where(d => d.Action is ImportAction.Update or ImportAction.Replace && d.DeviceId is not null).GroupBy(d => d.DeviceId).FirstOrDefault(g => g.Count() > 1);
                if (twice is not null) throw new DomainException(Tr.F($"Строки {string.Join(", ", twice.Select(d => d.Match.Row.Number))} указывают на одну и ту же запись."));
                result = EquipmentImport.Apply(s, chosen, vm.FloorId, vm.Catalog.Models);
            }
            catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        window.ShowDialog();
        return result;
    }
}
