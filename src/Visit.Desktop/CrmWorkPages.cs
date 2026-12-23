using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>График: монтажники по строкам, дни по столбцам, занятое дважды время штрихуется.</summary>
public sealed class ScheduleView : FrameworkElement
{
    private const double Names = 170, Head = 34, Lane = 26, From = 6, To = 22;
    private readonly CrmState _s;
    private readonly DateOnly _start;
    private readonly int _days;
    private readonly TimeSpan _offset;
    private readonly List<(Assignment A, int Row, int Lane)> _items = [];
    private readonly List<(string Name, double Top, int Lanes)> _rows = [];
    private readonly IReadOnlyList<WorkOverlap> _overlaps;

    public Guid? Selected { get; init; }
    public event Action<Assignment>? Picked;
    public event Action<DateOnly>? DayPicked;

    public ScheduleView(CrmState s, IEnumerable<Assignment> works, DateOnly start, int days, TimeSpan offset)
    {
        (_s, _start, _days, _offset) = (s, start, days, offset);
        double top = Head;
        foreach (var g in works.GroupBy(a => a.WorkerId).OrderBy(g => s.Workers[g.Key].Name, StringComparer.CurrentCulture))
        {
            // Пересекающиеся работы ложатся на разные дорожки, чтобы обе были видны.
            var ends = new List<DateTimeOffset>();
            foreach (var a in g.OrderBy(a => a.Start))
            {
                int lane = ends.FindIndex(e => e <= a.Start);
                if (lane < 0) { lane = ends.Count; ends.Add(a.End); } else ends[lane] = a.End;
                _items.Add((a, _rows.Count, lane));
            }
            _rows.Add((s.Workers[g.Key].Name, top, ends.Count));
            top += ends.Count * Lane + 6;
        }
        var shown = _items.Select(i => i.A.Id).ToHashSet();
        _overlaps = [.. CrmCalendar.Overlaps(s).Where(o => shown.Contains(o.A.Id) && shown.Contains(o.B.Id))];
        Height = Math.Max(top, Head + Lane) + 4;
        Cursor = Cursors.Hand;
    }

    private double Day => Math.Max(40, (ActualWidth - Names) / _days);

    private double X(DateTimeOffset at)
    {
        var t = at.ToOffset(_offset).DateTime;
        double day = (t.Date - _start.ToDateTime(default)).TotalDays;
        return Names + Day * Math.Clamp(day + Math.Clamp((t.TimeOfDay.TotalHours - From) / (To - From), 0, 1), 0, _days);
    }

