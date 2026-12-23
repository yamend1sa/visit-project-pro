using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Сверка сметы с проектом: пропуски, дубли, количества, цены и противоречия правил.</summary>
public static class EstimateCheck
{
    private static string Norm(string t) => string.Join(' ', t.ToLowerInvariant().Replace('ё', 'е').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Позиции, на которых исполнитель не зарабатывает: цена клиента не выше закупочной.</summary>
    public static IReadOnlyList<EstimateRow> AtCost(EstimateResult r) => [.. r.Rows.Where(x => x.HasCost && x.Cost > 0 && x.Price <= x.Cost)];

    public static IReadOnlyList<Issue> Run(ProjectState s, EstimateVariant v, EstimateResult r)
    {
        var list = new List<Issue>();
        void Add(Severity severity, string key, string name, string reason, string fact, string limit, IssueCode code) =>
            list.Add(new(severity, $"Смета «{v.Name}»: {name}", reason, fact, limit, "сверка сметы с проектом", IssueTarget.Estimate, v.Id, null, code) { RowKey = key });

        foreach (var x in r.Removed.Where(x => v.Manual.All(m => m.SourceKey != x.Key)))
            Add(Severity.Warning, x.Key, x.Name, "Позиция есть в проекте, но удалена из сметы", "в смете 0", $"в проекте {x.ProjectQuantity:0.##} {x.Unit}", IssueCode.EstimateMissing);
        foreach (var x in r.Rows.Where(x => x.ProjectQuantity is { } q && q != x.Quantity))
            Add(Severity.Warning, x.Key, x.Name, "Количество изменено вручную и отличается от проекта", $"{x.Quantity:0.##} {x.Unit}", $"{x.ProjectQuantity:0.##} {x.Unit}", IssueCode.EstimateQuantity);

        var active = r.Rows.Where(x => !x.Key.StartsWith("manual|")).ToDictionary(x => x.Key);
        var seen = new Dictionary<(string, string, string), string>();
        foreach (var x in r.Rows.Where(x => !x.Key.StartsWith("manual|") && !x.Key.StartsWith("extra|"))) seen.TryAdd((x.System, Norm(x.Name), Norm(x.Unit)), x.Name);
        foreach (var m in v.Manual)
        {
            string key = $"manual|{m.Id}";
            if (m.SourceKey is { } from && active.TryGetValue(from, out var same)) Add(Severity.Warning, key, m.Name, "Дубль: эта позиция уже посчитана из проекта", $"вручную {m.Quantity:0.##} {m.Unit}", $"из проекта {same.Quantity:0.##} {same.Unit}", IssueCode.EstimateDuplicate);
            else if (!seen.TryAdd((m.System, Norm(m.Name), Norm(m.Unit)), m.Name)) Add(Severity.Warning, key, m.Name, "Дубль: такая строка в этой системе уже есть", $"{m.Quantity:0.##} {m.Unit}", "одна строка", IssueCode.EstimateDuplicate);
            if (m.Section == Section.Equipment && s.Devices.Values.Where(d => s.ModelOf(d) is { } model && Norm(m.Name).Contains(Norm(model.Title))).ToList() is { Count: > 0 } devices && devices.All(d => d.Info.Supply is Supply.Existing or Supply.Customer))
                Add(Severity.Warning, key, m.Name, "Закупка оборудования, которое уже есть на объекте или поставляет заказчик", $"{m.Quantity:0.##} {m.Unit}", "0", IssueCode.EstimateDuplicate);
        }
        // Транспорт и аренда общие на объект: повтор завысил бы себестоимость.
        foreach (var g in v.Extras.GroupBy(x => (Norm(x.Name), x.System)).Where(g => g.Count() > 1))
            Add(Severity.Warning, $"extra|{g.Last().Id}", g.Last().Name, "Дубль: общая затрата записана несколько раз", $"{g.Count()} строки", "1", IssueCode.EstimateDuplicate);

        foreach (var x in r.Rows.Where(x => x.Problem is not null))
        {
            if (x.Conflict) Add(Severity.Critical, x.Key, x.Name, $"Конфликт правил: {x.Problem}", $"{x.Quantity:0.##} {x.Unit}", "одно правило", IssueCode.EstimateRule);
            else Add(Severity.NotChecked, x.Key, x.Name, $"Стоимость неполна: {x.Problem}", $"{x.Quantity:0.##} {x.Unit}", "", IssueCode.EstimatePrice);
        }
        foreach (var x in v.Extras.Where(x => x.Cost is null)) Add(Severity.Warning, $"extra|{x.Id}", x.Name, "Не задана наша цена, себестоимость занижена", "нет данных", "", IssueCode.None);
        // Цены каталога приходят в смету сами: без наценки заказчик увидел бы закупочную цену.
        if (AtCost(r) is { Count: > 0 } bare)
            Add(Severity.Advice, "", "наценка", "Цена клиента не выше закупочной. Задайте наценку или цену клиента", $"позиций: {bare.Count}", "0", IssueCode.None);
        foreach (var e in r.Stale)
            Add(Severity.Warning, e.Key, "ручная правка", "Позиции, к которой относится правка, в проекте больше нет", string.Join(", ", new[] { e.Removed ? "удаление" : null, e.Quantity is { } q ? $"количество {q:0.##}" : null, e.Price is { } p ? $"цена {p:0.##}" : null, e.Markup is { } m ? $"наценка {m:0.##} %" : null, e.Discount is { } d ? $"скидка {d:0.##} %" : null, e.Cost is { } c ? $"закупка {c:0.##}" : null }.Where(t => t is not null)), "", IssueCode.EstimateStale);
        // Замена модели в варианте проверяется по-настоящему: порты, питание, архив, шкаф и обзор с новой моделью.
        if (!v.Substitutions.IsEmpty)
        {
            var known = EngineeringCheck.Run(s).Select(i => i.Key).ToHashSet();
            list.AddRange(EngineeringCheck.Run(EstimateEditor.Applied(s, v)).Where(i => !known.Contains(i.Key)).Select(i => i with { Object = $"Вариант «{v.Name}»: {i.Object}", Code = IssueCode.None }));
        }
        if (!v.Settings.Payments.IsDefaultOrEmpty && v.Settings.Payments.Sum(p => p.Percent) is var sum && sum != 100) Add(Severity.Warning, "", "график платежей", "Сумма долей не равна 100 %", $"{sum:0.##} %", "100 %", IssueCode.None);
        return list;
    }

    /// <summary>Исправления сметы. Проект меняется только после подтверждения.</summary>
    public static IReadOnlyList<Fix> Fixes(ProjectState s, Issue issue)
    {
        if (issue.RowKey is not { } key || !s.Estimates.TryGetValue(issue.Id, out var v)) return [];
        var now = Estimator.Calculate(s, v);
        Fix Make(string title, string effect, Func<ProjectState, ProjectState> apply)
        {
            var after = Estimator.Calculate(apply(s), apply(s).Estimates[v.Id]);
            return new(title, $"{effect} Смета: {Money.Show(now.Finance.Total)} → {Money.Show(after.Finance.Total)}.", null, apply);
        }
        return issue.Code switch
        {
            IssueCode.EstimateMissing => [Make("Вернуть позицию в смету", "Строка снова считается из проекта.", x => EstimateEditor.SetEdit(x, v.Id, key, e => e with { Removed = false, Note = "" }))],
            IssueCode.EstimateQuantity => [Make("Взять количество из проекта", "Ручное количество убирается, цены и скидка остаются.", x => EstimateEditor.SetEdit(x, v.Id, key, e => e with { Quantity = null }))],
            IssueCode.EstimateDuplicate => [Make("Удалить повторную строку", "Остаётся одна строка.", x => EstimateEditor.RemoveRow(x, v.Id, key))],
            IssueCode.EstimateStale => [Make("Убрать устаревшую правку", "Остальные правки сохраняются.", x => EstimateEditor.Update(x, v.Id, e => e with { Edits = e.Edits.RemoveAll(p => p.Key == key) }))],
            _ => [],
        };
    }
}

/// <summary>Решение инженера по предупреждению.</summary>
public sealed record IssueDecision(Guid Id, string Key, string Text, DateTimeOffset At) : IEntity;

/// <summary>Результат полной проверки и состояние проекта, для которого он получен.</summary>
public sealed record CheckReport(ProjectState State, IReadOnlyList<Issue> Issues)
{
    public static CheckReport Create(ProjectState s)
    {
        var r = Calculator.Calculate(s);
        return new(s, ProjectCheck.Run(s, r, Materials.Calculate(s, r), Cutting.Plan(s, r)));
    }

