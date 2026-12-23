using System.Windows;
using System.Windows.Controls;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Договор, платежи, сдача, затраты и отчёты.</summary>
public sealed partial class CrmWindow
{
    private Guid? _contract;
    private static readonly string Every = Tr.T("весь договор");

    private Contract? Contract
    {
        get
        {
            var all = Site is { } x ? S.ContractsOf(x.Id).ToList() : [];
            return all.FirstOrDefault(c => c.Id == _contract) ?? all.LastOrDefault();
        }
    }
    private Contract NeedContract => Contract ?? throw new DomainException(Tr.T("Сначала создайте договор."));
    private DateOnly Today => (Site ?? S.Sites.Values.FirstOrDefault())?.Today(DateTimeOffset.Now) ?? DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Выбор договора объекта; null — договоров нет.</summary>
    private FrameworkElement Contracts(params (string, Action)[] actions)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 2, 0, 8) };
        var all = S.ContractsOf(NeedSite.Id).ToList();
        if (all.Count > 0)
        {
            var box = new ComboBox { ItemsSource = all.Select(c => $"{Tr.Text(c.Title)}, {Money.Show(c.Total)}").ToList(), SelectedIndex = all.IndexOf(Contract!), MinWidth = 330, Margin = new(0, 0, 8, 0) };
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex < 0) return; _contract = all[box.SelectedIndex].Id; ShowPage(); };
            bar.Children.Add(box);
        }
        bar.Children.Add(Bar(actions));
        return bar;
    }

    private FrameworkElement ContractPage()
    {
        if (Site is not { } x) return Page(Note(Tr.T("Выберите объект в списке слева.")));
        var top = Contracts((Tr.T("По утверждённому КП…"), FromOffer), (Tr.T("Без КП…"), ManualContract), (Tr.T("Изменить…"), EditContract), (Tr.T("Этапы…"), EditStages), (Tr.T("Удалить"), () => { var c = NeedContract; if (Sure(Tr.F($"Удалить «{Tr.Text(c.Title)}»?"))) Apply("Договор удалён", s => CrmEditor.RemoveContract(s, c.Id)); }));
        if (Contract is not { } c) return Page(top, Note(Tr.T("Договоров нет. Договор создаётся по утверждённой редакции КП связанного проекта: сумма копируется и от дальнейших правок проекта не зависит.")));
        var b = CrmFinance.Balance(S, c, Today);
        var facts = new List<string> { c.Offer is { } o ? Tr.F($"Основание: {Tr.Text(o.Title)}. Налог: {c.TaxText}.") : Tr.F($"Договор без связи с КП. Налог: {c.TaxText}.") };
        if (c.Offer is { } was && S.Projects.GetValueOrDefault(c.ProjectId ?? default)?.Offers.LastOrDefault() is { } last && last.Id != was.Id) facts.Add(Tr.F($"В проекте есть более новая редакция {last.Number} на {Money.Show(last.Total)}. Договор остаётся на прежней сумме."));
        if (c.Total != c.Offer?.Total && c.Offer is not null) facts.Add(Tr.F($"Сумма изменена вручную, в КП было {Money.Show(c.Offer.Total)}."));
        if (c.Note.Length > 0) facts.Add(Tr.F($"Заметка: {c.Note}"));
        return Page(top, Note(string.Join(" ", facts)),
            Note(Tr.F($"На {D(b.AsOf)}: поступило {Money.Show(b.Paid)} − возвращено {Money.Show(b.Refunded)} = {Money.Show(b.Net)}. Остаток {Money.Show(b.Remainder)}, просрочено {Money.Show(b.Overdue)}, переплата {Money.Show(b.Overpayment)}."), true),
            b.Undistributed > 0 ? Note(Tr.F($"На одних этапах излишек, на других долг. Распределите {Money.Show(b.Undistributed)}: измените этап у платежа.")) : new StackPanel(),
            Section(Tr.T("Этапы оплаты"), [(Tr.T("Этап"), 0), (Tr.T("Сумма, ₸"), 103), (Tr.T("Оплатить до"), 105), (Tr.T("Поступило, ₸"), 103), (Tr.T("Возвращено, ₸"), 103), (Tr.T("Остаток, ₸"), 103), (Tr.T("Просрочено, ₸"), 103), (Tr.T("Излишек, ₸"), 85)], b.Stages, q => q.Stage.Id,
                q => [q.Stage.Name, M(q.Stage.Amount), q.Stage.Due is null ? Tr.T("не задан") : D(q.Stage.Due), M(q.Paid), M(q.Refunded), M(q.Remainder), M(q.Overdue), M(q.Excess)], 125, [(Tr.T("Платёж по этапу…"), q => EditMovement(c, null, MovementKind.Payment, q!.Stage.Id), true)]),
            Section(Tr.T("Поступления и возвраты"), [(Tr.T("Дата"), 90), (Tr.T("Вид"), 80), (Tr.T("Сумма, ₸"), 120), (Tr.T("Этапы"), 0), (Tr.T("Документ"), 170), (Tr.T("Заметка"), 170)], S.Movements.Values.Where(m => m.ContractId == c.Id).OrderBy(m => m.Date).ThenBy(m => m.Kind), m => m.Id,
                m => [D(m.Date), m.Kind == MovementKind.Payment ? Tr.T("Оплата") : Tr.T("Возврат"), M(m.Signed), string.Join("; ", m.Parts.Select(p => $"{c.Stages.First(q => q.Id == p.StageId).Name}{(m.Parts.Length > 1 ? $" {M(p.Amount)}" : "")}")), m.Document, m.Note], 200,
            [
                (Tr.T("Изменить…"), m => EditMovement(c, m, m!.Kind, null), true), (Tr.T("Оплата…"), _ => EditMovement(c, null, MovementKind.Payment, null), false), (Tr.T("Возврат…"), _ => EditMovement(c, null, MovementKind.Refund, null), false),
                (Tr.T("Удалить"), m => { if (Sure(Tr.F($"Удалить запись на {Money.Show(m!.Amount)} от {D(m.Date)}?"))) Apply("Платёж удалён", s => CrmEditor.RemoveMovement(s, m.Id)); }, true),
            ]));
    }

    private void FromOffer()
    {
        var x = NeedSite;
        // Открытый связанный проект обновляется сам: редакция могла появиться только что.
        if (S.Projects.TryGetValue(_vm.State.Id, out var open) && open.SiteId == x.Id) _store.Apply("Обновлены редакции проекта", s => CrmEditor.LinkProject(s, x.Id, _vm.State, open.Path, DateTimeOffset.Now));
        var offers = S.Projects.Values.Where(p => p.SiteId == x.Id).SelectMany(p => p.Offers.Select(o => (Project: p, Offer: o))).OrderByDescending(p => p.Offer.ApprovedAt).ToList();
        if (offers.Count == 0) throw new DomainException(Tr.T("Утверждённых редакций КП нет. Свяжите проект с объектом и утвердите в нём вариант сметы."));
        var (names, find) = Choice([.. offers.Select(o => Tuple.Create(o.Project, o.Offer))], o => $"{o.Item1.Name}: {Tr.Text(o.Item2.Title)}");
        var id = Guid.Empty;
        Form("Договор по утверждённому КП", Tr.T("Сумма, график 70/30 или другой и плановые затраты копируются из редакции. Сроки этапов задаются кнопкой «Этапы…»."), [new(Tr.T("Редакция КП"), names[0], names), new(Tr.T("Номер договора"), ""), new(Tr.T("Дата договора"), D(Today))],
            a => s => { var o = find(a[0])!; (s, id) = CrmEditor.CreateContract(s, o.Item1.Id, o.Item2.Id, a[1], Date(a[2], Tr.T("Дата договора"))); _contract = id; return s; }, 640);
    }

    private static readonly string Prepaid = Tr.T("70 % аванс, 30 % после сдачи"), Single = Tr.T("один платёж");

    private void ManualContract()
    {
        var x = NeedSite;
        Form("Договор без КП", Tr.T("Для работ, у которых нет проекта в программе."), [new(Tr.T("Номер договора"), ""), new(Tr.T("Дата договора"), D(Today)), new(Tr.T("Сумма с налогом, ₸"), ""), new(Tr.T("Сумма без налога, ₸"), ""), new(Tr.T("Налог"), "без НДС"), new(Tr.T("График"), Prepaid, [Prepaid, Single])],
            a => s =>
            {
                decimal total = Sum(a[2], Tr.T("Сумма с налогом"));
                var c = new Contract(Guid.NewGuid(), x.Id, a[0], Date(a[1], Tr.T("Дата договора")), total, a[3].Length == 0 ? throw new DomainException(Tr.T("Введите сумму без налога. Если налога нет, она равна сумме договора.")) : Sum(a[3], Tr.T("Сумма без налога")), a[4],
                    CrmEditor.Split(total, a[5] == Prepaid ? [new("Аванс", 70), new("После сдачи", 30)] : []));
                s = CrmEditor.PutContract(s, c);
                _contract = c.Id;
                return s;
            });
    }

    private void EditContract()
    {
        var c = NeedContract;
        var kinds = Enum.GetValues<CostKind>();
        var (names, find) = Choice([.. c.Stages], q => q.Name);
        decimal Plan(CostKind k) => c.Plan.Where(p => p.Kind == k).Sum(p => p.Amount);
        Form("Договор", Tr.T("Утверждённая сумма от проекта не зависит. Изменяйте её только по дополнительному соглашению: разница относится на выбранный этап."),
            [new(Tr.T("Номер"), c.Number), new(Tr.T("Дата"), D(c.Date)), new(Tr.T("Сумма с налогом, ₸"), TableDialog.M(c.Total)), new(Tr.T("Сумма без налога, ₸"), TableDialog.M(c.Net)), new(Tr.T("Разницу отнести на этап"), names[^1], names), new(Tr.T("Налог"), c.TaxText),
             .. kinds.Select(k => new Field(Tr.F($"План: {Tr.Low(CostEntry.KindName(k))}, ₸"), TableDialog.M(Plan(k)))), new(Tr.T("Заметка"), c.Note, null, 3)],
            a => s =>
            {
                decimal total = Sum(a[2], Tr.T("Сумма с налогом"));
                var stage = find(a[4])!;
                return CrmEditor.PutContract(s, c with
                {
                    Number = a[0], Date = Date(a[1], Tr.T("Дата")), Total = total, Net = Sum(a[3], Tr.T("Сумма без налога")), TaxText = a[5], Stages = [.. c.Stages.Select(q => q.Id == stage.Id ? q with { Amount = q.Amount + total - c.Total } : q)],
                    Plan = [.. kinds.Select((k, i) => new PlanCost(k, TableDialog.Dec(a[6 + i], Tr.F($"План: {Tr.Text(CostEntry.KindName(k))}")) ?? 0))], Note = a[^1],
                });
            }, 560);
    }

    private void EditStages()
    {
        var c = NeedContract;
        var done = TableDialog.Ask(this, Tr.T("Этапы оплаты"), Tr.F($"Сумма этапов должна равняться договору: {Money.Show(c.Total)}. В последний день оплаты этап ещё не просрочен."),
            [new("Этап", 260), new(Tr.T("Сумма, ₸"), 140), new(Tr.T("Последний день оплаты"), 170)], c.Stages.Select(q => new EditRow(q.Id, [q.Name, TableDialog.M(q.Amount), D(q.Due)])), ["Этап", "", ""], rows =>
            {
                var stages = rows.Select(r => new ContractStage(r.Id ?? Guid.NewGuid(), r.Cells[0].Trim(), Sum(r.Cells[1], $"«{r.Cells[0]}»"), OptionalDate(r.Cells[2], $"«{r.Cells[0]}»"))).ToList();
                Commit("Этапы оплаты", s => CrmEditor.PutContract(s, s.Contracts[c.Id] with { Stages = [.. stages] }));
                return rows;
            });
        if (done is not null) { Say(Tr.T("Этапы оплаты записаны.")); Refresh(); }
    }

    private void EditMovement(Contract c, Movement? m, MovementKind kind, Guid? stage)
    {
        var balance = CrmFinance.Balance(S, c, Today);
        // Этап предлагается, но сумма вписывается явно: автоматического распределения нет (Р12).
        string Part(ContractStage q) => m is not null ? TableDialog.M(m.Parts.Where(p => p.StageId == q.Id).Select(p => (decimal?)p.Amount).FirstOrDefault()) : q.Id == stage ? TableDialog.M(balance.Stages.First(b => b.Stage.Id == q.Id).Remainder) : "";
        string name = kind == MovementKind.Payment ? Tr.T("Оплата") : Tr.T("Возврат");
        Form(name, Tr.F($"{Tr.Text(c.Title)}. Впишите часть суммы напротив каждого этапа, к которому она относится. Излишек сверх этапа показывается отдельно."),
            [new(Tr.T("Дата"), D(m?.Date ?? Today)), .. c.Stages.Select(q => new Field($"{q.Name} ({Money.Show(q.Amount)}), ₸", Part(q))), new(Tr.T("Документ"), m?.Document ?? ""), new(Tr.T("Заметка"), m?.Note ?? "")],
            a => s =>
            {
                var parts = c.Stages.Select((q, i) => new StagePart(q.Id, TableDialog.Dec(a[1 + i], $"«{q.Name}»") ?? 0)).Where(p => p.Amount > 0).ToList();
                if (parts.Count == 0) throw new DomainException(Tr.T("Впишите сумму хотя бы напротив одного этапа."));
                return CrmEditor.PutMovement(s, new(m?.Id ?? Guid.NewGuid(), c.Id, kind, parts.Sum(p => p.Amount), Date(a[0], Tr.T("Дата")), a[^2], a[^1], [.. parts]));
            }, 560);
    }

    // ---------- Сдача, затраты, прибыль ----------

    private FrameworkElement ProfitPage()
    {
        if (Site is null) return Page(Note(Tr.T("Выберите объект в списке слева.")));
        if (Contract is not { } c) return Page(Note(Tr.T("Прибыль считается по договору. Создайте его на вкладке «Договор и платежи».")));
        var p = CrmFinance.Profit(S, c, Today);
        var works = S.Assignments.Values.Where(a => a.SiteId == c.SiteId).ToList();
        var (hours, duration) = CrmCalendar.Labor(works);
        return Page(Contracts(), Note(Tr.T("Все суммы без налога. Аванс доходом не считается: прибыль возникает при приёмке работ.")),
            Note(Tr.F($"Факт на {D(p.AsOf)}: принято {Money.Show(p.Accepted)} − затраты этих сдач {Money.Show(p.AcceptedCost)} = прибыль {Money.Show(p.Profit)}."), true),
            Note(p.OpenRevenue == 0 ? Tr.F($"Договор принят полностью.{(p.OpenCost > 0 ? Tr.F($" Не отнесены к сдачам затраты {Money.Show(p.OpenCost)}.") : "")}")
                : Tr.F($"Прогноз остальной части, отдельно от факта: выручка {Money.Show(p.OpenRevenue)}, {(p.ForecastCost is null ? Tr.T("затраты и прибыль не считаются, пока в договоре не заданы плановые затраты") : Tr.F($"затраты {Money.Show(p.ForecastCost)}, прибыль {Money.Show(p.Forecast)}"))}. Уже потрачено по непринятым работам {Money.Show(p.OpenCost)}.")),
            Section(Tr.T("План и факт затрат"), [(Tr.T("Вид затрат"), 0), (Tr.T("План, ₸"), 130), (Tr.T("Факт, ₸"), 130), (Tr.T("Отклонение, ₸"), 130), (Tr.T("Отнесено к сдачам, ₸"), 150)], p.Costs, _ => default, x => [Tr.Text(CostEntry.KindName(x.Kind)), M(x.Plan), M(x.Fact), M(x.Delta), M(x.Accepted)], 160, []),
            Section(Tr.T("Принятые работы"), [(Tr.T("Дата"), 90), (Tr.T("Этап"), 0), (Tr.T("Стоимость, ₸"), 130), (Tr.T("Затраты сдачи, ₸"), 130), (Tr.T("Прибыль, ₸"), 120), (Tr.T("Документ"), 150)], S.Acceptances.Values.Where(a => a.ContractId == c.Id).OrderBy(a => a.Date), a => a.Id,
                a => { decimal cost = S.Costs.Values.SelectMany(x => x.Shares).Where(q => q.AcceptanceId == a.Id).Sum(q => q.Amount); return [D(a.Date), c.Stages.FirstOrDefault(q => q.Id == a.StageId)?.Name ?? Every, M(a.Amount), M(cost), M(a.Amount - cost), a.Document]; }, 130,
            [
                (Tr.T("Изменить…"), a => EditAcceptance(c, a), true), (Tr.T("Принять…"), _ => EditAcceptance(c, null), false), (Tr.T("Отнести непринятые затраты"), a => Apply("Затраты отнесены к сдаче", s => CrmEditor.TakeOpenCosts(s, a!.Id)), true),
                (Tr.T("Удалить"), a => { if (Sure(Tr.F($"Удалить сдачу от {D(a!.Date)}? Её затраты снова станут непринятыми."))) Apply("Сдача удалена", s => CrmEditor.RemoveAcceptance(s, a.Id)); }, true),
            ]),
            Section(Tr.T("Фактические затраты"), [(Tr.T("Дата"), 90), (Tr.T("Вид"), 110), (Tr.T("Затрата"), 0), (Tr.T("Сумма, ₸"), 120), (Tr.T("Не отнесено, ₸"), 120), (Tr.T("Документ"), 150)], S.Costs.Values.Where(x => x.ContractId == c.Id).OrderBy(x => x.Date).ThenBy(x => x.Name), x => x.Id,
                x => [D(x.Date), Tr.Text(CostEntry.KindName(x.Kind)), x.Name, M(x.Amount), M(x.Open), x.Document], 190,
            [
                (Tr.T("Изменить…"), x => EditCost(c, x), true), (Tr.T("Добавить…"), _ => EditCost(c, null), false), (Tr.T("Удалить"), x => { if (Sure(Tr.F($"Удалить затрату «{x!.Name}»?"))) Apply("Затрата удалена", s => CrmEditor.RemoveCost(s, x.Id)); }, true),
            ]),
            Note(Tr.F($"Работы в календаре объекта: {works.Count}. Трудозатраты {hours:0.##} чел.-ч, продолжительность {duration:0.##} ч.")));
    }

    private void EditAcceptance(Contract c, Acceptance? a)
    {
        var (names, find) = Choice([.. c.Stages.Cast<ContractStage>()], q => q.Name, Every);
        decimal left = c.Net - S.Acceptances.Values.Where(x => x.ContractId == c.Id && x.Id != a?.Id).Sum(x => x.Amount);
        string yes = Tr.T("да"), no = Tr.T("нет");
        Form("Приёмка работ", Tr.F($"Можно принять ещё {Money.Show(left)} без налога."),
            [new(Tr.T("Дата"), D(a?.Date ?? Today)), new(Tr.T("Этап"), c.Stages.FirstOrDefault(q => q.Id == a?.StageId)?.Name ?? Every, names), new(Tr.T("Стоимость без налога, ₸"), TableDialog.M(a?.Amount ?? left)), new(Tr.T("Документ"), a?.Document ?? ""), new(Tr.T("Заметка"), a?.Note ?? ""), new(Tr.T("Отнести к ней все непринятые затраты"), a is null ? yes : no, [yes, no])],
            v => s =>
            {
                var x = new Acceptance(a?.Id ?? Guid.NewGuid(), c.Id, find(v[1])?.Id, Sum(v[2], Tr.T("Стоимость")), Date(v[0], Tr.T("Дата")), v[3], v[4]);
                s = CrmEditor.PutAcceptance(s, x);
                return v[5] == yes ? CrmEditor.TakeOpenCosts(s, x.Id) : s;
            }, 560);
    }

    private void EditCost(Contract c, CostEntry? x)
    {
        string[] kinds = [.. Enum.GetValues<CostKind>().Select(x => Tr.Text(CostEntry.KindName(x)))];
        var accepted = S.Acceptances.Values.Where(a => a.ContractId == c.Id).OrderBy(a => a.Date).ToList();
        Form("Фактическая затрата", accepted.Count == 0 ? Tr.T("Сумма без налога. К сдаче затрата относится после приёмки работ.") : Tr.T("Сумма без налога. Общую затрату разделите между сдачами; остаток относится к непринятым работам."),
            [new(Tr.T("Дата"), D(x?.Date ?? Today)), new(Tr.T("Вид"), Tr.Text(CostEntry.KindName(x?.Kind ?? CostKind.Materials)), kinds), new(Tr.T("Затрата"), x?.Name ?? ""), new(Tr.T("Сумма, ₸"), TableDialog.M(x?.Amount)), new(Tr.T("Документ"), x?.Document ?? ""),
             .. accepted.Select(a => new Field(Tr.F($"К сдаче {D(a.Date)} на {Money.Show(a.Amount)}, ₸"), TableDialog.M(x?.Shares.Where(p => p.AcceptanceId == a.Id).Select(p => (decimal?)p.Amount).FirstOrDefault())))],
            v => s => CrmEditor.PutCost(s, new(x?.Id ?? Guid.NewGuid(), c.Id, (CostKind)Array.IndexOf(kinds, v[1]), v[2], Sum(v[3], Tr.T("Сумма")), Date(v[0], Tr.T("Дата")), v[4],
                [.. accepted.Select((a, i) => new CostShare(a.Id, TableDialog.Dec(v[5 + i], Tr.F($"Сдача {D(a.Date)}")) ?? 0)).Where(p => p.Amount > 0)])), 560);
    }

    // ---------- Отчёты ----------

    private int _cut, _whose;
    private DateOnly? _from, _to;

    private FrameworkElement ReportPage()
    {
        var root = new DockPanel { Margin = new(12, 8, 12, 8) };
        var cut = new ComboBox { ItemsSource = new[] { Tr.T("По объектам"), Tr.T("По клиентам"), Tr.T("По месяцам"), Tr.T("По годам") }, SelectedIndex = _cut, MinWidth = 130, Margin = new(0, 0, 8, 0) };
        var whose = new ComboBox { ItemsSource = new[] { Tr.T("Все клиенты"), Tr.T("Выбранный клиент"), Tr.T("Выбранный объект") }, SelectedIndex = _whose, MinWidth = 160, Margin = new(0, 0, 8, 0) };
        var from = new TextBox { Text = D(_from), Width = 90 };
        var to = new TextBox { Text = D(_to), Width = 90, Margin = new(0, 0, 8, 0) };
        void Set() => Run(() => { (_cut, _whose, _from, _to) = (cut.SelectedIndex, whose.SelectedIndex, OptionalDate(from.Text, Tr.T("Начало")), OptionalDate(to.Text, Tr.T("Конец"))); ShowPage(); });
        cut.SelectionChanged += (_, _) => Set();
        whose.SelectionChanged += (_, _) => Set();
        TextBlock T(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 6), Children = { cut, whose, T(Tr.T("Период с")), from, T(Tr.T(" по")), to, Bar((Tr.T("Показать"), Set), (Tr.T("Этот месяц"), () => { _from = new(Today.Year, Today.Month, 1); _to = _from.Value.AddMonths(1).AddDays(-1); ShowPage(); }), (Tr.T("Этот год"), () => { (_from, _to) = (new(Today.Year, 1, 1), new(Today.Year, 12, 31)); ShowPage(); }), (Tr.T("Всё время"), () => { (_from, _to) = (null, null); ShowPage(); })) } };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        if (_whose > 0 && Client is null || _whose == 2 && Site is null) { root.Children.Add(Note(Tr.T("Выберите клиента или объект в списке слева."))); return root; }
        DateOnly start = _from ?? new(2000, 1, 1), end = _to ?? new(2099, 12, 31), at = end > Today && start <= Today ? Today : end;
        var sites = S.Sites.Values.Where(x => _whose switch { 0 => true, 1 => x.ClientId == Client!.Id, _ => x.Id == Site!.Id }).ToList();
        var contracts = sites.SelectMany(x => S.ContractsOf(x.Id)).ToList();
        var total = CrmFinance.Row(S, Tr.T("Итого"), contracts, start, end, at);
        IReadOnlyList<FinanceRow> rows = _cut switch
        {
            0 => [.. sites.OrderBy(x => S.SiteTitle(x.Id), StringComparer.CurrentCulture).Select(x => CrmFinance.Row(S, S.SiteTitle(x.Id), S.ContractsOf(x.Id), start, end, at))],
            1 => [.. sites.GroupBy(x => x.ClientId).Select(g => CrmFinance.Row(S, S.Clients[g.Key].Name, g.SelectMany(x => S.ContractsOf(x.Id)), start, end, at)).OrderBy(r => r.Name, StringComparer.CurrentCulture)],
            _ => CrmFinance.ByPeriod(S, contracts, _cut == 3, Today),
        };
        var sources = new ContentControl();
        void Sources(FinanceRow r) => sources.Content = Section(Tr.F($"Из чего сложилась строка «{r.Name}»"), [(Tr.T("Дата"), 90), (Tr.T("Вид"), 90), (Tr.T("Сумма, ₸"), 125), (Tr.T("Объект"), 260), (Tr.T("Запись"), 0)], r.Sources, x => x.Id, x => [D(x.Date), Tr.Text(x.Kind), M(x.Amount), x.Site, Tr.Text(x.Title)], 0, [], null, true);
        var note = Note(_cut < 2 ? Tr.F($"Движения {(_from is null && _to is null ? Tr.T("за всё время") : Tr.F($"с {D(start)} по {D(end)}"))}; остатки, переплата и просрочка на {D(at)}. Долг одного объекта платежами другого не уменьшается.") : Tr.T("Каждая строка: движения своего периода и остатки на его конец. Поле «Период» здесь не применяется."));
        DockPanel.SetDock(note, Dock.Top);
        root.Children.Add(note);
        List<FinanceRow> all = [.. rows, .. _cut < 2 ? new[] { total } : []];
        var ids = all.ToDictionary(r => r, r => new Guid(all.IndexOf(r), 0, 0, new byte[8]));
        var table = Section(Tr.T("Показатели"), [("", 0), (Tr.T("Получено, ₸"), 95), (Tr.T("Возвраты, ₸"), 85), (Tr.T("Принято, ₸"), 95), (Tr.T("Затраты, ₸"), 95), (Tr.T("Прибыль, ₸"), 95), (Tr.T("Остаток, ₸"), 95), (Tr.T("Просрочено, ₸"), 97), (Tr.T("Переплата, ₸"), 90)], all, r => ids[r],
            r => [r.Name, M(r.Received), M(r.Refunded), M(r.Accepted), M(r.Cost), M(r.Profit), M(r.Remainder), M(r.Overdue), M(r.Overpayment)], 250, [], Sources);
        DockPanel.SetDock(table, Dock.Top);
        root.Children.Add(table);
        root.Children.Add(sources);
        if (sources.Content is null) sources.Content = Note(all.Count == 0 ? Tr.T("Записей нет.") : Tr.T("Выберите строку: ниже появятся исходные записи каждой суммы."));
        return root;
    }
}
