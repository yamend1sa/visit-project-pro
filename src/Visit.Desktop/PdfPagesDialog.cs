using System.Windows;
using System.Windows.Controls;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Страницы PDF и этажи, на которые их поставить.</summary>
public static class PdfPagesDialog
{
    private sealed record Row(ComboBox Target, TextBox Name, TextBox Elevation);

    /// <returns>Выбранные страницы; null — отмена.</returns>
    public static IReadOnlyList<PageTarget>? Ask(Window owner, ProjectState s, Guid current, PdfDocument pdf, string fileName)
    {
        // Первые два пункта списка — «не загружать» и «новый этаж», дальше этажи проекта.
        var floors = s.Floors.Values.OrderBy(f => s.Buildings[f.BuildingId].Order).ThenBy(f => f.Order).ToList();
        var rows = new List<Row>();
        var image = new Image { Width = 430, Height = 380 };
        void Show(int page) => image.Source = PlanImages.ToBitmap(pdf.Render(page, 4, 860));

        var table = new Grid();
        foreach (double width in new[] { 86.0, 210, 150, 80 }) table.ColumnDefinitions.Add(new() { Width = new(width) });
        void Put(UIElement x, int row, int column) { Grid.SetRow(x, row); Grid.SetColumn(x, column); table.Children.Add(x); }
        table.RowDefinitions.Add(new());
        foreach (var (text, column) in new[] { (Tr.T("Этаж"), 1), (Tr.T("Новый этаж"), 2), (Tr.T("Отметка, м"), 3) }) Put(new TextBlock { Text = text, Margin = new(0, 0, 0, 4), Foreground = Glyphs.Muted }, 0, column);

        double top = floors.Max(f => f.Elevation);
        void Fresh(Row r)
        {
            if (r.Name.Text.Length > 0) return;
            int extra = rows.Count(x => x.Target.SelectedIndex == 1);
            r.Name.Text = Tr.F($"Этаж {floors.Count + extra}");
            r.Elevation.Text = (top + 3 * extra).ToString("0.###");
        }
        for (int i = 0; i < pdf.PageCount; i++)
        {
            int page = i;
            table.RowDefinitions.Add(new());
            var show = new Button { Content = Tr.F($"Стр. {page + 1}"), Margin = new(0, 0, 8, 6), ToolTip = Tr.T("Показать страницу") };
            show.Click += (_, _) => Show(page);
            var row = new Row(new ComboBox { Margin = new(0, 0, 8, 6) }, new TextBox { Margin = new(0, 0, 8, 6), IsEnabled = false }, new TextBox { Margin = new(0, 0, 0, 6), IsEnabled = false });
            row.Target.Items.Add(Tr.T("Не загружать"));
            row.Target.Items.Add(Tr.T("Новый этаж"));
            foreach (var f in floors) row.Target.Items.Add(s.PlanOf(f.Id) is null ? s.FloorTitle(f.Id) : Tr.F($"{s.FloorTitle(f.Id)} — заменить план"));
            row.Target.SelectionChanged += (_, _) =>
            {
                row.Name.IsEnabled = row.Elevation.IsEnabled = row.Target.SelectedIndex == 1;
                if (row.Target.SelectedIndex == 1) Fresh(row);
                if (row.Target.SelectedIndex > 0 && row.Target.IsKeyboardFocusWithin) Show(page);
            };
            rows.Add(row);
            Put(show, i + 1, 0);
            Put(row.Target, i + 1, 1);
            Put(row.Name, i + 1, 2);
            Put(row.Elevation, i + 1, 3);
        }
        foreach (var r in rows) r.Target.SelectedIndex = 0;
        rows[0].Target.SelectedIndex = 2 + floors.FindIndex(f => f.Id == current);

        // Страницы по порядку: сначала этажи без плана, затем новые.
        var all = new Button { Content = Tr.T("Каждую страницу на свой этаж"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 8) };
        all.Click += (_, _) =>
        {
            foreach (var r in rows.Where(r => r.Target.SelectedIndex == 0))
            {
                int free = floors.FindIndex(f => s.PlanOf(f.Id) is null && rows.All(x => x.Target.SelectedIndex != 2 + floors.IndexOf(f)));
                r.Target.SelectedIndex = free < 0 ? 1 : 2 + free;
            }
        };
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, MaxWidth = 526, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 8) };
        var left = new StackPanel { Width = 546, Children = { new ScrollViewer { MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = table }, all, error } };
        var panel = new StackPanel { Margin = new(18), Children = {
            new TextBlock { Text = Tr.F($"{fileName}: страниц {pdf.PageCount}. Выберите страницы и этажи для них."), Margin = new(0, 0, 0, 10) },
            new StackPanel { Orientation = Orientation.Horizontal, Children = { left, new Border { Margin = new(12, 0, 0, 12), BorderBrush = Theme.Get("Border"), BorderThickness = new(1), Child = image, VerticalAlignment = VerticalAlignment.Top } } } } };

        List<PageTarget> result = [];
        var window = InputDialog.Shell(owner, Tr.T("Страницы PDF"), panel, Tr.T("Поставить на этажи"));
        window.Loaded += (_, _) => { Show(0); rows[0].Target.Focus(); };
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            result.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                if (r.Target.SelectedIndex == 0) continue;
                var (w, h) = pdf.PageSize(i);
                double z = 0;
                if (r.Target.SelectedIndex == 1 && !NumberConverter.TryParse(r.Elevation.Text, out z)) { error.Text = Tr.F($"Страница {i + 1}: отметка нового этажа должна быть числом."); e.Cancel = true; return; }
                result.Add(new(i, w, h, r.Target.SelectedIndex == 1 ? null : floors[r.Target.SelectedIndex - 2].Id, r.Name.Text, z));
            }
            // Те же проверки, что и при самой правке: ошибка видна до закрытия окна.
            try { ProjectCommands.SetPages(s, new(Guid.NewGuid(), fileName, "", 0), s.Floors[current].BuildingId, result); }
            catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        return window.ShowDialog() == true ? result : null;
    }
}
