using System.Globalization;
using Visit.Core;

namespace Visit.Application;

/// <param name="Width">Ширина, мм.</param>
public sealed record ReportColumn(string Header, double Width, bool Number = false);
public sealed record ReportRow(IReadOnlyList<object?> Cells, bool Bold = false);

public abstract record ReportBlock;
public sealed record ReportHeading(string Text) : ReportBlock;
public sealed record ReportText(string Text, bool Bold = false) : ReportBlock;
public sealed record ReportTable(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows) : ReportBlock;
/// <summary>Новый лист Excel и новая страница PDF и Word.</summary>
public sealed record ReportPage(string Name) : ReportBlock;

/// <summary>Документ без привязки к формату: XLSX, DOCX и PDF получают одно содержимое.</summary>
/// <param name="Mark">Пометка на каждой странице, например «ЧЕРНОВИК»; пусто — нет.</param>
public sealed record Report(string Title, string Sheet, string Mark, byte[]? Logo, bool Landscape, IReadOnlyList<ReportBlock> Blocks)
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Show(object? v) => v switch
    {
        null => "", decimal d => d.ToString(Money.Round(d) == d ? "#,0.00" : "#,0.00##", Ru), int n => n.ToString("#,0", Ru), _ => v.ToString() ?? "",
    };

    /// <summary>Количество показывается без лишних нулей.</summary>
    public static object Quantity(decimal q) => q == Math.Truncate(q) && Math.Abs(q) < int.MaxValue ? (object)(int)q : q;

    /// <summary>Весь текст документа. По нему проверяется готовый файл.</summary>
    public IEnumerable<string> Texts() => Blocks.SelectMany(b => b switch
    {
        ReportHeading h => [h.Text], ReportText t => [t.Text], ReportPage p => [p.Name],
        ReportTable t => t.Columns.Select(c => c.Header).Concat(t.Rows.SelectMany(r => r.Cells.Select(Show))),
        _ => Enumerable.Empty<string>(),
    }).Append(Title).Append(Sheet).Append(Mark).Where(t => t.Length > 0);

    public IEnumerable<object> Numbers() => Blocks.OfType<ReportTable>().SelectMany(t => t.Rows).SelectMany(r => r.Cells).Where(c => c is decimal or int).Select(c => c!);
}

/// <summary>Строка для заказчика.</summary>
public sealed record ClientRow(string System, Section Section, string Name, string Unit, decimal Quantity, decimal? Price, decimal? Amount);

