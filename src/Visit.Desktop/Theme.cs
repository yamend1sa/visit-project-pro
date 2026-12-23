using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Visit.Application;

namespace Visit.Desktop;

/// <summary>Светлая или тёмная тема. Кисти лежат в ресурсах программы под именами палитры и заменяются без перезапуска.</summary>
public static class Theme
{
    private static readonly Dictionary<string, Brush> Brushes = [];

    static Theme() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => PaintCaption((Window)w)));

    public static bool IsDark { get; private set; }
    /// <summary>Тема сменилась: рисунки и строки таблиц нужно построить заново.</summary>
    public static event Action? Changed;

    public static Brush Get(string key) => Brushes[key];

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var r = System.Windows.Application.Current.Resources;
        foreach (var t in Palette.Tones) r[t.Key] = Brushes[t.Key] = Frozen(t.Of(dark));
        // Стандартные элементы без своего вида берут системные цвета.
        foreach (var (key, name) in new[]
        {
            (SystemColors.WindowBrushKey, "Surface"), (SystemColors.WindowTextBrushKey, "Ink"), (SystemColors.ControlBrushKey, "Panel"), (SystemColors.ControlTextBrushKey, "Ink"),
            (SystemColors.HighlightBrushKey, "Selection"), (SystemColors.HighlightTextBrushKey, "Ink"), (SystemColors.InactiveSelectionHighlightBrushKey, "Selection"), (SystemColors.InactiveSelectionHighlightTextBrushKey, "Ink"),
            (SystemColors.MenuBrushKey, "Surface"), (SystemColors.MenuTextBrushKey, "Ink"), (SystemColors.InfoBrushKey, "Surface"), (SystemColors.InfoTextBrushKey, "Ink"), (SystemColors.GrayTextBrushKey, "Muted"),
        }) r[key] = Brushes[name];
        foreach (Window w in System.Windows.Application.Current.Windows) PaintCaption(w);
        Changed?.Invoke();
    }

    /// <summary>Цвет из палитры, который меняется вместе с темой.</summary>
    public static T Use<T>(this T e, DependencyProperty property, string key) where T : FrameworkElement
    {
        e.SetResourceReference(property, key);
        return e;
    }

    public static Brush Frozen(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }

    private static void PaintCaption(Window w)
    {
        if (new WindowInteropHelper(w).Handle is var h && h == 0) return;
        int on = IsDark ? 1 : 0;
        try { _ = DwmSetWindowAttribute(h, 20, ref on, sizeof(int)); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    // 20 — тёмный заголовок окна; Windows до версии 20H1 его не знает и оставляет обычный.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>Сообщение и вопрос в цветах темы.</summary>
public static class Message
{
    public static void Tell(Window owner, string title, string text, bool warning = false) => Show(owner, title, text, warning, (Tr.T("Закрыть"), true));
    public static bool Agree(Window owner, string title, string text, string? yes = null, string? no = null) => Show(owner, title, text, false, (yes ?? Tr.T("Продолжить"), true), (no ?? Tr.T("Отмена"), null)) == true;
    /// <param name="cancel">Подпись отмены; пусто — обычная, null — без отмены.</param>
    /// <returns>null — отмена.</returns>
    public static bool? YesNo(Window owner, string title, string text, string? yes = null, string? no = null, string? cancel = "") =>
        Show(owner, title, text, false, cancel is null ? [(yes ?? Tr.T("Да"), true), (no ?? Tr.T("Нет"), false)] : [(yes ?? Tr.T("Да"), true), (no ?? Tr.T("Нет"), false), (cancel.Length > 0 ? cancel : Tr.T("Отмена"), null)]);

    private static bool? Show(Window owner, string title, string text, bool warning, params (string Text, bool? Answer)[] buttons)
    {
        bool? answer = null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 18, 0, 0) };
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, MinWidth = 260 };
        var panel = new StackPanel { Margin = new(20, 18, 20, 16) };
        if (warning) panel.Children.Add(new TextBlock { Text = Tr.T("Внимание"), FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 8), Foreground = Theme.Get("Warning") });
        panel.Children.Add(new ScrollViewer { Content = body, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(row);
        var window = new Window
        {
            Title = title, Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = new("Segoe UI"), FontSize = 13,
            Owner = owner.IsLoaded ? owner : null, WindowStartupLocation = owner.IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            var (label, value) = buttons[i];
            var b = new Button { Content = label, MinWidth = 90, IsDefault = i == 0, IsCancel = i == buttons.Length - 1, Margin = new(i == 0 ? 0 : 6, 0, 0, 0) };
            b.Click += (_, _) => { answer = value; window.DialogResult = true; };
            row.Children.Add(b);
        }
        window.Loaded += (_, _) => ((Button)row.Children[0]).Focus();
        window.ShowDialog();
        return answer;
    }
}