    /// <summary>Устаревший результат не заменяет новый.</summary>
    public static CheckReport? Newer(CheckReport? shown, CheckReport found, ProjectState now) => ReferenceEquals(found.State, now) ? found : shown;
}

public sealed record ReleaseVerdict(bool Final, IReadOnlyList<string> Blocks, IReadOnlyList<Issue> Undecided);

/// <summary>Файл выпуска и его контрольная сумма.</summary>
public sealed record ReleasedFile(string Name, string Sha256);

/// <summary>Запись о выпуске: какая редакция, какой проект и какие файлы.</summary>
public sealed record ReleaseRecord(Guid Id, DateTimeOffset At, string Document, bool Client, bool Draft, Guid? RevisionId, string Variant, string Fingerprint, ImmutableArray<ReleasedFile> Files, string Check) : IEntity;

/// <summary>
/// Политика Р10. Проект сохраняется всегда. Критическая ошибка или невыполненная обязательная проверка оставляют только черновик,
/// по предупреждению нужно записанное решение инженера.
/// </summary>
public static class ReleasePolicy
{
    public static bool Blocks(Issue i) => i.Severity == Severity.Critical || i.Severity == Severity.NotChecked && !i.Optional;
    public static bool NeedsDecision(Issue i) => i.Severity == Severity.Warning || i.Severity == Severity.NotChecked && i.Optional;

