using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

public sealed record SetChoice(Audience Audience, IReadOnlyList<SetDocument> Documents, SheetFormat? Format, double? Scale, IReadOnlyList<ReportFormat> Texts, IReadOnlyList<DrawingFormat> Drawings, string Author, string Checker, string Approver, string Contract);

/// <summary>Состав комплекта, формат листов и предварительный просмотр.</summary>
public static class SetDialog
{
    /// <summary>Языки выходных форм не согласованы (Р11), поэтому об этом сказано до выпуска.</summary>
    public static string RussianOnly => Tr.IsRussian ? "" : "\n\n" + Tr.T("Документы выпускаются на русском языке при любом языке программы.");

    /// <param name="print">Выбор для печати: форматы файлов не спрашиваются, отмечены только планы.</param>
    public static SetChoice? Ask(Window owner, string note, string contract, bool estimate, bool facts, Func<SetChoice, (IReadOnlyList<SetPart> Parts, IReadOnlyList<string> Missed)> make, bool print = false)
    {
        var audiences = Enum.GetValues<Audience>();
        var formats = Enum.GetValues<SheetFormat>().Reverse().ToArray();
        var whom = new ComboBox { ItemsSource = audiences.Select(x => Tr.Text(ProjectSet.AudienceName(x))).ToList(), SelectedIndex = 0, Margin = new(0, 0, 0, 8) };
        var checks = Enum.GetValues<SetDocument>().Select(d => (Document: d, Box: new CheckBox { Content = Tr.Text(ProjectSet.Name(d)), Margin = new(0, 0, 0, 5) })).ToList();
        void Fill()
        {
            var a = audiences[whom.SelectedIndex];
            foreach (var (d, box) in checks)
            {
                bool needs = d is SetDocument.Works or SetDocument.Estimate or SetDocument.Offer or SetDocument.Act;
                box.IsEnabled = ProjectSet.Allowed(a).Contains(d) && (!needs || estimate) && (d != SetDocument.FactPlans || facts);
                box.IsChecked = box.IsEnabled && (print ? d == SetDocument.Plans : ProjectSet.Default(a, d));
                box.ToolTip = box.IsEnabled ? null : !ProjectSet.Allowed(a).Contains(d) ? Tr.T("Этому получателю документ не выдаётся") : needs ? Tr.T("Сначала создайте вариант сметы") : Tr.T("Сначала введите фактические данные монтажа");
            }
        }
        whom.SelectionChanged += (_, _) => Fill();
        Fill();
        StackPanel Column(string head, IEnumerable<CheckBox> boxes) { var c = new StackPanel { Width = 290, Children = { new TextBlock { Text = head, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) } } }; foreach (var b in boxes) c.Children.Add(b); return c; }
        StackPanel Line(params UIElement[] parts) { var l = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) }; foreach (var x in parts) l.Children.Add(x); return l; }
        TextBlock T(string text, double width) => new() { Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center };
        var format = new ComboBox { ItemsSource = new[] { Tr.T("Автоматически") }.Concat(formats.Select(f => $"{f}")).ToList(), SelectedIndex = 0, Width = 140 };
        double[] scales = [.. SheetLayout.Scales.Where(x => x >= 20)];
        var scale = new ComboBox { ItemsSource = new[] { Tr.T("Автоматически") }.Concat(scales.Select(x => $"1:{x:0}")).ToList(), SelectedIndex = 0, Width = 140 };
        CheckBox Tick(string text) => new() { Content = text, IsChecked = true, Margin = new(0, 0, 14, 0) };
        var texts = new[] { ReportFormat.Pdf, ReportFormat.Docx }.Select(f => (Format: f, Box: Tick(f == ReportFormat.Pdf ? "PDF" : "Word (DOCX)"))).ToList();
        var drawings = Enum.GetValues<DrawingFormat>().Select(f => (Format: f, Box: Tick(f.ToString().ToUpperInvariant()))).ToList();
        TextBox[] names = [.. new[] { "", "", "", contract }.Select(x => new TextBox { Text = x, Width = 185, Margin = new(0, 0, 14, 0) })];
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) };

        SetChoice Read()
        {
            var c = new SetChoice(audiences[whom.SelectedIndex], [.. checks.Where(x => x.Box is { IsChecked: true, IsEnabled: true }).Select(x => x.Document)], format.SelectedIndex > 0 ? formats[format.SelectedIndex - 1] : null, scale.SelectedIndex > 0 ? scales[scale.SelectedIndex - 1] : null,
                [.. texts.Where(x => x.Box.IsChecked == true).Select(x => x.Format)], [.. drawings.Where(x => x.Box.IsChecked == true).Select(x => x.Format)], names[0].Text.Trim(), names[1].Text.Trim(), names[2].Text.Trim(), names[3].Text.Trim());
            if (c.Documents.Count == 0) throw new DomainException(Tr.T("Отметьте хотя бы один документ."));
            if (c.Texts.Count == 0 && c.Documents.Any(d => !ProjectSet.IsDrawing(d) && !ProjectSet.IsTable(d))) throw new DomainException(Tr.T("Выберите PDF или Word для текстовых документов."));
            if (c.Drawings.Count == 0 && c.Documents.Any(ProjectSet.IsDrawing)) throw new DomainException(Tr.T("Выберите хотя бы один формат чертежей."));
            return c;
        }

        var files = new StackPanel { Visibility = print ? Visibility.Collapsed : Visibility.Visible, Children = { Line([T(Tr.T("Документы"), 110), .. texts.Select(x => x.Box), T(Tr.T("таблицы всегда и в Excel"), 170)]), Line([T(Tr.T("Чертежи"), 110), .. drawings.Select(x => x.Box)]) } };
        var look = new Button { Content = Tr.T("Просмотр листов…"), HorizontalAlignment = HorizontalAlignment.Left };
        var panel = new StackPanel
        {
            Margin = new(18), Width = 620,
            Children =
            {
                new TextBlock { Text = note + RussianOnly, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) }, whom,
                Line(Column(Tr.T("Текст и таблицы"), checks.Where(x => !ProjectSet.IsDrawing(x.Document) && x.Document < SetDocument.FactJournal).Select(x => x.Box)),
                    new StackPanel { Children = { Column(Tr.T("Чертежи"), checks.Where(x => ProjectSet.IsDrawing(x.Document) && x.Document < SetDocument.FactJournal).Select(x => x.Box)), Column(Tr.T("\nИсполнительная документация"), checks.Where(x => x.Document >= SetDocument.FactJournal).Select(x => x.Box)) } }),
                Line(T(Tr.T("Формат листа"), 110), format, T(Tr.T("   Масштаб планов"), 135), scale),
                files,
                Line(T(Tr.T("Разработал"), 110), names[0], T(Tr.T("Проверил"), 80), names[1]), Line(T(Tr.T("Утвердил"), 110), names[2], T(Tr.T("Договор"), 80), names[3]), error, look,
            },
        };
        look.Click += (_, _) =>
        {
            try
            {
                var (parts, missed) = make(Read());
                var sheets = parts.SelectMany(p => p.Sheets.Select((x, i) => (Name: Tr.F($"{x.Name}, {x.Format}{(x.Scale > 0 ? $", 1:{x.Scale:0}" : "")}, лист {i + 1} из {p.Sheets.Count}"), Sheet: x))).ToList();
                error.Text = missed.Count > 0 ? Tr.F($"Не сформированы: {string.Join(" ", Tr.Text(missed))}") : "";
                if (sheets.Count == 0) { if (missed.Count == 0) error.Text = Tr.T("Чертежи не отмечены. Просмотр показывает листы чертежей."); return; }
                Preview(Window.GetWindow(panel)!, sheets);
            }
            catch (Exception e) when (e is DomainException or VisitFileException) { error.Text = Tr.Text(e.Message); }
        };
        SetChoice? result = null;
        var window = InputDialog.Shell(owner, print ? Tr.T("Что напечатать") : Tr.T("Выпуск комплекта"), panel, print ? Tr.T("Далее…") : Tr.T("Выбрать папку…"));
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            try { result = Read(); }
            catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        window.ShowDialog();
        return result;
    }

    /// <summary>Листы показываются из готового PDF: таким же будет выпущенный файл.</summary>
    private static void Preview(Window owner, List<(string Name, Sheet Sheet)> sheets)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var list = new ComboBox { ItemsSource = sheets.Select(x => x.Name).ToList(), Margin = new(10), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 380 };
        list.SelectionChanged += (_, _) =>
        {
            using var pdf = new PdfDocument(DrawingFiles.Write(sheets[list.SelectedIndex].Sheet, DrawingFormat.Pdf));
            image.Source = PlanImages.ToBitmap(pdf.Render(0, 4, 2600));
        };
        var root = new DockPanel { Background = Theme.Get("Desk") };
        DockPanel.SetDock(list, Dock.Top);
        root.Children.Add(list);
        root.Children.Add(new Border { Margin = new(10, 0, 10, 10), Child = image });
        var window = new Window { Title = Tr.T("Просмотр листов"), Owner = owner, Content = root, Width = 1120, Height = 780, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = new("Segoe UI"), FontSize = 13 };
        window.PreviewKeyDown += (_, e) => { if (e.Key != System.Windows.Input.Key.Escape) return; e.Handled = true; window.Close(); };
        list.SelectedIndex = 0;
        window.ShowDialog();
    }
}

