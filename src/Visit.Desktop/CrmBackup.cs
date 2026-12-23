using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Резервные копии базы клиентов и её журнал.</summary>
public sealed partial class CrmWindow
{
    internal static readonly string BackupFilter = Tr.T("Резервная копия базы клиентов (*.visitcrm)|*.visitcrm");

    private void BackupTo()
    {
        var d = new SaveFileDialog { Filter = BackupFilter, DefaultExt = ".visitcrm", FileName = $"База клиентов {DateTime.Now:yyyy-MM-dd HHmm}.visitcrm" };
        if (d.ShowDialog(this) != true) return;
        var m = _store.Backup(d.FileName);
        Say(Tr.F($"Копия сохранена: {d.FileName}. Записей {m.Counts.Values.Sum()}, файлов {m.Files.Count}.{(m.Missing.Count > 0 ? Tr.F($" Не вошли отсутствующие файлы: {string.Join(", ", m.Missing.Take(3))}.") : "")}"));
    }

    private static readonly Dictionary<string, string> Kinds = new()
    {
        [nameof(Core.Client)] = Tr.T("Клиенты"), [nameof(Contact)] = Tr.T("Контакты"), [nameof(Talk)] = Tr.T("Обращения"), [nameof(Core.Site)] = Tr.T("Объекты"), [nameof(SiteFile)] = Tr.T("Фото и документы"), [nameof(ProjectLink)] = Tr.T("Связанные проекты"), [nameof(Core.Contract)] = Tr.T("Договоры"),
        [nameof(Movement)] = Tr.T("Платежи и возвраты"), [nameof(Acceptance)] = Tr.T("Сдачи"), [nameof(CostEntry)] = Tr.T("Затраты"), [nameof(Worker)] = Tr.T("Монтажники"), [nameof(Assignment)] = Tr.T("Работы в календаре"), [nameof(Reminder)] = Tr.T("Напоминания"),
        [nameof(InstalledUnit)] = Tr.T("Установленное оборудование"), [nameof(ServicePlan)] = Tr.T("Планы обслуживания"), [nameof(ServiceVisit)] = Tr.T("Выезды"),
    };

    /// <summary>Копия сначала разворачивается и проверяется в отдельной папке. Рабочая база заменяется только после согласия.</summary>
    private void RestoreFrom()
    {
        var d = new OpenFileDialog { Filter = BackupFilter, Title = Tr.T("Резервная копия"), InitialDirectory = Directory.Exists(_store.BackupsPath) ? _store.BackupsPath : "" };
        if (d.ShowDialog(this) != true) return;
        string target = $"{_store.Directory} проверка копии {DateTime.Now:yyyy-MM-dd HHmmss}";
        var restored = CrmStore.Restore(d.FileName, target);
        bool replaced = false;
        try
        {
            var made = CrmStore.ReadManifest(d.FileName);
            var (now, was) = (CrmStore.Counts(S), CrmStore.Counts(restored.State));
            var (sumNow, sumWas) = (CrmStore.Totals(S), CrmStore.Totals(restored.State));
            var rows = Kinds.Where(k => now.ContainsKey(k.Key) || was.ContainsKey(k.Key)).Select(k => new[] { k.Value, $"{now.GetValueOrDefault(k.Key)}", $"{was.GetValueOrDefault(k.Key)}" })
                .Concat(sumWas.Select(t => new[] { $"{t.Key}, ₸", M(sumNow.GetValueOrDefault(t.Key)), M(t.Value) })).ToList();
            string missing = made.Missing.Count > 0 ? Tr.F($"\nВ копию не вошли файлы, которых не было уже тогда: {string.Join(", ", made.Missing.Take(3))}.") : "";
            if (PickDialog.Ask(this, Tr.T("Проверка резервной копии"), Tr.F($"Копия от {made.CreatedAt.LocalDateTime:dd.MM.yyyy HH:mm} развёрнута отдельно: контрольные суммы, число записей, связи и итоги совпали.{missing}\n\n«Заменить базу» поставит её вместо рабочей. Прежняя база останется рядом в отдельной папке."),
                [(Tr.T("Записи"), 240), (Tr.T("Сейчас"), 150), (Tr.T("В копии"), 150)], rows, r => r, Tr.T("Заменить базу")) is null) { Say(Tr.T("Копия исправна. Рабочая база не изменялась.")); return; }
            string kept = CrmStore.Replace(_store.Directory, target);
            replaced = true;
            _store.Open();
            Refresh();
            Say(Tr.F($"База восстановлена из копии от {made.CreatedAt.LocalDateTime:dd.MM.yyyy HH:mm}. Прежняя сохранена: {kept}"));
        }
        finally
        {
            if (!replaced) try { Directory.Delete(target, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private void ShowJournal() => PickDialog.Ask(this, Tr.T("Журнал изменений базы"), Tr.T("Последние двести записей."), [(Tr.T("Когда"), 130), (Tr.T("Действие"), 380), (Tr.T("Записей"), 70)], _store.Journal(200), r => [$"{r.At.LocalDateTime:dd.MM.yyyy HH:mm}", Tr.Text(r.Title), $"{r.Changes}"], Tr.T("Закрыть"));
}

/// <summary>Наступившие напоминания, в том числе пропущенные, пока программа была закрыта. Работе с планом не мешает.</summary>
public sealed class ReminderWindow : Window
{
    private readonly CrmStore _store;
    private readonly StackPanel _list = new();

    public ReminderWindow(Window owner, CrmStore store, Action<Guid> open)
    {
        _store = store;
        (Title, Owner, Width, SizeToContent, ShowActivated, ShowInTaskbar, FontFamily, FontSize, ResizeMode) = (Tr.T("Напоминания"), owner, 460, SizeToContent.Height, false, false, new("Segoe UI"), 13, ResizeMode.NoResize);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new ScrollViewer { Content = _list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _open = open;
    }

    private readonly Action<Guid> _open;

    public void Fill(DateTimeOffset now)
    {
        _list.Children.Clear();
        var s = _store.State;
        foreach (var r in CrmCalendar.Missed(s, now))
        {
            var local = r.SiteId is { } id ? s.Sites[id].Local(r.At) : r.At.LocalDateTime;
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 0) };
            void Add(string text, Action act)
            {
                var b = new Button { Content = text };
                b.Click += (_, _) =>
                {
                    try { act(); Fill(DateTimeOffset.Now); }
                    catch (Exception e) when (e is VisitFileException or DomainException) { Message.Tell(this, App.ProductName, Tr.Text(e.Message), true); }
                };
                bar.Children.Add(b);
            }
            Add(Tr.T("Выполнено"), () => _store.Apply("Напоминание выполнено", x => CrmEditor.Put(x, r with { DoneAt = DateTimeOffset.Now })));
            Add(Tr.T("Через сутки"), () => _store.Apply("Напоминание отложено", x => CrmEditor.Put(x, r with { At = DateTimeOffset.Now.AddDays(1) })));
            if (r.SiteId is { } at) Add(Tr.T("К объекту"), () => _open(at));
            _list.Children.Add(new Border
            {
                BorderBrush = Theme.Get("Border"), BorderThickness = new(0, 0, 0, 1), Padding = new(14, 10, 14, 10),
                Child = new StackPanel { Children = { new TextBlock { Text = $"{local.ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture)}{(r.SiteId is { } x ? $", {s.SiteTitle(x)}" : "")}", Foreground = Glyphs.Muted, TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = r.Text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, bar } },
            });
        }
        if (_list.Children.Count == 0) Close();
    }
}
