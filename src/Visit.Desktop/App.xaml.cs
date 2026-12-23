using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Visit.Infrastructure;

namespace Visit.Desktop;

public partial class App : System.Windows.Application
{
    public const string ProductName = "VISIT Project Pro";
    public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentCulture = ru;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(ru.IetfLanguageTag)));

        // Отчёты замера и самопроверки — на русском при любом языке программы.
        Tr.Use(e.Args is ["--benchmark" or "--selfcheck", ..] ? Phrases.Russian : Visit.Desktop.MainWindow.SavedLanguage);
        // Числа и даты одинаковы на всех языках; меняется только язык сообщений самой Windows и .NET.
        if (Tr.Language == "en") CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");

        DispatcherUnhandledException += (_, a) =>
        {
            // Работа инженера важнее закрытия окна: ошибка записывается, проект остаётся открытым.
            Log(a.Exception);
            MessageBox.Show(Tr.F($"Непредвиденная ошибка: {Reason(a.Exception)}\n\nПроект остаётся открытым. Сохраните его под новым именем.\nПодробности: {LogPath}"),
                ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };
        // Замер и самопроверка всегда идут в отдельной программе.
        if (e.Args is not ["--benchmark" or "--selfcheck", ..])
        {
            // Работающей программе разрешается выйти на передний план.
            AllowSetForegroundWindow(-1);
            _instance = SingleInstance.Start($"VisitProjectPro-{System.Diagnostics.Process.GetCurrentProcess().SessionId}", e.Args, TimeSpan.FromSeconds(8));
            if (_instance is null) { Shutdown(); return; }
        }
        MainWindow? window = null;
        // Слушать нужно сразу: второй файл могли открыть, пока окно первой программы ещё строится.
        _ = _instance?.Listen(files => Dispatcher.BeginInvoke(() => window?.OpenFromOutside(files)));
        try
        {
            window = new MainWindow();
            window.Show();
        }
        catch (Exception x)
        {
            GiveUp(x, e.Args is ["--benchmark" or "--selfcheck", _, var report] ? report : null);
            return;
        }
        if (e.Args is ["--benchmark", var project, var to]) WriteReport(to, async () => (await window.Measure(project), true));
        else if (e.Args is ["--selfcheck", var folder, var file]) WriteReport(file, () => Task.Run(() => SelfCheck.Run(folder)));
        else window.Start(e.Args);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    private SingleInstance? _instance;

    /// <summary>Программа закрывается: следующий запуск открывает своё окно, а не передаёт файлы сюда.</summary>
    public void LetNextStart() { _instance?.Dispose(); _instance = null; }

    /// <summary>Запуск без участия человека. Код выхода 0 — выполнено, 1 — ошибка или расхождение, причина в отчёте.</summary>
    private async void WriteReport(string file, Func<Task<(string Text, bool Passed)>> run)
    {
        (string Text, bool Passed) result;
        try { result = await run(); }
        catch (Exception x) { result = (Tr.F($"Не выполнено: {Tr.Text(x.Message)}"), false); }
        try { File.WriteAllText(file, result.Text, new System.Text.UTF8Encoding(true)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log(x); result.Passed = false; }
        Shutdown(result.Passed ? 0 : 1);
    }

    /// <summary>Окно не открылось. Без него программа осталась бы невидимой и перехватывала следующие запуски, поэтому она называет причину и закрывается.</summary>
    private static void GiveUp(Exception x, string? report)
    {
        Log(x);
        if (report is null)
            MessageBox.Show(Tr.F($"Программа не смогла открыть окно и закроется: {Reason(x)}\n\nПроекты не изменились.\nПодробности: {LogPath}"),
                ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        else
        {
            try { File.WriteAllText(report, Tr.F($"Не выполнено: {Reason(x)}"), new System.Text.UTF8Encoding(true)); }
            catch (Exception y) when (y is IOException or UnauthorizedAccessException) { Log(y); }
        }
        Environment.Exit(1);
    }

    // Внешнее сообщение разметки говорит только, что значение не подошло; причина лежит внутри.
    private static string Reason(Exception e) => e.GetBaseException().Message;

    private static string LogPath => Path.Combine(DataDir, "errors.log");

    private static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(LogPath, $"{DateTime.Now:O}\n{e}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void CommitFocusedInput()
    {
        if (Keyboard.FocusedElement is TextBox t) t.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private void CommitOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitFocusedInput();
        ((TextBox)sender).SelectAll();
    }

    // Первый щелчок выделяет всё значение, следующий ставит курсор: иначе новое число дописывалось бы к старому.
    private void FocusByClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox { IsKeyboardFocusWithin: false } box) return;
        box.Focus();
        e.Handled = true;
    }

    private void SelectAll(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();
}