public static partial class TableDialog
{
    private static DateOnly? Day(string text, string what) => text.Trim().Length == 0 ? null
        : DateOnly.TryParseExact(text.Trim(), ["dd.MM.yyyy", "d.M.yyyy"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : throw new DomainException(Tr.F($"{what}: введите дату, например 20.12.2026."));

    private static readonly string FactNote = Tr.T("Заполняйте только подтверждённое. Пустая строка означает «не подтверждено»: в исполнительной документации факт останется пустым, проектное значение вместо него не ставится. Изменённая строка добавляет новую запись, прежняя остаётся в истории.");

    /// <summary>Уложенные длины. Возвращает проект с новыми подтверждениями.</summary>
    public static ProjectState? FactLines(Window owner, ProjectState s, ProjectResult r, DateOnly today)
    {
        var lines = AsBuilt.Lines(s, r);
        string[] Row(LineFact x) => [x.Line.Name, F(Math.Round(x.Project, 2)), F(x.Fact?.Length), x.Fact?.Date.ToString("dd.MM.yyyy") ?? "", x.Fact?.Source ?? "", x.Fact?.Note ?? ""];
        return Ask(owner, Tr.T("Фактические длины линий"), FactNote, [new(Tr.T("Линия"), 170, null, true), new(Tr.T("Проект, м"), 85, null, true), new(Tr.T("Факт, м"), 85), new(Tr.T("Дата"), 100), new(Tr.T("Чем подтверждено"), 230), new(Tr.T("Примечание"), 180)],
            lines.Select(x => new EditRow(x.Line.Id, Row(x))), null, rows =>
            {
                var next = s;
                foreach (var (row, x) in rows.Zip(lines))
                {
                    var c = row.Cells;
                    if (c.SequenceEqual(Row(x))) continue;
                    if (c[2].Trim().Length == 0) { if (c[3].Trim().Length > 0 && x.Fact is null) throw new DomainException(Tr.F($"«{c[0]}»: введите фактическую длину.")); next = AsBuilt.Clear(next, x.Line.Id); continue; }
                    next = AsBuilt.Confirm(next, new(Guid.NewGuid(), x.Line.Id, Day(c[3], $"«{c[0]}»") ?? throw new DomainException(Tr.F($"«{c[0]}»: введите дату подтверждения.")), c[4].Trim(), Need(row, 2, Tr.T("фактическая длина")), true, "", "", "", c[5].Trim(), DateTimeOffset.UtcNow), today);
                }
                return next;
            });
    }

    /// <summary>Установленные устройства, их модели и серийные номера.</summary>
    public static ProjectState? FactDevices(Window owner, ProjectState s, DateOnly today)
    {
        string none = Tr.T("не подтверждено"), yes = Tr.T("установлено"), no = Tr.T("не установлено");
        var devices = AsBuilt.Devices(s);
        string[] Row(DeviceFact x) => [x.Device.Name, x.ProjectModel, x.Fact switch { null => none, { Installed: true } => yes, _ => no }, x.Fact?.Model ?? "", x.Fact?.Serial ?? "", x.Fact?.Place ?? "", x.Fact?.Date.ToString("dd.MM.yyyy") ?? "", x.Fact?.Source ?? ""];
        return Ask(owner, Tr.T("Установленное оборудование"), FactNote, [new(Tr.T("Устройство"), 140, null, true), new(Tr.T("Модель по проекту"), 170, null, true), new(Tr.T("Состояние"), 125, [none, yes, no]), new(Tr.T("Установленная модель"), 170), new(Tr.T("Серийный номер"), 120), new(Tr.T("Место"), 120), new(Tr.T("Дата"), 90), new(Tr.T("Чем подтверждено"), 170)],
            devices.Select(x => new EditRow(x.Device.Id, Row(x))), null, rows =>
            {
                var next = s;
                foreach (var (row, x) in rows.Zip(devices))
                {
                    var c = row.Cells;
                    if (c.SequenceEqual(Row(x))) continue;
                    if (c[2] == none) { if (x.Fact is null) throw new DomainException(Tr.F($"«{c[0]}»: выберите состояние — установлено или нет.")); next = AsBuilt.Clear(next, x.Device.Id); continue; }
                    next = AsBuilt.Confirm(next, new(Guid.NewGuid(), x.Device.Id, Day(c[6], $"«{c[0]}»") ?? throw new DomainException(Tr.F($"«{c[0]}»: введите дату подтверждения.")), c[7].Trim(), null, c[2] == yes, c[3].Trim(), c[4].Trim(), c[5].Trim(), "", DateTimeOffset.UtcNow), today);
                }
                return next;
            });
    }
}
