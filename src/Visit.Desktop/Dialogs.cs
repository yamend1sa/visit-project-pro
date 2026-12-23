using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Небольшое окно с полями ввода. Возвращает введённые строки либо null при отмене.</summary>
public static class InputDialog
{
    public static string[]? Ask(Window? owner, string title, string ok, params (string Label, string Value)[] fields)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var boxes = new List<TextBox>();
        foreach (var (label, value) in fields)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var box = new TextBox { Text = value, MinWidth = 280, Margin = new Thickness(0, 0, 0, 12) };
            boxes.Add(box);
            panel.Children.Add(box);
        }
        var window = Shell(owner, title, panel, ok);
        window.Loaded += (_, _) => { boxes[0].Focus(); boxes[0].SelectAll(); };
        return window.ShowDialog() == true ? [.. boxes.Select(b => b.Text)] : null;
    }

    public static Window Shell(Window? owner, string title, StackPanel panel, string ok)
    {
        var window = new Window
        {
            Title = title, Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = new("Segoe UI"), FontSize = 13,
        };
        var accept = new Button { Content = ok, IsDefault = true, MinWidth = 90 };
        accept.Click += (_, _) => window.DialogResult = true;
        var cancel = new Button { Content = Tr.T("Отмена"), IsCancel = true, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0) };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel } });
        // Окно только для просмотра: отменять нечего, Esc закрывает его.
        if (ok == Tr.T("Закрыть")) { accept.IsCancel = true; cancel.IsCancel = false; cancel.Visibility = Visibility.Collapsed; }
        return window;
    }
}

public static class PinDialog
{
    public static PinDecision Ask(Window owner, string segments, bool canKeep)
    {
        var decision = PinDecision.Cancel;
        var panel = new StackPanel { Margin = new Thickness(18), MaxWidth = 460 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14), Text = Tr.F($"Правка изменит закреплённые участки:\n{segments}\n\nПроект пока не изменён. Выберите, что сделать.") });
        var window = new Window
        {
            Title = Tr.T("Закреплённый участок"), Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = new("Segoe UI"), FontSize = 13,
        };
        void Add(string text, PinDecision d)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 0, 6), IsCancel = d == PinDecision.Cancel, IsDefault = d == PinDecision.Cancel };
            b.Click += (_, _) => { decision = d; window.DialogResult = d != PinDecision.Cancel; };
            panel.Children.Add(b);
        }
        if (canKeep) Add(Tr.T("Оставить участок и достроить ответвление"), PinDecision.KeepWithBranch);
        Add(Tr.T("Открепить и применить правку"), PinDecision.Unpin);
        Add(Tr.T("Отменить правку"), PinDecision.Cancel);
        window.ShowDialog();
        return decision;
    }
}

public static class SlackDialog
{
    public static SlackSettings? Ask(Window owner, SlackSettings s)
    {
        var modes = new (SlackMode Mode, string Text)[]
        {
            (SlackMode.Combined, Tr.T("Процент и концы: L × (1 + %) + A + B")), (SlackMode.Percent, Tr.T("Только процент")),
            (SlackMode.Fixed, Tr.T("Только концы")), (SlackMode.Individual, Tr.T("Своё значение для каждой линии")),
        };
        var mode = new ComboBox { Margin = new Thickness(0, 0, 0, 12), SelectedIndex = Array.FindIndex(modes, m => m.Mode == s.Mode) };
        foreach (var m in modes) mode.Items.Add(m.Text);
        var panel = new StackPanel { Margin = new Thickness(18), Width = 360, Children = { new TextBlock { Text = Tr.T("Режим запаса"), Margin = new Thickness(0, 0, 0, 4) }, mode } };
        TextBox Field(string label, double value)
        {
            var box = new TextBox { Text = value.ToString("0.###"), Width = 90 };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(row);
            return box;
        }
        TextBox[] f = [Field(Tr.T("Процент, %"), s.Percent), Field(Tr.T("Камера, м"), s.Camera), Field(Tr.T("Коммутатор, м"), s.Switch),
            Field(Tr.T("Шкаф, м"), s.Cabinet), Field(Tr.T("Розетка, м"), s.Socket), Field(Tr.T("Точка доступа, м"), s.AccessPoint), Field(Tr.T("Остальные устройства, м"), s.Other)];
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(error);

        SlackSettings? result = null;
        var window = InputDialog.Shell(owner, Tr.T("Запас кабеля"), panel, Tr.T("Применить"));
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            var v = new double[f.Length];
            for (int i = 0; i < f.Length; i++)
                if (!NumberConverter.TryParse(f[i].Text, out v[i]) || v[i] < 0)
                {
                    error.Text = Tr.T("Введите неотрицательное число.");
                    Keyboard.Focus(f[i]);
                    e.Cancel = true;
                    return;
                }
            result = new(modes[mode.SelectedIndex].Mode, v[0], v[1], v[2], v[3], v[4], v[5], v[6]);
        };
        window.ShowDialog();
        return result;
    }
}
