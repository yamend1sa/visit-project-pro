using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Infrastructure.Ai;

namespace Visit.Desktop;

/// <summary>Ввод текста задания.</summary>
public static class BriefDialog
{
    public static string? Ask(Window owner)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 560, Height = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 8) };
        var note = new TextBlock { Text = Tr.T("Вставьте текст задания или загрузите текстовый файл. Например: «На первом этаже 6 камер в коридоре. Архив 30 дней»."), TextWrapping = TextWrapping.Wrap, Width = 560 };
        var load = new Button { Content = Tr.T("Загрузить TXT…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        load.Click += (_, _) =>
        {
            var d = new OpenFileDialog { Filter = Tr.T("Текст (*.txt)|*.txt") };
            if (d.ShowDialog() != true) return;
            try { if (new FileInfo(d.FileName).Length > 1_000_000) note.Text = Tr.T("Файл больше 1 МБ. Скопируйте из него нужную часть."); else box.Text = File.ReadAllText(d.FileName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { note.Text = Tr.F($"Файл не прочитан: {Tr.Text(e.Message)}"); }
        };
        var w = InputDialog.Shell(owner, Tr.T("Задание заказчика"), new StackPanel { Margin = new Thickness(18), Children = { note, box, load } }, Tr.T("Разобрать"));
        w.Loaded += (_, _) => box.Focus();
        return w.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}

/// <summary>Наборы локальных моделей: установка из файлов, лицензии, выгрузка и проверка качества.</summary>
public static class AiDialog
{
    public static void Show(Window owner, AssistantHost host, MainViewModel vm)
    {
        var list = new StackPanel();
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8), MinHeight = 34 };
        var bar = new ProgressBar { Height = 8, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        CancellationTokenSource? stop = null;
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var cancel = new Button { Content = Tr.T("Прервать"), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        cancel.Click += (_, _) => stop?.Cancel();

        void Fill()
        {
            list.Children.Clear();
            foreach (var (kind, name) in new[] { (AiKind.Model, Tr.T("Модель для плана, чата и задания")), (AiKind.Speech, Tr.T("Распознавание речи")) })
            {
                (AiManifest Manifest, string Folder)? found = null;
                string? trouble = null;
                try { found = host.Store.Find(kind); }
                catch (Exception e) when (e is DomainException or IOException or UnauthorizedAccessException) { trouble = Tr.Text(e.Message); }
                var panel = new StackPanel { Children = { new TextBlock { Text = name, FontWeight = FontWeights.SemiBold } } };
                if (found is not { } f) panel.Children.Add(Line(trouble ?? Tr.T("Не установлено. Программа работает без неё: команды, распознавание плана по правилам, расчёты и документы доступны.")));
                else
                {
                    var m = f.Manifest;
                    panel.Children.Add(Line(Tr.F($"{m.Title}, версия {m.Version}. Движок: {m.EngineKind} {m.EngineVersion}. Занимает {m.Size / 1e9:0.0} ГБ.")));
                    panel.Children.Add(Line(Tr.F($"Лицензия модели: {m.ModelLicense}. Лицензия движка: {m.EngineLicense}. Источник: {m.Source}.")));
                    var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                    row.Children.Add(Make(Tr.T("Тексты лицензий"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{Path.Combine(f.Folder, m.LicenseFiles[0].Replace('/', '\\'))}\"") { UseShellExecute = true })));
                    row.Children.Add(Make(Tr.T("Удалить набор"), async () =>
                    {
                        if (!vm.Confirm(Tr.F($"Удалить «{m.Title}» с этого компьютера? Проекты не изменятся. Набор можно установить снова из файлов."))) return;
                        await host.Unload();
                        try { host.Store.Remove(kind); status.Text = Tr.T("Набор удалён."); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = Tr.F($"Набор не удалён полностью: {Tr.Text(e.Message)}"); }
                        host.Reload();
                        Fill();
                    }));
                    panel.Children.Add(row);
                }
                list.Children.Add(new Border { Child = panel, BorderBrush = Brush("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Background = Brush("Surface") });
            }
        }

        async Task Work(string what, Func<CancellationToken, Task> work)
        {
            if (stop is not null) return;
            using var source = stop = new CancellationTokenSource();
            status.Text = what;
            buttons.IsEnabled = list.IsEnabled = false;
            cancel.Visibility = bar.Visibility = Visibility.Visible;
            bar.Value = 0;
            try { await work(source.Token); }
            catch (OperationCanceledException) { status.Text = Tr.T("Прервано. Установленные наборы не изменились."); }
            catch (Exception e) when (e is DomainException or ModelException or VisitFileException or IOException or UnauthorizedAccessException) { status.Text = Tr.Text(e.Message); }
            finally
            {
                stop = null;
                buttons.IsEnabled = list.IsEnabled = true;
                cancel.Visibility = bar.Visibility = Visibility.Collapsed;
            }
        }

        Task Install(string source) => Work(Tr.T("Проверяю файлы…"), async token =>
        {
            await host.Unload();
            var progress = new Progress<(string File, double Percent)>(p => { if (stop is not null) (bar.Value, status.Text) = (p.Percent, Tr.F($"Копирую и проверяю {p.File}")); });
            AiManifest m;
            try { m = await Task.Run(() => host.Store.Install(source, progress, token), token); }
            finally { host.Reload(); }
            Fill();
            status.Text = Tr.F($"Установлено: {m.Title}. Контрольные суммы файлов совпали.");
        });

        buttons.Children.Add(Make(Tr.T("Установить из папки…"), async () => { var d = new OpenFolderDialog { Title = Tr.T("Папка набора с файлом visit-ai.json") }; if (d.ShowDialog() == true) await Install(d.FolderName); }));
        buttons.Children.Add(Make(Tr.T("Установить из ZIP…"), async () => { var d = new OpenFileDialog { Filter = Tr.T("Набор модели (*.zip)|*.zip") }; if (d.ShowDialog() == true) await Install(d.FileName); }));
        buttons.Children.Add(Make(Tr.T("Проверить качество…"), async () =>
        {
            var d = new OpenFileDialog { Filter = Tr.F($"Размеченный набор|{LabelSet.FileName}"), Title = Tr.T("Размеченный набор") };
            if (d.ShowDialog() != true) return;
            string? text = null;
            await Work(Tr.T("Измеряю…"), async token =>
            {
                var folder = Path.GetDirectoryName(d.FileName)!;
                var set = LabelSet.Read(await File.ReadAllTextAsync(d.FileName, token));
                var progress = new Progress<string>(t => { if (stop is not null) status.Text = t; });
                var scores = await Task.Run(() => Quality.Run(set, VisitFile.Load(Path.Combine(folder, set.Project)).State, host.Assistant, host.Speech, CatalogSeed.TestModels,
                    p => PlanSource.Load(File.ReadAllBytes(Path.Combine(folder, p.File)), p.Format, 0), v => Wav.Read(File.ReadAllBytes(Path.Combine(folder, v.File))), progress, token), token);
                text = Quality.Report(set, scores, Tr.F($"{Environment.OSVersion}, потоков {Environment.ProcessorCount}"), host.Engine?.Name, host.Speech?.Name);
                status.Text = Tr.T("Измерение закончено.");
            });
            if (text is null) return;
            var box = new TextBox { Text = text, IsReadOnly = true, FontFamily = new("Consolas"), FontSize = 12, Width = 980, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 0, 0, 12) };
            if (InputDialog.Shell(owner, Tr.T("Качество помощника"), new StackPanel { Margin = new(18), Children = { box } }, Tr.T("Сохранить в файл…")).ShowDialog() != true) return;
            var save = new SaveFileDialog { Filter = Tr.T("Текст (*.txt)|*.txt"), FileName = "Качество помощника.txt" };
            if (save.ShowDialog() != true) return;
            try { File.WriteAllText(save.FileName, text, new System.Text.UTF8Encoding(true)); status.Text = Tr.F($"Сохранено: {save.FileName}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = Tr.F($"Отчёт не сохранён. {Tr.Text(e.Message)}"); }
        }));

        var note = new TextBlock
        {
            Text = Tr.T("Наборы ставятся из заранее подготовленных файлов. Программа ничего не скачивает и ничего не отправляет: модель запускается на этом компьютере и доступна только самой программе."),
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted"), Margin = new Thickness(0, 0, 0, 10),
        };
        Fill();
        var window = InputDialog.Shell(owner, Tr.T("Модели и голос"), new StackPanel { Margin = new Thickness(18), Width = 600, Children = { note, list, buttons, status, bar, cancel } }, Tr.T("Закрыть"));
        window.Closing += (_, e) => { if (stop is not null) { stop.Cancel(); e.Cancel = true; } };
        window.ShowDialog();

        static Button Make(string text, Action click) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6) }; b.Click += (_, _) => click(); return b; }
        static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        static Brush Brush(string key) => Theme.Get(key);
    }
}
