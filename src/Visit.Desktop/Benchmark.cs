using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>
/// Замер на открытом проекте. Правки выполняются на копии в памяти и во временной папке: сам проект не меняется.
/// Без участия человека: VisitProjectPro.exe --benchmark проект.visit отчёт.txt — см. <see cref="MainWindow.Measure"/>.
/// </summary>
public static class Benchmark
{
    private const int Repeats = 5;

    public static async Task<string> Run(MainViewModel vm, SceneArea area, string ai, IProgress<string> progress, double? firstOpen = null)
    {
        var computer = Computer.Read();
        var state = vm.State;
        var process = Process.GetCurrentProcess();
        using var gpu = new VideoMemory();
        var text = new List<string>();
        double Memory() { process.Refresh(); return process.WorkingSet64 / 1048576.0; }
        void Line(string name, IReadOnlyList<double> ms) => text.Add($"{name}: медиана {ms.Order().ElementAt(ms.Count / 2):0} мс, наибольшее {ms.Max():0} мс (повторов {ms.Count})");
        static double Time(Action a) { var w = Stopwatch.StartNew(); a(); return w.Elapsed.TotalMilliseconds; }
        Task<List<double>> Repeat(Action a) => Task.Run(() => Enumerable.Range(0, Repeats).Select(_ => Time(a)).ToList());

        int cameras = state.Devices.Values.Count(d => d.Type == DeviceType.Camera);
        text.Add("Замер быстродействия VISIT Project Pro");
        text.Add($"Дата: {DateTime.Now:dd.MM.yyyy HH:mm}");
        text.Add(computer.IsTarget ? "Компьютер: соответствует целевому по техническому заданию" : "Компьютер: ДРУГОЙ, не целевой (целевой — Intel Core i3-12100F, 16 ГБ, RTX 2060 SUPER 8 ГБ)");
        text.Add($"Операционная система: {computer.System}");
        text.Add($"Процессор: {computer.Processor}, потоков {computer.Threads}");
        text.Add($"Оперативная память, доступно программе: {computer.MemoryGb:0.#} ГБ");
        text.Add($"Видеокарта: {computer.Video}{(computer.VideoGb is { } g ? $", {g:0.#} ГБ" : "")}; драйвер {computer.Driver}; уровень ускорения WPF {computer.RenderTier} из 2");
        text.Add($"Накопитель: {computer.Disk}, свободно {computer.FreeGb:0} ГБ");
        text.Add($"Версия программы: {typeof(Benchmark).Assembly.GetName().Version?.ToString(3)}");
        text.Add(ai);
        text.Add($"Набор данных: «{state.Name}»; этажей {state.Floors.Count}, камер {cameras}, устройств {state.Devices.Count}, линий {state.Lines.Count}, участков {state.Segments.Count}, объектов плана {state.PlanObjects.Count}");
        foreach (var same in state.Plans.Values.Where(p => state.Attachments.ContainsKey(p.AttachmentId)).GroupBy(p => (state.Attachments[p.AttachmentId].FileName, state.Attachments[p.AttachmentId].Size, p.Width, p.Height, p.Kind)))
            text.Add($"Подложка: {same.Key.FileName}, {same.Key.Size / 1024.0:0} КБ, {same.Key.Width:0} × {same.Key.Height:0} {(same.Key.Kind == PlanKind.Pdf ? "пт (PDF)" : "точек")}; этажей с ней: {same.Count()}");
        text.Add("");
        text.Add(firstOpen is { } f ? $"Первое открытие в новом запуске программы, до показа плана: {f:0} мс (кэш диска Windows не очищался)"
            : "Первое открытие: не измерено, проект уже был открыт. Оно измеряется запуском benchmark.cmd.");

        var dir = Directory.CreateTempSubdirectory("visit-perf-").FullName;
        try
        {
            string file = Path.Combine(dir, "Замер.visit");
            progress.Report("Сохранение и открытие…");
            Line("Сохранение", await Repeat(() => VisitFile.Save(file, state)));
            text.Add($"Размер файла: {new FileInfo(file).Length / 1048576.0:0.##} МБ");
            Line("Открытие файла (чтение и проверка)", await Repeat(() => VisitFile.Load(file)));
            progress.Report("Расчёты…");
            Line("Полный пересчёт длин, лотков и материалов", await Repeat(() => Materials.Calculate(state, Calculator.Calculate(state))));
            Line("Проверка проекта", await Repeat(() => { var r = Calculator.Calculate(state); ProjectCheck.Run(state, r, Materials.Calculate(state, r), Cutting.Plan(state, r)); }));
            var editor = new ProjectEditor(state);
            var camera = state.Devices.Values.Where(d => d.Type == DeviceType.Camera).MinBy(d => d.Number);
            if (camera is not null)
                Line("Перемещение камеры с пересчётом", await Task.Run(() =>
                    Enumerable.Range(1, Repeats).Select(i => Time(() => editor.Execute("Замер", s => RouteEditor.MoveDevice(s, camera.Id, new(camera.X + 0.1 * i, camera.Y)), true))).ToList()));
            progress.Report("Выпуск документов…");
            Line("Экспорт: план трасс в PDF и кабельный журнал в XLSX", await Task.Run(() =>
            {
                var check = CheckReport.Create(state);
                var info = new SetInfo(DateOnly.FromDateTime(DateTime.Today), "Замер", "", true, null);
                return Enumerable.Range(0, Repeats).Select(i => Time(() =>
                {
                    var parts = ProjectSet.Create(state, null, null, Proposal.Empty, Audience.Engineer, [SetDocument.Routes, SetDocument.Journal], info, DrawingFiles.Underlay, check, out _);
                    string to = Directory.CreateDirectory(Path.Combine(dir, $"Экспорт {i}")).FullName;
                    Releases.Save(to, Releases.Build(parts, [ReportFormat.Pdf], [ReportFormat.Xlsx], [DrawingFormat.Pdf], null));
                })).ToList();
            }));
            var files = new DirectoryInfo(Path.Combine(dir, "Экспорт 0")).GetFiles("*", SearchOption.AllDirectories);
            text.Add($"Выпущено файлов: {files.Length}, {files.Sum(x => x.Length) / 1048576.0:0.##} МБ");

            // Правленая копия сохраняется и открывается заново: счётчики, метраж и правка должны совпасть.
            var (was, now) = await Task.Run(() => { VisitFile.Save(file, editor.State); return (editor.State, VisitFile.Load(file).State); });
            static string Count(ProjectState s) { var r = Calculator.Calculate(s); return $"камер {s.Devices.Values.Count(d => d.Type == DeviceType.Camera)}, линий {s.Lines.Count}, участков {s.Segments.Count}, кабель {r.Net:0.00} м, с запасом {r.Total:0.00} м"; }
            text.Add($"Сверка после {(camera is null ? "" : $"{Repeats} перемещений камеры «{camera.Name}» и ")}повторного открытия:");
            text.Add($"  до записи:      {Count(was)}");
            text.Add($"  после открытия: {Count(now)}");
            if (camera is not null) text.Add($"  положение камеры: было {camera.X:0.00}; {camera.Y:0.00}, после открытия {now.Devices[camera.Id].X:0.00}; {now.Devices[camera.Id].Y:0.00}");
            text.Add(VisitFile.Canonical(was) == VisitFile.Canonical(now) ? "  все данные проекта совпали" : "  ОШИБКА: данные после открытия отличаются");
        }
        catch (DomainException e) { text.Add($"Расчёт прерван: {Tr.Text(e.Message)}"); }
        finally { Directory.Delete(dir, true); }

        // Проект из командной строки можно править прямо в окне: так видно время до обновления плана и таблиц.
        if (firstOpen is not null && state.Devices.Values.Where(d => d.Type == DeviceType.Camera).MinBy(d => d.Number) is { } moved)
        {
            var response = new List<double>();
            for (int i = 1; i <= Repeats; i++)
            {
                await Idle();
                var watch = Stopwatch.StartNew();
                vm.Try("Замер", s => RouteEditor.MoveDevice(s, moved.Id, new(moved.X + 0.1 * i, moved.Y)));
                await Idle();
                response.Add(watch.Elapsed.TotalMilliseconds);
            }
            Line("Отклик окна на перемещение камеры, до обновления плана и таблиц", response);
            vm.Editor.MarkSaved(vm.State);
        }

        var (view, light, whole) = (vm.View, vm.LightScene, vm.WholeBuilding);
        try
        {
            foreach (bool simple in new[] { false, true })
            {
                string mode = simple ? "облегчённый режим" : "обычный режим";
                progress.Report($"Модель здания, {mode}…");
                vm.View = CenterView.Plan;
                (vm.LightScene, vm.WholeBuilding) = (simple, true);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Idle();
                double before = Memory();
                double open = Time(() => vm.View = CenterView.Model);
                var first = Stopwatch.StartNew();
                await Idle();
                double shown = open + first.Elapsed.TotalMilliseconds;
                double fps = await Frames(area, TimeSpan.FromSeconds(5));
                text.Add("");
                text.Add($"3D, здание целиком, {mode}: предметов {area.Scene?.Items.Count}, треугольников {area.Scene?.Triangles}");
                text.Add($"  построение сцены {area.BuildTime.TotalMilliseconds:0} мс, до первого показа {shown:0} мс");
                text.Add($"  кадров в секунду при вращении: {fps:0.#} (не выше частоты обновления экрана), окно {area.ActualWidth:0} × {area.ActualHeight:0}");
                gpu.Sample();
                text.Add($"  память программы: до открытия {before:0} МБ, с моделью {Memory():0} МБ");
            }
        }
        finally { (vm.LightScene, vm.WholeBuilding, vm.View) = (light, whole, view); }
        process.Refresh();
        text.Add("");
        text.Add($"Наибольшая память программы за время работы: {process.PeakWorkingSet64 / 1048576.0:0} МБ");
        text.Add(gpu.PeakMb is { } peak ? $"Наибольшая выделенная видеопамять программы при показе 3D: {peak:0} МБ (счётчик Windows «GPU Process Memory»)"
            : "Видеопамять: не измерено, счётчик Windows «GPU Process Memory» недоступен. Её показывает «Диспетчер задач → Подробности → Выделенная память графического процессора».");
        text.Add("Предельные значения в проекте не заданы (решение Р13), поэтому отчёт содержит замеры без вывода «соответствует».");
        return string.Join(Environment.NewLine, text);
    }

    private static Task Idle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    /// <summary>Число кадров, которые успевает показать графическая подсистема, пока модель вращается.</summary>
    private static async Task<double> Frames(SceneArea area, TimeSpan time)
    {
        int count = 0;
        TimeSpan last = default;
        void Tick(object? sender, EventArgs e)
        {
            // Событие может приходить чаще кадров: считаются только новые.
            if (((RenderingEventArgs)e).RenderingTime is var now && now == last) return;
            last = now;
            count++;
            area.Spin(1);
        }
        CompositionTarget.Rendering += Tick;
        var watch = Stopwatch.StartNew();
        try { await Task.Delay(time); }
        finally { CompositionTarget.Rendering -= Tick; }
        return count / watch.Elapsed.TotalSeconds;
    }
}

public partial class MainWindow
{
    /// <summary>Замер без участия человека: первое открытие файла в этом запуске, затем повторы. Восстановление и база клиентов не запускаются.</summary>
    public async Task<string> Measure(string file)
    {
        var watch = Stopwatch.StartNew();
        var state = VisitFile.Load(file).State;
        _vm.Attach(new ProjectEditor(state));
        PlanArea.Fit();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        double first = watch.Elapsed.TotalMilliseconds;
        // Вопрос о слабом компьютере не нужен: измеряются оба режима 3D.
        _vm.BeforeScene = () => { };
        return await Benchmark.Run(_vm, SceneArea, _ai.Report, new Progress<string>(t => _vm.Status = $"Замер: {t}"), first);
    }
}