    private Rect Box(Assignment a, int row, int lane) => new(X(a.Start), _rows[row].Top + lane * Lane, Math.Max(4, X(a.End) - X(a.Start)), Lane - 3);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Glyphs.Canvas, new Pen(Glyphs.Tone("Border"), 1), new Rect(RenderSize));
        var line = new Pen(Glyphs.Tone("GridLine"), 1);
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        for (int d = 0; d < _days; d++)
        {
            double x = Names + d * Day;
            var day = _start.AddDays(d);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) dc.DrawRectangle(Glyphs.Tone("Weekend"), null, new Rect(x, 0, Day, ActualHeight));
            dc.DrawLine(line, new(x, 0), new(x, ActualHeight));
            dc.DrawText(Drawing.Text(day.ToString("ddd dd.MM", ru), 12, Glyphs.Ink, Day - 6, true), new(x + 5, 3));
            int step = Day > 500 ? 1 : 4;
            for (int h = (int)From; h < To; h += step)
            {
                double at = x + Day * (h - From) / (To - From);
                if (h > From) dc.DrawLine(line, new(at, 20), new(at, ActualHeight));
                if (Day > 90) dc.DrawText(Drawing.Text($"{h}", 9, Glyphs.Muted), new(at + 2, 19));
            }
        }
        foreach (var r in _rows)
        {
            dc.DrawText(Drawing.Text(r.Name, 12.5, Glyphs.Ink, Names - 16), new(8, r.Top + 3));
            dc.DrawLine(line, new(0, r.Top - 3), new(ActualWidth, r.Top - 3));
        }
        foreach (var (a, row, lane) in _items)
        {
            var box = Box(a, row, lane);
            dc.DrawRoundedRectangle(Glyphs.Tone(a.Done ? "EventDone" : "Event"), new Pen(Glyphs.Tone(a.Id == Selected ? "Link" : "EventEdge"), a.Id == Selected ? 2 : 1), box, 3, 3);
            if (box.Width > 30) dc.DrawText(Drawing.Text($"{_s.Sites[a.SiteId].Name}: {a.Stage}", 11, Glyphs.Ink, box.Width - 8), new(box.X + 4, box.Y + 4));
        }
        var clash = new Pen(Glyphs.Selected, 1.6);
        foreach (var o in _overlaps)
            foreach (var (a, row, lane) in _items.Where(i => i.A.Id == o.A.Id || i.A.Id == o.B.Id))
            {
                var box = Box(a, row, lane);
                var hot = new Rect(X(o.From), box.Y, Math.Max(3, X(o.To) - X(o.From)), box.Height);
                dc.PushClip(new RectangleGeometry(hot));
                for (double x = hot.X - hot.Height; x < hot.Right; x += 6) dc.DrawLine(clash, new(x, hot.Bottom), new(x + hot.Height, hot.Top));
                dc.Pop();
                dc.DrawRectangle(null, clash, hot);
            }
        if (_items.Count == 0) dc.DrawText(Drawing.Text(Tr.T("В этот период работ нет"), 12.5, Glyphs.Muted), new(Names + 12, Head + 2));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        foreach (var (a, row, lane) in _items) if (Box(a, row, lane).Contains(p)) { Picked?.Invoke(a); e.Handled = true; return; }
        if (p.Y < Head && p.X > Names) DayPicked?.Invoke(_start.AddDays((int)Math.Min(_days - 1, (p.X - Names) / Day)));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); InvalidateVisual(); }
}

/// <summary>Календарь работ и сроков, обслуживание и гарантия.</summary>
public sealed partial class CrmWindow
{
    private DateOnly? _start;
    private int _days = 7;
    private bool _own;