/// <summary>
/// Всё, что разрешено передать заказчику (Р10, временный перечень полей). Закупка, наценки, коэффициенты, зарплата, прибыль,
/// поставщики и заметки сюда не копируются, поэтому ни один клиентский файл их получить не может.
/// </summary>
public sealed record ClientOffer(string Company, string Requisites, string Bank, byte[]? Logo, string Customer, string Object, string Number, DateOnly Date, int ValidDays, string Variant, string Edition, bool Draft,
    IReadOnlyList<ClientRow> Rows, IReadOnlyList<ProvidedItem> Provided, IReadOnlyList<(string System, decimal Net, decimal Tax)> Systems, decimal Net, decimal Tax, decimal Total, string TaxText,
    IReadOnlyList<(string Name, decimal Percent, decimal Amount)> Payments, string Term, string Warranty, string Terms)
{
    /// <param name="system">Только эта система; null — весь объект.</param>
    /// <param name="edition">Обозначение редакции; пусто — рабочая.</param>
    public static ClientOffer Create(EstimateResult r, Proposal p, byte[]? logo, DateOnly date, string edition, bool draft, string? system = null)
    {
        var rows = r.Rows.Where(x => system is null || x.System == system).Select(x => new ClientRow(x.System, x.Section, x.Conditions.Length > 0 ? $"{x.Name} ({x.Conditions})" : x.Name, x.Unit, x.Quantity, x.Price, x.Amount)).ToList();
        var systems = r.Systems.Where(x => system is null || x.System == system).Select(x => (x.System, x.Net, x.Tax)).ToList();
        decimal net = systems.Sum(x => x.Net), tax = systems.Sum(x => x.Tax), total = r.Settings.Tax == TaxMode.OnTop ? net + tax : net;
        string taxText = r.Settings.Tax switch { TaxMode.OnTop => $"{r.Settings.TaxName} {r.Settings.TaxRate:0.##} %", TaxMode.Inside => $"в том числе {r.Settings.TaxName} {r.Settings.TaxRate:0.##} %", _ => $"без {r.Settings.TaxName}" };
        // Последний платёж забирает остаток округления, поэтому график всегда равен итогу.
        var payments = new List<(string, decimal, decimal)>();
        decimal left = total;
        for (int i = 0; i < r.Settings.Payments.Length; i++)
        {
            var part = r.Settings.Payments[i];
            decimal sum = i == r.Settings.Payments.Length - 1 && r.Settings.Payments.Sum(x => x.Percent) == 100 ? left : Money.Round(total * part.Percent / 100);
            left -= sum;
            payments.Add((part.Name, part.Percent, sum));
        }
        string requisites = string.Join(", ", new[] { p.Bin.Length > 0 ? $"БИН {p.Bin}" : "", p.Address, p.Phone, p.Email }.Where(t => t.Length > 0));
        return new(p.Company, requisites, p.Bank, logo, p.Customer, p.Object, p.Number, date, p.ValidDays, r.Name + (system is null ? "" : $", {system}"), edition, draft, rows,
            [.. r.Provided.Where(x => system is null || x.System == system)], systems, net, tax, total, taxText, payments, p.Term, p.Warranty, p.Terms);
    }

    public static string SectionName(Section s) => s switch { Section.Equipment => "Оборудование", Section.Material => "Материалы", Section.Work => "Работы", _ => "Прочее" };

    public Report ToReport()
    {
        var blocks = new List<ReportBlock> { new ReportText(Company, true) };
        void Text(string label, string value) { if (value.Length > 0) blocks.Add(new ReportText(label.Length > 0 ? $"{label}: {value}" : value)); }
        Text("", Requisites); Text("Банк", Bank);
        blocks.Add(new ReportHeading($"Коммерческое предложение{(Number.Length > 0 ? $" № {Number}" : "")} от {Date:dd.MM.yyyy}"));
        Text("Заказчик", Customer); Text("Объект", Object); Text("Вариант", Variant); Text("", Edition);

        var table = new List<ReportRow>();
        int n = 0;
        foreach (var g in Rows.GroupBy(r => r.System))
        {
            table.Add(new([null, g.Key, null, null, null, null], true));
            foreach (var part in g.GroupBy(r => r.Section).OrderBy(x => x.Key))
            {
                foreach (var r in part) table.Add(new([++n, r.Name, r.Unit, Report.Quantity(r.Quantity), r.Price is { } p ? Money.Round(p) is var x && Money.Round(x * r.Quantity) == r.Amount ? x : Math.Round(p, 4) : null, r.Amount is null ? "цена уточняется" : r.Amount]));
                table.Add(new([null, $"{SectionName(part.Key)}, итого", null, null, null, part.Sum(r => r.Amount ?? 0)], true));
            }
            if (Systems.Count > 1) table.Add(new([null, $"{g.Key}, всего", null, null, null, Systems.First(x => x.System == g.Key).Net], true));
        }
        if (Tax != 0 && Total != Net) { table.Add(new([null, "Сумма без налога", null, null, null, Net], true)); table.Add(new([null, TaxText, null, null, null, Tax], true)); }
        table.Add(new([null, Tax != 0 ? "Всего к оплате" : $"Всего к оплате, {TaxText}", null, null, null, Total], true));
        if (Tax != 0 && Total == Net) table.Add(new([null, TaxText, null, null, null, Tax]));
        blocks.Add(new ReportTable([new("№", 10), new("Наименование", 84), new("Ед.", 16), new("Кол-во", 20, true), new("Цена, ₸", 26, true), new("Сумма, ₸", 29, true)], table));

        if (Provided.Count > 0)
        {
            blocks.Add(new ReportHeading("Предоставляет заказчик"));
            blocks.Add(new ReportTable([new("№", 10), new("Наименование", 84), new("Ед.", 16), new("Кол-во", 20, true)], [.. Provided.Select((x, i) => new ReportRow([i + 1, x.Name, x.Unit, Report.Quantity(x.Quantity)]))]));
        }
        int before = blocks.Count;
        foreach (var (name, percent, amount) in Payments) Text(name, $"{percent:0.##} % — {Report.Show(amount)} ₸");
        Text("Срок работ", Term); Text("Гарантия", Warranty);
        if (ValidDays > 0) Text("Предложение действует до", $"{Date.AddDays(ValidDays):dd.MM.yyyy}");
        foreach (var line in Terms.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) Text("", line);
        if (blocks.Count > before) blocks.Insert(before, new ReportHeading("Условия"));
        return new($"Коммерческое предложение{(Number.Length > 0 ? $" № {Number}" : "")}", "КП", Draft ? "ЧЕРНОВИК" : "", Logo, false, blocks);
    }
}