    public static ReleaseVerdict Evaluate(ProjectState now, CheckReport? report)
    {
        if (report is null) return new(false, ["проект не проверен"], []);
        // Решения и выпуски проверку не отменяют: на расчёт они не влияют.
        static ProjectState Bare(ProjectState s) => s with { Decisions = ImmutableDictionary<Guid, IssueDecision>.Empty, Releases = ImmutableDictionary<Guid, ReleaseRecord>.Empty, Revisions = ImmutableDictionary<Guid, ApprovedEstimate>.Empty, Facts = ImmutableDictionary<Guid, InstallFact>.Empty };
        if (!ReferenceEquals(report.State, now) && !Same(Bare(report.State), Bare(now))) return new(false, ["проверка устарела: проект изменился после неё"], []);
        var known = now.Decisions.Values.Select(d => d.Key).ToHashSet();
        var open = report.Issues.Where(i => NeedsDecision(i) && !known.Contains(i.Key)).ToList();
        List<string> blocks = [.. report.Issues.Where(Blocks).Select(i => $"{i.SeverityName.ToLowerInvariant()}: {i.Object} — {i.Reason}"), .. open.Select(i => $"нет решения по предупреждению: {i.Object} — {i.Reason}")];
        return new(blocks.Count == 0, blocks, open);
    }

    // Состояния одной правки делят неизменённые словари, поэтому сравнение по ссылкам точное и дешёвое.
    private static bool Same(ProjectState a, ProjectState b) => a == b;

    public static ProjectState Decide(ProjectState s, Issue issue, string text, DateTimeOffset now)
    {
        if (!NeedsDecision(issue)) throw new DomainException("Решение записывается только по предупреждениям. Критическую ошибку и обязательную проверку нужно исправить.");
        if (text.Trim().Length == 0) throw new DomainException("Опишите решение.");
        var d = new IssueDecision(s.Decisions.Values.FirstOrDefault(x => x.Key == issue.Key)?.Id ?? Guid.NewGuid(), issue.Key, text.Trim(), now);
        return s with { Decisions = s.Decisions.SetItem(d.Id, d) };
    }
}