    private static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private FrameworkElement CalendarPage()
    {
        var now = DateTimeOffset.Now;
        var start = _start ?? Monday(Today);
        var end = start.AddDays(_days - 1);
        var zone = Site ?? S.Sites.Values.OrderBy(x => x.Name, StringComparer.CurrentCulture).FirstOrDefault();
        decimal hours = zone?.UtcOffset ?? LocalOffset;
        var offset = TimeSpan.FromHours((double)hours);
        var (b, e) = (new DateTimeOffset(start.ToDateTime(default), offset), new DateTimeOffset(end.AddDays(1).ToDateTime(default), offset));
        var only = _own ? Site?.Id : null;
        var works = S.Assignments.Values.Where(a => a.Start < e && a.End > b && (only is null || a.SiteId == only)).ToList();
        var own = new CheckBox { Content = Tr.T("Только выбранный объект"), IsChecked = _own, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) };
        own.Click += (_, _) => Run(() => { _own = own.IsChecked == true; if (_own) _ = NeedSite; ShowPage(); });
        void Move(int by) { _start = start.AddDays(by * _days); ShowPage(); }
        var bar = Bar((Tr.T("Назад"), () => Move(-1)), (Tr.T("Сегодня"), () => { _start = _days == 1 ? Today : Monday(Today); ShowPage(); }), (Tr.T("Вперёд"), () => Move(1)), (_days == 1 ? Tr.T("Неделя") : Tr.T("День"), () => { (_start, _days) = _days == 1 ? (Monday(start), 7) : (Today >= start && Today <= end ? Today : start, 1); ShowPage(); }), (Tr.T("Монтажники…"), EditWorkers));
        bar.Children.Add(own);
        var view = new ScheduleView(S, works, start, _days, offset) { Selected = _selected.TryGetValue(Agenda_, out var id) ? id : null };
        view.Picked += a => { _selected[Agenda_] = a.Id; ShowPage(); };
        view.DayPicked += d => { (_start, _days) = _days == 1 ? (Monday(d), 7) : (d, 1); ShowPage(); };
        var clash = CrmCalendar.Overlaps(S).Where(o => o.From < e && o.To > b).ToList();
        var (man, duration) = CrmCalendar.Labor(works);
        var list = CrmCalendar.Agenda(S, start, end, now, only);
        return Page(bar, Note(Tr.F($"{D(start)} – {D(end)}. Время графика UTC{hours:+0.##;-0.##;+0}. Трудозатраты {man:0.##} чел.-ч, продолжительность {duration:0.##} ч.")), view,
            clash.Count == 0 ? new StackPanel() : new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 2), Text = string.Join("\n", clash.Take(5).Select(o => Tr.F($"Пересечение: {S.Workers[o.A.WorkerId].Name}, {o.From.ToOffset(offset):dd.MM HH:mm}–{o.To.ToOffset(offset):HH:mm}: «{S.Sites[o.A.SiteId].Name}» и «{S.Sites[o.B.SiteId].Name}»"))) + (clash.Count > 5 ? Tr.F($"\n…и ещё {clash.Count - 5}") : "") },
            Section(Agenda_, [(Tr.T("День"), 95), (Tr.T("Время"), 100), (Tr.T("Вид"), 110), (Tr.T("Объект"), 200), (Tr.T("Что происходит"), 0), ("", 90)], list, a => a.Id,
                a => [a.Day.ToString("ddd dd.MM", CultureInfo.GetCultureInfo("ru-RU")), a.Time, a.Kind switch { AgendaKind.Work => Tr.T("Работа"), AgendaKind.Payment => Tr.T("Оплата"), AgendaKind.Reminder => Tr.T("Напоминание"), AgendaKind.Service => Tr.T("Обслуживание"), _ => Tr.T("Гарантия") }, a.SiteId is { } at ? $"{S.Sites[at].Name}, {S.Clients[S.Sites[at].ClientId].Name}" : "", a.Text, a.Late ? Tr.T("срок прошёл") : ""], 270,
            [
                (Tr.T("Изменить…"), a => EditAgenda(a!), true), (Tr.T("Работа…"), _ => EditWork(null), false), (Tr.T("Напоминание…"), _ => EditReminder(null), false),
                (Tr.T("Выполнено"), a => Done(a!), true), (Tr.T("Удалить"), a => RemoveAgenda(a!), true),
            ]));
    }

    private static readonly string Agenda_ = Tr.T("Работы, сроки и напоминания");

    private void EditAgenda(AgendaItem a)
    {
        switch (a.Kind)
        {
            case AgendaKind.Work: EditWork(S.Assignments[a.Id]); break;
            case AgendaKind.Reminder: EditReminder(S.Reminders[a.Id]); break;
            case AgendaKind.Service: EditPlan(S.Plans[a.Id]); break;
            case AgendaKind.Warranty: EditUnit(S.Units[a.Id]); break;
            default: _contract = S.Contracts.Values.First(c => c.Stages.Any(q => q.Id == a.Id)).Id; Select(a.SiteId!.Value); _tabs.SelectedIndex = 1; Refresh(); break;
        }
    }

    private void Done(AgendaItem a)
    {
        if (a.Kind == AgendaKind.Reminder) Apply("Напоминание выполнено", s => CrmEditor.Put(s, s.Reminders[a.Id] with { DoneAt = DateTimeOffset.Now }));
        else if (a.Kind == AgendaKind.Work) Apply("Работа отмечена", s => CrmEditor.Put(s, s.Assignments[a.Id] with { Done = !s.Assignments[a.Id].Done }));
        else if (a.Kind == AgendaKind.Service) EditVisit(S.Plans[a.Id], null);
        else throw new DomainException(Tr.T("Отметка ставится у работ, напоминаний и обслуживания. Оплата закрывается платежом."));
    }

    private void RemoveAgenda(AgendaItem a)
    {
        if (a.Kind is not (AgendaKind.Work or AgendaKind.Reminder)) throw new DomainException(Tr.T("Удалить отсюда можно работу или напоминание."));
        if (Sure(Tr.F($"Удалить «{a.Text}»?"))) Apply("Запись календаря удалена", s => s with { Assignments = s.Assignments.Remove(a.Id), Reminders = s.Reminders.Remove(a.Id) });
    }

    private void EditWorkers()
    {
        string works = Tr.T("работает"), gone = Tr.T("не работает");
        if (TableDialog.Ask(this, Tr.T("Монтажники"), Tr.T("Работающих можно назначать на работы."), [new(Tr.T("Имя"), 240), new(Tr.T("Телефон"), 160), new(Tr.T("Состояние"), 130, [works, gone])],
            S.Workers.Values.OrderBy(w => w.Name, StringComparer.CurrentCulture).Select(w => new EditRow(w.Id, [w.Name, w.Phone, w.Active ? works : gone])), ["", "", works], rows =>
            {
                Commit("Монтажники", s =>
                {
                    foreach (var w in s.Workers.Keys.Except(rows.Select(r => r.Id).OfType<Guid>()).ToList()) s = CrmEditor.RemoveWorker(s, w);
                    foreach (var r in rows) s = CrmEditor.Put(s, new Worker(r.Id ?? Guid.NewGuid(), r.Cells[0], r.Cells[1].Trim(), r.Cells[2] == works));
                    return s;
                });
                return rows;
            }) is not null) { Say(Tr.T("Монтажники записаны.")); Refresh(); }
    }

    private void EditWork(Assignment? a)
    {
        var x = a is null ? NeedSite : S.Sites[a.SiteId];
        var people = S.Workers.Values.Where(w => w.Active || w.Id == a?.WorkerId).OrderBy(w => w.Name, StringComparer.CurrentCulture).ToList();
        if (people.Count == 0) throw new DomainException(Tr.T("Сначала добавьте монтажников кнопкой «Монтажники…»."));
        var (names, find) = Choice(people, w => w.Name);
        var day = _days == 1 && _start is { } d ? d : Today;
        string yes = Tr.T("да"), no = Tr.T("нет");
        var who = a is null ? null : S.Workers[a.WorkerId].Name;
        WorkOverlap? clash = null;
        Form(a is null ? "Новая работа" : "Работа", Tr.F($"{S.SiteTitle(x.Id)}. Время местное, UTC{x.UtcOffset:+0.##;-0.##;+0}. Для бригады добавьте работу каждому монтажнику."),
            [new(Tr.T("Работа или этап"), a?.Stage ?? ""), new(Tr.T("Монтажник"), who ?? names[0], names), new(Tr.T("Начало"), $"{(a is null ? day.ToDateTime(new(9, 0)) : x.Local(a.Start)):dd.MM.yyyy HH:mm}"), new(Tr.T("Окончание"), $"{(a is null ? day.ToDateTime(new(18, 0)) : x.Local(a.End)):dd.MM.yyyy HH:mm}"),
             new(Tr.T("Ответственный"), a?.Responsible ?? ""), new(Tr.T("Выполнена"), a?.Done == true ? yes : no, [no, yes]), new(Tr.T("Заметка"), a?.Note ?? "", null, 2)],
            v => s =>
            {
                var n = new Assignment(a?.Id ?? Guid.NewGuid(), x.Id, v[0], find(v[1])!.Id, x.At(Moment(v[2], Tr.T("Начало"))), x.At(Moment(v[3], Tr.T("Окончание"))), v[4], v[5] == yes, v[6]);
                s = CrmEditor.Put(s, n);
                clash = CrmCalendar.Overlaps(s).FirstOrDefault(o => o.A.Id == n.Id || o.B.Id == n.Id);
                _selected[Agenda_] = n.Id;
                return s;
            });
        // Пересечение не запрещается: решение за инженером, но оно видно сразу.
        if (clash is { } c) Say(Tr.F($"Записано. Внимание: у исполнителя «{S.Workers[c.A.WorkerId].Name}» две работы одновременно, {x.Local(c.From):dd.MM HH:mm}–{x.Local(c.To):HH:mm}."));
    }

    private void EditReminder(Reminder? r)
    {
        var x = r is null ? Site : r.SiteId is { } id ? S.Sites[id] : null;
        var local = r is null ? (x?.Local(DateTimeOffset.Now) ?? DateTime.Now).Date.AddDays(1).AddHours(9) : x?.Local(r.At) ?? r.At.LocalDateTime;
        Form("Напоминание", x is null ? Tr.T("Без объекта, время этого компьютера.") : Tr.F($"{S.SiteTitle(x.Id)}, местное время."), [new(Tr.T("Когда"), $"{local:dd.MM.yyyy HH:mm}"), new(Tr.T("О чём"), r?.Text ?? "", null, 3)],
            v => s => { var at = Moment(v[0], Tr.T("Когда")); return CrmEditor.Put(s, new Reminder(r?.Id ?? Guid.NewGuid(), x?.Id, x?.At(at) ?? new DateTimeOffset(at), v[1])); });
    }

    // ---------- Обслуживание ----------

    private FrameworkElement ServicePage()
    {
        if (Site is not { } x) return Page(Note(Tr.T("Выберите объект в списке слева.")));
        var today = Today;
        return Page(
            Section(Tr.T("Установленное оборудование"), [(Tr.T("Обозначение"), 170), (Tr.T("Модель"), 0), (Tr.T("Серийный номер"), 150), (Tr.T("Установлено"), 95), (Tr.T("Гарантия с"), 95), (Tr.T("Гарантия по"), 95), ("", 90)], S.Units.Values.Where(u => u.SiteId == x.Id).OrderBy(u => u.Name, StringComparer.CurrentCulture), u => u.Id,
                u => [u.Name, u.Model, u.Serial, D(u.Installed), D(u.WarrantyFrom), D(u.WarrantyTo), u.WarrantyTo is { } end ? end < today ? Tr.T("истекла") : u.WarrantyFrom > today ? Tr.T("не началась") : Tr.T("действует") : ""], 230,
            [
                (Tr.T("Изменить…"), u => EditUnit(u), true), (Tr.T("Добавить…"), _ => EditUnit(null), false), (Tr.T("Из открытого проекта…"), _ => TakeUnits(x), false), (Tr.T("Удалить"), u => Apply("Оборудование удалено из карточки", s => s with { Units = s.Units.Remove(u!.Id) }), true),
            ]),
            Section(Tr.T("План обслуживания"), [(Tr.T("Что делать"), 0), (Tr.T("Первый срок"), 110), (Tr.T("Раз в, месяцев"), 110), (Tr.T("Следующий срок"), 120), (Tr.T("Состояние"), 110)], S.Plans.Values.Where(p => p.SiteId == x.Id).OrderBy(p => p.Name, StringComparer.CurrentCulture), p => p.Id,
                p => { var next = CrmCalendar.Next(S, p); return [p.Name, D(p.First), $"{p.EveryMonths}", p.Active ? D(next) : "", !p.Active ? Tr.T("остановлен") : next < today ? Tr.T("срок прошёл") : Tr.T("действует")]; }, 125,
            [
                (Tr.T("Изменить…"), p => EditPlan(p), true), (Tr.T("Добавить…"), _ => EditPlan(null), false), (Tr.T("Записать выезд…"), p => EditVisit(p, null), true),
                (Tr.T("Удалить"), p => { if (S.Visits.Values.Any(v => v.PlanId == p!.Id)) throw new DomainException(Tr.T("По плану есть выезды. Остановите его через «Изменить…».")); Apply("План удалён", s => s with { Plans = s.Plans.Remove(p!.Id) }); }, true),
            ]),
            Section(Tr.T("Выезды"), [(Tr.T("Дата"), 90), (Tr.T("Причина"), 230), (Tr.T("Монтажник"), 170), (Tr.T("Результат"), 0), (Tr.T("По плану"), 170)], S.Visits.Values.Where(v => v.SiteId == x.Id).OrderByDescending(v => v.Date), v => v.Id,
                v => [D(v.Date), v.Reason, v.WorkerId is { } w ? S.Workers[w].Name : "", v.Result, v.PlanId is { } p ? S.Plans[p].Name : ""], 190,
            [
                (Tr.T("Изменить…"), v => EditVisit(v!.PlanId is { } p ? S.Plans[p] : null, v), true), (Tr.T("Внеплановый выезд…"), _ => EditVisit(null, null), false), (Tr.T("Удалить"), v => { if (Sure(Tr.F($"Удалить выезд от {D(v!.Date)}?"))) Apply("Выезд удалён", s => s with { Visits = s.Visits.Remove(v.Id) }); }, true),
            ]));
    }

    private static int Months(string text, string what) => int.TryParse(text, out int n) ? n : throw new DomainException(Tr.F($"{what}: введите целое число месяцев."));

    private void EditUnit(InstalledUnit? u)
    {
        var x = u is null ? NeedSite : S.Sites[u.SiteId];
        Form("Установленное оборудование", "", [new(Tr.T("Обозначение"), u?.Name ?? ""), new(Tr.T("Модель"), u?.Model ?? ""), new(Tr.T("Серийный номер"), u?.Serial ?? ""), new(Tr.T("Дата установки"), D(u?.Installed)), new(Tr.T("Гарантия с"), D(u?.WarrantyFrom)), new(Tr.T("Гарантия, месяцев"), $"{u?.WarrantyMonths ?? 0}")],
            a => s => CrmEditor.Put(s, new InstalledUnit(u?.Id ?? Guid.NewGuid(), x.Id, a[0], a[1], a[2], OptionalDate(a[3], Tr.T("Дата установки")), OptionalDate(a[4], Tr.T("Гарантия с")), Months(a[5], Tr.T("Гарантия")), u?.DeviceId)));
    }

    private void TakeUnits(Site x)
    {
        int count = 0;
        Form("Оборудование из проекта", Tr.T("Переносятся устройства открытого проекта, установка которых подтверждена. Уже перенесённые обновятся без повторов."), [new(Tr.T("Гарантия с"), ""), new(Tr.T("Гарантия, месяцев"), "0")],
            a => s => { (s, count) = CrmEditor.TakeUnits(s, x.Id, _vm.State, OptionalDate(a[0], Tr.T("Гарантия с")), Months(a[1], Tr.T("Гарантия"))); return s; });
        if (count > 0) Say(Tr.F($"Перенесено устройств: {count}."));
    }

    private void EditPlan(ServicePlan? p)
    {
        var x = p is null ? NeedSite : S.Sites[p.SiteId];
        string on = Tr.T("действует"), off = Tr.T("остановлен");
        Form("План обслуживания", Tr.T("Следующий срок считается от последнего выезда по этому плану."), [new(Tr.T("Что делать"), p?.Name ?? ""), new(Tr.T("Первый срок"), D(p?.First)), new(Tr.T("Раз в сколько месяцев"), $"{p?.EveryMonths ?? 6}"), new(Tr.T("Состояние"), p?.Active == false ? off : on, [on, off])],
            a => s => CrmEditor.Put(s, new ServicePlan(p?.Id ?? Guid.NewGuid(), x.Id, a[0], Date(a[1], Tr.T("Первый срок")), Months(a[2], Tr.T("Период")), a[3] == on)));
    }

    private void EditVisit(ServicePlan? plan, ServiceVisit? v)
    {
        var x = v is not null ? S.Sites[v.SiteId] : plan is not null ? S.Sites[plan.SiteId] : NeedSite;
        var (names, find) = Choice([.. S.Workers.Values.OrderBy(w => w.Name, StringComparer.CurrentCulture)], w => w.Name, Tr.T("не указан"));
        Form("Выезд", plan is null ? S.SiteTitle(x.Id) : Tr.F($"{S.SiteTitle(x.Id)}, по плану «{plan.Name}»."), [new(Tr.T("Дата"), D(v?.Date ?? x.Today(DateTimeOffset.Now))), new(Tr.T("Причина"), v?.Reason ?? plan?.Name ?? ""), new(Tr.T("Монтажник"), v?.WorkerId is { } w ? S.Workers[w].Name : Tr.T("не указан"), names), new(Tr.T("Результат"), v?.Result ?? "", null, 4)],
            a => s => CrmEditor.Put(s, new ServiceVisit(v?.Id ?? Guid.NewGuid(), x.Id, plan?.Id, find(a[2])?.Id, Date(a[0], Tr.T("Дата")), a[1], a[3])));
    }
}
