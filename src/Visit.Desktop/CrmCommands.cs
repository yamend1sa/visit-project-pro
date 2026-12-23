using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Команды этапа 5: клиенты, фактические данные монтажа и выпуск комплекта.</summary>
public partial class MainWindow
{
    private CrmStore? _crm;
    private CrmWindow? _crmWindow;
    private ReminderWindow? _reminders;
    private readonly HashSet<(Guid, DateTimeOffset)> _shown = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };

    /// <summary>Открывает базу клиентов. Её отсутствие или поломка проектированию не мешает.</summary>
    private CrmStore OpenCrm()
    {
        if (_crm is not null) return _crm;
        var store = new CrmStore(Path.Combine(App.DataDir, "CRM"));
        var problems = store.Open();
        _crm = store;
        if (problems.Count > 0) Warn(Tr.F($"База клиентов открыта с замечаниями:\n{Reasons(problems)}"));
        return store;
    }

    private void StartCrm()
    {
        try
        {
            var store = OpenCrm();
            if (store.DailyBackup(DateOnly.FromDateTime(DateTime.Today)) is not null) _vm.Status = Tr.T("Сделана ежедневная резервная копия базы клиентов.");
        }
        catch (VisitFileException e) { _vm.Status = Tr.F($"База клиентов недоступна, проектирование работает без неё. {Tr.Text(e.Message)}"); return; }
        if (!_clock.IsEnabled) _clock.Tick += (_, _) => Remind();
        _clock.Start();
        Remind();
    }

    private void Remind()
    {
        if (_crm is null) return;
        var now = DateTimeOffset.Now;
        // Окно появляется само только при новом напоминании: закрытое не возвращается каждую минуту.
        var due = CrmCalendar.Missed(_crm.State, now).Where(r => _shown.Add((r.Id, r.At))).ToList();
        if (due.Count == 0) return;
        if (_reminders is null)
        {
            _reminders = new ReminderWindow(this, _crm, site => ShowCrm(site));
            _reminders.Closed += (_, _) => _reminders = null;
        }
        _reminders.Fill(now);
        _reminders?.Show();
    }

    private void OnCrm(object sender, RoutedEventArgs e) => ShowCrm(null);

    private void ShowCrm(Guid? site)
    {
        try
        {
            var store = OpenCrm();
            if (site is not null) _crmWindow?.Close();
            if (_crmWindow is null)
            {
                _crmWindow = new CrmWindow(this, _vm, store, site);
                _crmWindow.Closed += (_, _) => _crmWindow = null;
                _crmWindow.Show();
            }
            else { if (_crmWindow.WindowState == WindowState.Minimized) _crmWindow.WindowState = WindowState.Normal; _crmWindow.Activate(); }
        }
        catch (VisitFileException x) when (CrmStore.IsDamaged(x) && _crm is null) { Recover(Tr.Text(x.Message)); }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    }

    /// <summary>Повреждённую базу окно клиентов открыть не может, поэтому копия выбирается отсюда.</summary>
    private void Recover(string reason)
    {
        if (!_vm.Confirm(Tr.F($"{reason}\n\nВыбрать резервную копию? Она будет проверена отдельно, а повреждённая база останется рядом."))) return;
        string current = Path.Combine(App.DataDir, "CRM"), backups = Path.Combine(current, "backups"), target = $"{current} проверка копии {DateTime.Now:yyyy-MM-dd HHmmss}";
        var d = new OpenFileDialog { Filter = CrmWindow.BackupFilter, Title = Tr.T("Резервная копия"), InitialDirectory = Directory.Exists(backups) ? backups : "" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            CrmStore.Restore(d.FileName, target);
            string kept = CrmStore.Replace(current, target);
            StartCrm();
            _vm.Status = Tr.F($"База клиентов восстановлена из копии. Повреждённая сохранена: {kept}");
            ShowCrm(null);
        }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    }

    // ---------- Проекты объекта ----------

    /// <summary>Открывает связанный проект. Файл принимается только с тем же постоянным идентификатором.</summary>
    public bool OpenLinked(ProjectLink p)
    {
        if (p.Id == _vm.State.Id) { Activate(); return false; }
        if (_tabs.FirstOrDefault(t => t.Project.Editor.State.Id == p.Id) is { } open) { Switch(open); Activate(); return true; }
        string path = p.Path;
        if (!File.Exists(path))
        {
            var d = new OpenFileDialog { Filter = Filter, Title = Tr.F($"Где находится проект «{p.Name}»?") };
            if (d.ShowDialog(_crmWindow ?? (Window)this) != true) return false;
            path = d.FileName;
        }
        if (VisitFile.Load(path).State.Id is var id && id != p.Id) throw new DomainException(Tr.F($"Это другой проект: идентификатор не совпадает со связью «{p.Name}»."));
        if (!Load(path, path, dirty: false)) return false;
        Relink(path);
        Activate();
        return true;
    }

    /// <summary>Новый проект по заявке: заказчик и объект заносятся в реквизиты документов.</summary>
    public (ProjectState State, string Path)? CreateFor(Site x, Client c)
    {
        var d = new SaveFileDialog { Filter = Filter, DefaultExt = ".visit", FileName = Releases.SafeName($"{c.Name} — {x.Name}"), Title = Tr.T("Новый проект по заявке") };
        if (d.ShowDialog(_crmWindow ?? (Window)this) != true) return null;
        if (FindTab(d.FileName) is { } open) throw new DomainException(Tr.F($"Этот файл открыт на вкладке «{open.Name}». Выберите другое имя."));
        var s = ProjectState.CreateNew(Path.GetFileNameWithoutExtension(d.FileName));
        s = s with { Proposal = _vm.Prices.Template.Company with { Id = Guid.NewGuid(), LogoId = null, Customer = c.Name, Object = x.Address.Length > 0 ? $"{x.Name}, {x.Address}" : x.Name } };
        VisitFile.Save(d.FileName, s, BackupDir);
        return Load(d.FileName, d.FileName, dirty: false) ? (_vm.State, d.FileName) : null;
    }

    /// <summary>Открытый проект, сохранённый в файл: связь указывает на файл.</summary>
    public (ProjectState State, string Path) SavedProject()
    {
        if (_vm.FilePath is null || _vm.Editor.IsDirty)
        {
            if (!_vm.Confirm(Tr.F($"Перед связыванием проект «{_vm.State.Name}» нужно сохранить. Сохранить сейчас?")) || !Save(false)) throw new DomainException(Tr.T("Проект не сохранён, связь не создана."));
        }
        return (_vm.State, _vm.FilePath!);
    }

    /// <summary>После сохранения связанного проекта в CRM обновляются название, путь и утверждённые редакции. Договор не меняется.</summary>
    private void Relink(string path)
    {
        if (_crm is null || !_crm.State.Projects.TryGetValue(_vm.State.Id, out var link)) return;
        // Копия под другим именем не уводит связь с исходного файла, пока он существует.
        string at = link.Path.Length > 0 && File.Exists(link.Path) ? link.Path : path;
        try { _crm.Apply(Tr.T("Обновлена связь с проектом"), s => CrmEditor.LinkProject(s, link.SiteId, _vm.State, at, DateTimeOffset.Now)); }
        catch (Exception e) when (e is VisitFileException or DomainException) { _vm.Status += Tr.F($" Связь с объектом не обновлена: {Tr.Text(e.Message)}"); }
    }

    // ---------- Фактические данные ----------

    private void OnFactLines(object sender, RoutedEventArgs e) => Run(() =>
    {
        var s = _vm.State;
        if (s.Lines.IsEmpty) throw new DomainException(Tr.T("В проекте нет кабельных линий."));
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (TableDialog.FactLines(this, s, Calculator.Calculate(s), today) is { } next) _vm.Try(Tr.T("Фактические длины линий"), _ => next);
    });

    private void OnFactDevices(object sender, RoutedEventArgs e) => Run(() =>
    {
        var s = _vm.State;
        if (s.Devices.IsEmpty) throw new DomainException(Tr.T("В проекте нет оборудования."));
        if (TableDialog.FactDevices(this, s, DateOnly.FromDateTime(DateTime.Today)) is { } next) _vm.Try(Tr.T("Установленное оборудование"), _ => next);
    });

    // ---------- Комплект документов ----------

    private void OnReleaseSet(object sender, RoutedEventArgs e) => ReleaseSet(null);

    private void OnPrint(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Printers.List() is { Count: > 0 } printers) ReleaseSet(printers);
            else Warn(PrintDialog.NoPrinters);
        }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    }

    /// <param name="printers">null — выпуск в файлы, иначе печать на одном из принтеров.</param>
    private void ReleaseSet(IReadOnlyList<string>? printers) => Run(() =>
    {
        var s = _vm.State;
        var rev = _vm.Revision;
        var estimate = _vm.Estimate;
        var variant = rev?.Source ?? _vm.Variant;
        var p = rev?.Proposal ?? s.Proposal ?? Proposal.Empty;
        string print = VisitFile.Fingerprint(s);
        // Чертежи строятся по текущему проекту, поэтому окончательный комплект возможен, только пока он совпадает с утверждённой редакцией.
        bool same = rev?.Fingerprint == print, draft = rev is not { Final: true } || !same;
        string note = rev is null ? Tr.T("Рабочая редакция: файлы получат пометку «Черновик». Для окончательного комплекта выберите утверждённую редакцию на вкладке «Смета».")
            : !same ? Tr.F($"После утверждения редакции {rev.Number} проект изменился. Чертежи не совпадут с утверждённым КП, поэтому возможен только черновик.")
            : rev.Final ? Tr.F($"Окончательный комплект по редакции {rev.Number}.") : Tr.F($"По редакции {rev.Number} разрешён только черновик:\n{Reasons(rev.Blocks)}");
        string contract = _crm?.State.Contracts.Values.Where(c => c.ProjectId == s.Id).OrderBy(c => c.Date).LastOrDefault()?.Title ?? "";
        var day = DateOnly.FromDateTime(DateTime.Today);
        string edition = rev is null ? "Рабочая редакция" : same ? $"Редакция {rev.Number}" : $"Рабочая редакция после ред. {rev.Number}";
        var report = Busy(() => _vm.Report is { } known && ReferenceEquals(known.State, s) ? known : CheckReport.Create(s));
        IReadOnlyList<SetPart> Make(SetChoice c, out IReadOnlyList<string> skipped)
        {
            var info = new SetInfo(day, edition, print, draft, Logo(p), c.Author, c.Checker, c.Approver, c.Contract, c.Format, c.Scale);
            var parts = Busy(() => (List: ProjectSet.Create(s, variant, estimate, p, c.Audience, c.Documents, info, DrawingFiles.Underlay, report, out var missed), Missed: missed));
            skipped = parts.Missed;
            return parts.List;
        }
        InternalSecrets Secrets()
        {
            var secrets = estimate is null ? new InternalSecrets(p.ServiceNotes.Length >= 10 ? [p.ServiceNotes] : []) : InternalSecrets.From(estimate, p, variant, s);
            return _crm is null ? secrets : secrets.With(_crm.State, s.Id);
        }
        // Печатаются те же PDF, что выпускаются в файлы, и с той же проверкой на внутренние сведения.
        void Print(IReadOnlyList<string> printers, SetChoice c)
        {
            var parts = Make(c, out var skipped);
            if (parts.Count == 0) throw new VisitFileException(Tr.F($"Печатать нечего. {string.Join(" ", skipped)}"));
            var pages = Busy(() => Releases.Build(parts, [ReportFormat.Pdf], [ReportFormat.Pdf], [DrawingFormat.Pdf], c.Audience != Audience.Engineer ? Secrets() : null).Zip(parts, (f, part) => PdfPages(f.Data, part.Name)).SelectMany(x => x).ToList());
            if (PrintDialog.Show(this, s.Name, printers, pages) is { } done) _vm.Status = done;
            if (skipped.Count > 0) Warn(Tr.F($"Не сформированы:\n{Reasons(skipped)}"));
        }
        if (SetDialog.Ask(this, note, contract, estimate is not null, !s.Facts.IsEmpty, c => { var parts = Make(c, out var missed); return (parts, missed); }, printers is not null) is not { } choice) return;
        if (printers is not null)
        {
            try { Print(printers, choice); }
            catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
            return;
        }
        var folder = new OpenFolderDialog { Title = Tr.T("Папка для комплекта") };
        if (folder.ShowDialog(this) != true) return;
        try
        {
            var parts = Make(choice, out var skipped);
            if (parts.Count == 0) throw new DomainException(Tr.F($"Ни один документ не сформирован. {string.Join(" ", Tr.Text(skipped))}"));
            bool client = choice.Audience != Audience.Engineer;
            var files = Busy(() => Releases.Build(parts, choice.Texts, [ReportFormat.Xlsx, .. choice.Texts.Where(f => f == ReportFormat.Pdf)], choice.Drawings, client ? Secrets() : null));
            string name = Releases.SafeName($"{s.Name} — {ProjectSet.AudienceName(choice.Audience).ToLowerInvariant()}, {edition.ToLowerInvariant()}{(draft ? ", черновик" : "")}"), target = Path.Combine(folder.FolderName, name);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) target += $" {DateTime.Now:yyyy-MM-dd HHmmss}"; // прежний выпуск не смешивается с новым
            try { Directory.CreateDirectory(target); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new VisitFileException(Tr.F($"Папка не создана: {Tr.Text(x.Message)}")); }
            Busy(() => { Releases.Save(target, files); return 0; });
            string title = $"Комплект {ProjectSet.AudienceName(choice.Audience).ToLowerInvariant()}";
            _vm.Record(Tr.F($"Выпущен {Tr.Low(title)}, файлов {files.Count}"), x =>
            {
                var record = new ReleaseRecord(Guid.NewGuid(), DateTimeOffset.Now, title, client, draft, same ? rev!.Id : null, estimate?.Name ?? "без сметы", print, [.. files.Select(f => new ReleasedFile(f.Name, VisitFile.Hash(f.Data)))],
                    client ? files[0].Verdict!.Text : "внутренний комплект, не для заказчика");
                return x with { Releases = x.Releases.Add(record.Id, record) };
            });
            _vm.Status = Tr.F($"{Tr.Text(title)}{(draft ? Tr.T(" (черновик)") : "")}: {files.Count} файл(ов) в {target}.{(client ? Tr.T(" Готовые файлы проверены: внутренних сведений нет.") : Tr.T(" НЕ отправляйте заказчику: внутри закупка и прибыль."))}");
            if (skipped.Count > 0) Warn(Tr.F($"Комплект выпущен. Не сформированы:\n{Reasons(skipped)}"));
        }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    });

    private static List<PrintPage> PdfPages(byte[] data, string name)
    {
        using var pdf = new PdfDocument(data);
        return [.. Enumerable.Range(0, pdf.PageCount).Select(i => pdf.PageSize(i) is var (w, h) ? new PrintPage(data, i, pdf.PageCount == 1 ? name : Tr.F($"{name}, лист {i + 1}"), w * 25.4 / 72, h * 25.4 / 72) : null!)];
    }
}