/// <summary>Сведения, которых не должно быть в клиентском файле. Берутся из внутренней сметы для проверки готовых файлов.</summary>
public sealed record InternalSecrets(IReadOnlyList<string> Texts)
{
    /// <param name="s">Проект: названия его товаров во всех вариантах разрешены в файлах заказчика.</param>
    public static InternalSecrets From(EstimateResult r, Proposal p, EstimateVariant? v, ProjectState? s = null)
    {
        var texts = new List<string>();
        void Add(string? t) { foreach (var line in (t ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) if (line.Length > 2) texts.Add(line); }
        Add(p.ServiceNotes);
        // Поставщик выпускает товары и под своим именем: в названии такого товара оно законно, и по нему одному утечку не отличить.
        var names = r.Rows.Select(x => x.Name).Concat(r.Provided.Select(x => x.Name)).Concat(s?.Models.Values.Select(m => m.Title) ?? [])
            .Concat(s?.Estimates.Values.SelectMany(x => x.Manual.Select(m => m.Name).Concat(x.Substitutions.Select(y => y.Model.Title))) ?? []).Distinct().ToList();
        void Supplier(string name) { if (!names.Any(n => n.Contains(name, StringComparison.OrdinalIgnoreCase))) Add(name); }
        foreach (var x in r.Rows.Concat(r.Removed))
        {
            Add(x.Note);
            Supplier(x.Supplier);
            if (x.Supplier.Length > 0 && x.PriceSource.Contains(x.Supplier, StringComparison.OrdinalIgnoreCase)) Add(x.PriceSource);
            if (x.Reasons.Contains('×')) Add(x.Reasons);
        }
        foreach (var x in r.Purchases) { Supplier(x.Supplier); if (x.Note.StartsWith("арт. ", StringComparison.Ordinal)) Add(x.Note); }
        foreach (var x in r.Tasks.SelectMany(t => t.Crew)) Add(x.Name);
        foreach (var x in r.Extras.Where(x => x.Included)) Add(x.Name);
        foreach (var x in v?.Edits ?? []) Add(x.Note);
        // Общие слова вроде «вручную» встречаются и в тексте заказчика, поэтому источник цены учитывается с десяти знаков.
        foreach (var x in v?.Prices ?? []) if (x.Source.Length >= 10) Add(x.Source);
        return new([.. texts.Distinct()]);
    }

    /// <summary>Добавляет внутренние записи CRM о клиенте проекта. Короткие строки пропускаются: они встречаются и в обычном тексте.</summary>
    public InternalSecrets With(CrmState s, Guid project)
    {
        if (!s.Projects.TryGetValue(project, out var link)) return this;
        var client = s.Sites[link.SiteId].ClientId;
        var sites = s.Sites.Values.Where(x => x.ClientId == client).ToList();
        var ids = sites.Select(x => x.Id).ToHashSet();
        var contracts = s.Contracts.Values.Where(c => ids.Contains(c.SiteId)).ToList();
        var own = contracts.Select(c => c.Id).ToHashSet();
        var notes = new[] { s.Clients[client].Note }.Concat(sites.Select(x => x.Note)).Concat(s.Contacts.Values.Where(x => x.ClientId == client).Select(x => x.Note)).Concat(s.Talks.Values.Where(x => x.ClientId == client).Select(x => x.Text))
            .Concat(contracts.Select(x => x.Note)).Concat(s.Movements.Values.Where(x => own.Contains(x.ContractId)).Select(x => x.Note)).Concat(s.Acceptances.Values.Where(x => own.Contains(x.ContractId)).Select(x => x.Note))
            .Concat(s.Assignments.Values.Where(x => ids.Contains(x.SiteId)).Select(x => x.Note));
        return new([.. Texts.Concat(notes.SelectMany(n => n.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Where(n => n.Length >= 10)).Distinct()]);
    }
}

/// <summary>Внутренняя смета: закупка, себестоимость, труд, прибыль и правила расчёта.</summary>
public static class InternalDocument
{
    public const string Rules = "Порядок расчёта строки: цена → наценка (индивидуальная заменяет общую) → коэффициенты сложности → скидка → округление до тиына, ровно половина от нуля. Налог считается по каждой системе после скидок (временное правило, порядок налогов по Р09 не согласован). "
        + "Клиент оплачивает отрезанные метры кабеля, закупка идёт целыми бухтами (Р08). Себестоимость материалов — по израсходованному количеству, пригодный остаток показан отдельно (оценка остатков не согласована).";

    public static Report Create(EstimateResult r, Proposal p, DateOnly date, string edition, IReadOnlyList<string> blocks, IReadOnlyList<Issue> issues, IReadOnlyCollection<IssueDecision> decisions)
    {
        var f = r.Finance;
        var list = new List<ReportBlock>
        {
            new ReportHeading($"Внутренняя смета, вариант «{r.Name}», {date:dd.MM.yyyy}"), new ReportText("ДЛЯ СЛУЖЕБНОГО ПОЛЬЗОВАНИЯ. Заказчику не передавать.", true), new ReportText(edition),
            new ReportText($"Заказчик: {p.Customer}. Объект: {p.Object}."),
        };
        if (p.ServiceNotes.Length > 0) list.Add(new ReportText($"Служебные заметки: {p.ServiceNotes}"));
        list.Add(Finance(r));
        if (!f.Missing.IsEmpty) list.Add(new ReportText($"Не хватает данных, показатели неполные: {string.Join("; ", f.Missing)}.", true));
        list.Add(new ReportText(Rules));

        list.Add(new ReportPage("Строки"));
        list.Add(new ReportTable([new("Система", 30), new("Раздел", 26), new("Наименование", 48), new("Ед.", 11), new("Кол-во", 15, true), new("Закупка, ₸", 19, true), new("Себест., ₸", 21, true), new("База, ₸", 19, true), new("Наценка, %", 14, true), new("Коэф.", 12, true), new("Скидка, %", 13, true), new("Сумма, ₸", 22, true), new("Основание и условия", 32)],
            [.. r.Rows.Select(x => new ReportRow([x.System, ClientOffer.SectionName(x.Section), x.Name, x.Unit, Report.Quantity(x.Quantity), x.HasCost ? x.Cost : null, x.HasCost ? x.CostTotal : null, x.BasePrice, x.Markup, x.Factor, x.Discount, x.Amount,
                string.Join("; ", new[] { x.Basis, x.Reasons, x.PriceSource, x.Note, x.Problem ?? "" }.Where(t => t.Length > 0))])), new(["Итого", null, null, null, null, null, r.Rows.Sum(x => x.CostTotal ?? 0), null, null, null, null, r.Rows.Sum(x => x.Amount ?? 0), null], true)]));

        list.Add(new ReportPage("Закупка"));
        list.Add(Purchases(r));
        list.Add(new ReportPage("Работы и бригада"));
        list.Add(new ReportText($"Длительность {r.Labor.Duration:0.##} ч, смен {r.Labor.Shifts}, трудозатраты {r.Labor.ManHours:0.##} чел.-ч (по нормам {r.Labor.NormHours:0.##}), зарплата {Money.Show(r.Labor.Salary)}. Зарплата в цену заказчика не добавляется."));
        list.Add(new ReportTable([new("Очередь", 18, true), new("Задача", 60), new("Исполнитель", 50), new("Часы", 20, true), new("Ставка, ₸/ч", 25, true), new("Зарплата, ₸", 28, true)],
            [.. r.Tasks.OrderBy(t => t.Step).SelectMany(t => t.Crew.Select(c => new ReportRow([t.Step, t.Name, c.Name, c.Hours, c.Rate, Money.Round(c.Hours * c.Rate)])))]));
        list.Add(new ReportTable([new("Прочие затраты", 60), new("Ед.", 16), new("Кол-во", 20, true), new("Наша цена, ₸", 28, true), new("Затраты, ₸", 28, true), new("Цена клиента, ₸", 28, true), new("В цене работ", 24)],
            [.. r.Extras.Select(x => new ReportRow([x.Name, x.Unit, x.Quantity, x.Cost, x.Cost is { } c ? Money.Round(c * x.Quantity) : null, x.Price, x.Included ? "да" : "отдельная строка"]))]));
        if (blocks.Count > 0 || issues.Count > 0 || decisions.Count > 0)
        {
            list.Add(new ReportPage("Проверка"));
            foreach (var b in blocks) list.Add(new ReportText($"Только черновик: {b}"));
            list.Add(new ReportTable([new("Важность", 36), new("Объект", 60), new("Причина", 90), new("Факт", 32), new("Предел", 32), new("Решение инженера", 40)],
                [.. issues.Select(i => new ReportRow([i.SeverityName, i.Object, i.Reason, i.Fact, i.Limit, decisions.FirstOrDefault(d => d.Key == i.Key)?.Text ?? ""]))]));
        }
        return new($"Внутренняя смета {r.Name}", "Итоги", blocks.Count > 0 ? "ЧЕРНОВИК. Внутренний документ" : "Внутренний документ", null, true, list);
    }

    public static ReportTable Finance(EstimateResult r)
    {
        var f = r.Finance;
        ReportRow Row(string name, object? value, string how, bool bold = false) => new([name, value, how], bold);
        return new([new("Показатель", 70), new("Значение", 40, true), new("Как получено", 130)],
        [
            Row("Цена для заказчика", f.Total, "сумма строк и налог сверху", true), Row("Налог", f.Tax, $"{r.Settings.TaxName} {r.Settings.TaxRate:0.##} %, {r.Settings.Tax switch { TaxMode.OnTop => "сверху", TaxMode.Inside => "в цене", _ => "не применяется" }}"),
            Row("Выручка V", f.Revenue, "без налога", true), Row("Оборудование", f.EquipmentCost, "закупочная цена × количество в смете"), Row("Материалы", f.MaterialCost, "закупочная цена × израсходованное количество"),
            Row("  из них ресурсы исполнителя", f.OwnCost, "уже имеются у исполнителя, в закупку не входят"), Row("Зарплата", f.Salary, "часы × ставка каждого"), Row("Транспорт, аренда, прочее", f.Extras, "каждая затрата один раз"),
            Row("Непредвиденные расходы", f.Contingency, $"{r.Settings.Contingency:0.##} % от остальных затрат"), Row("Себестоимость C", f.Cost, "сумма затрат", true), Row("Прибыль", f.Profit, "V − C", true),
            Row("Наценка", Money.Percent(f.Markup), "100 × (V − C) / C"), Row("Маржинальность", Money.Percent(f.Margin), "100 × (V − C) / V"),
            Row("Прибыль работ", f.WorkProfit, $"работы и прочее {Money.Show(f.WorkRevenue)} − зарплата и затраты {Money.Show(f.WorkCost)}, маржинальность {Money.Percent(f.WorkMargin)}"),
            Row("Закупка деньгами", r.Purchase, "целые бухты и изделия"), Row("Пригодный остаток", r.RemainderCost, "по закупочной цене, в себестоимость не входит"),
        ]);
    }

    public static ReportTable Purchases(EstimateResult r) => new([new("Поставщик", 40), new("Наименование", 80), new("Ед.", 12), new("Купить", 20, true), new("Цена, ₸", 24, true), new("Сумма, ₸", 28, true), new("Остаток", 20, true), new("Стоимость остатка, ₸", 28, true), new("Примечание", 30)],
        [.. r.Purchases.Select(p => new ReportRow([p.Supplier.Length > 0 ? p.Supplier : "не выбран", p.Name, p.Unit, Report.Quantity(p.Quantity), p.Price, p.Cost, p.Remainder == 0 ? null : p.Remainder, p.Remainder == 0 ? null : p.RemainderCost, p.Note])),
            new(["Итого", null, null, null, null, r.Purchase, null, r.RemainderCost, null], true)]);
}

/// <summary>Сравнение вариантов для заказчика: суммы, состав и обзор без внутренних данных.</summary>
public static class VariantComparison
{
    public static Report Create(ProjectState s, IReadOnlyList<(EstimateVariant Variant, EstimateResult Result)> all, Proposal p, byte[]? logo, DateOnly date, bool draft)
    {
        var first = all[0].Result.Finance.Total;
        var blocks = new List<ReportBlock> { new ReportText(p.Company, true), new ReportHeading($"Сравнение вариантов от {date:dd.MM.yyyy}") };
        if (p.Object.Length > 0) blocks.Add(new ReportText($"Объект: {p.Object}"));
        blocks.Add(new ReportTable([new("Вариант", 45), new("Оборудование, ₸", 28, true), new("Материалы, ₸", 26, true), new("Работы, ₸", 26, true), new("Прочее, ₸", 24, true), new("Налог, ₸", 24, true), new("Всего, ₸", 28, true), new("Разница с первым, ₸", 28, true)],
            [.. all.Select(x => new ReportRow([x.Result.Name, x.Result.Systems.Sum(t => t.Equipment), x.Result.Systems.Sum(t => t.Materials), x.Result.Systems.Sum(t => t.Works), x.Result.Systems.Sum(t => t.Other), x.Result.Finance.Tax, x.Result.Finance.Total, x.Result.Finance.Total - first]))]));
        foreach (var x in all.Where(x => !x.Result.Provided.IsEmpty)) blocks.Add(new ReportText($"В варианте «{x.Result.Name}» заказчик предоставляет: {string.Join("; ", x.Result.Provided.Select(i => $"{i.Name} — {i.Quantity:0.##} {i.Unit}"))}."));
        blocks.Add(new ReportHeading("Оборудование"));
        blocks.Add(new ReportTable([new("Вариант", 45), new("Позиция", 110), new("Кол-во", 20, true), new("Сумма, ₸", 28, true)], [.. all.SelectMany(x => x.Result.Rows.Where(r => r.Section == Section.Equipment).Select(r => new ReportRow([x.Result.Name, r.Name, Report.Quantity(r.Quantity), r.Amount])))]));
        var zones = s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone).OrderBy(o => o.Name, StringComparer.CurrentCulture).ToList();
        if (zones.Count > 0)
        {
            blocks.Add(new ReportHeading("Обзор камер"));
            blocks.Add(new ReportTable([new("Вариант", 45), new("Зона", 60), new("Видно, %", 25, true), new("С нужной плотностью, %", 35, true), new("Слепая часть, м²", 30, true)], [.. all.SelectMany(x =>
            {
                var applied = EstimateEditor.Applied(s, x.Variant);
                return zones.Select(z => { var c = Coverage.Of(applied, z).Map; return new ReportRow([x.Result.Name, z.Name, Math.Round((decimal)c.Percent, 1), Math.Round((decimal)(100 * c.AtLeast(z.Purpose) / z.Area), 1), Math.Round((decimal)c.Blind, 1)]); });
            })]));
        }
        return new("Сравнение вариантов", "Сравнение", draft ? "ЧЕРНОВИК" : "", logo, true, blocks);
    }
}
