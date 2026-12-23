using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Выбор принтера, листов и размера печати.</summary>
public static class PrintDialog
{
    public static string NoPrinters => Tr.T("В Windows не установлен ни один принтер. Добавьте его: «Параметры» → «Bluetooth и устройства» → «Принтеры и сканеры». Листы можно сохранить в файлы: «Проект» → «Выпустить комплект проекта…».");

    /// <returns>Сообщение о напечатанном; null — ничего не напечатано.</returns>
    public static string? Show(Window owner, string title, IReadOnlyList<string> printers, IReadOnlyList<PrintPage> pages)
    {
        var printer = new ComboBox { ItemsSource = printers, SelectedIndex = 0, Width = 330 };
        var setup = new Button { Content = Tr.T("Настройки принтера…"), Margin = new(8, 0, 0, 0) };
        var actual = new RadioButton { Content = Tr.F($"Фактический размер: {SheetLayout.ControlLength:0} мм на чертеже — {SheetLayout.ControlLength:0} мм на бумаге"), IsChecked = true, Margin = new(0, 0, 0, 5) };
        var shrink = new RadioButton { Content = Tr.T("Уменьшить до бумаги, выбранной в настройках принтера. Масштаб в штампе не сохранится"), Margin = new(0, 0, 0, 10) };
        var copies = new TextBox { Text = "1", Width = 50 };
        var boxes = pages.Select(p => new CheckBox { IsChecked = true, Margin = new(0, 0, 0, 4) }).ToList();
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
        byte[]? settings = null;
        string Name() => (string)printer.SelectedItem;

        bool Try(Action action)
        {
            (error.Text, error.Foreground) = ("", Glyphs.Selected);
            try { action(); return true; }
            catch (Exception e) when (e is DomainException or VisitFileException) { error.Text = Tr.Text(e.Message); return false; }
        }
        void Refresh()
        {
            settings = null;
            IReadOnlyList<Paper> papers = [];
            Try(() => { papers = Printers.Papers(Name()); settings = Printers.Settings(Name()); });
            foreach (var (box, p) in boxes.Zip(pages))
                box.Content = Tr.F($"{p.Name} — {p.Width:0} × {p.Height:0} мм, {(PrintLayout.Find(papers, p.Width, p.Height) is { } paper ? Tr.F($"бумага «{paper.Name}»") : Tr.T("такой бумаги у принтера нет"))}");
        }
        printer.SelectionChanged += (_, _) => Refresh();
        setup.Click += (_, _) => Try(() => settings = Printers.Settings(Name(), new WindowInteropHelper(Window.GetWindow(setup)!).Handle, settings) ?? settings);

        var test = new Button { Content = Tr.T("Напечатать контрольный лист"), HorizontalAlignment = HorizontalAlignment.Left };
        var control = SheetLayout.ControlSheet();
        test.Click += (_, _) => Try(() =>
        {
            if (Print(Name(), settings, control.Name, [new(DrawingFiles.Write(control, DrawingFormat.Pdf), 0, control.Name, control.Width, control.Height)], 1, false))
                (error.Text, error.Foreground) = (Tr.F($"Контрольный лист отправлен на печать. Измерьте отрезки: должно быть {SheetLayout.ControlLength:0} ± {SheetLayout.ControlTolerance:0} мм."), Theme.Get("Ink"));
        });

        var all = new CheckBox { Content = Tr.T("Все листы"), IsChecked = true, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) };
        all.Click += (_, _) => { foreach (var b in boxes) b.IsChecked = all.IsChecked; };
        var list = new StackPanel();
        foreach (var b in boxes) list.Children.Add(b);
        StackPanel Line(params UIElement[] parts) { var l = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 10) }; foreach (var x in parts) l.Children.Add(x); return l; }
        var panel = new StackPanel
        {
            Margin = new(18), Width = 620,
            Children =
            {
                Line(new TextBlock { Text = Tr.T("Принтер"), Width = 80, VerticalAlignment = VerticalAlignment.Center }, printer, setup), actual, shrink, all,
                new Border { BorderBrush = Theme.Get("Border"), BorderThickness = new(1), Padding = new(8), Margin = new(0, 0, 0, 10), Child = new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } },
                Line(new TextBlock { Text = Tr.T("Копий"), Width = 80, VerticalAlignment = VerticalAlignment.Center }, copies), test, error,
            },
        };
        string? done = null;
        var window = InputDialog.Shell(owner, Tr.T("Печать"), panel, Tr.T("Печать"));
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            bool sent = false;
            Try(() =>
            {
                var chosen = pages.Where((_, i) => boxes[i].IsChecked == true).ToList();
                if (chosen.Count == 0) throw new DomainException(Tr.T("Отметьте хотя бы один лист."));
                if (!int.TryParse(copies.Text.Trim(), out int n) || n is < 1 or > 99) throw new DomainException(Tr.T("Число копий — от 1 до 99."));
                sent = Print(Name(), settings, title, chosen, n, shrink.IsChecked == true);
                if (sent) done = Tr.F($"На принтер «{Name()}» отправлено листов: {chosen.Count * n}{(shrink.IsChecked == true ? Tr.T(", с уменьшением до бумаги") : Tr.T(", фактический размер"))}.");
            });
            e.Cancel = !sent;
        };
        Refresh();
        window.ShowDialog();
        return done;
    }

    private static bool Print(string printer, byte[]? settings, string title, IReadOnlyList<PrintPage> pages, int copies, bool shrink)
    {
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try { return Printers.Print(printer, settings ?? Printers.Settings(printer)!, title, pages, copies, shrink); }
        finally { System.Windows.Input.Mouse.OverrideCursor = null; }
    }
}
