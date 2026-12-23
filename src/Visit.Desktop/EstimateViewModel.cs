using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <param name="Removed">Позиция проекта, удалённая из сметы.</param>
public sealed record EstimateLine(EstimateRow R, bool Removed)
{
    public string Section => Tr.Text(ClientOffer.SectionName(R.Section));
    public string Name => R.Conditions.Length > 0 ? $"{R.Name} ({R.Conditions})" : R.Name;
    public string Project => R.ProjectQuantity is { } q && q != R.Quantity ? $"{q:0.##}" : "";
    public decimal? Cost => R.HasCost ? R.Cost : null;
    public decimal? CostTotal => R.HasCost ? R.CostTotal : null;
    public string Note => string.Join("; ", new[] { Removed ? Tr.T("УДАЛЕНА ИЗ СМЕТЫ") : "", Tr.Text(R.Problem) ?? "", Tr.Text(R.Reasons), Tr.Text(R.Basis), Tr.Text(R.PriceSource), R.Note }.Where(t => t.Length > 0));
    public string State => Removed ? "Removed" : R.Conflict ? "Conflict" : R.Problem is not null ? "Problem" : R.Edited ? "Edited" : "";
}

public sealed partial class MainViewModel
{
    public PriceStore Prices { get; } = new(System.IO.Path.Combine(App.DataDir, "Catalog"));

    /// <summary>Последняя полная проверка вместе с состоянием, для которого она выполнена.</summary>
    [ObservableProperty] public partial CheckReport? Report { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Choice<Guid>> Editions { get; private set; } = [];
    /// <summary>Показанный вариант или утверждённая редакция.</summary>
    [ObservableProperty] public partial Guid EditionId { get; set; }

    private (ProjectState, EstimateResult?)? _estimate;
    private (ProjectState, IReadOnlyList<EstimateLine>)? _lines;

    public EstimateVariant? Variant => State.Estimates.GetValueOrDefault(EditionId);
    public ApprovedEstimate? Revision => State.Revisions.GetValueOrDefault(EditionId);
    public EstimateResult? Estimate => Cached(ref _estimate, () => Variant is { } v ? Estimator.Calculate(State, Editor.Result, Materials, Cuts, v) : Revision?.Result);
    public IReadOnlyList<EstimateLine> EstimateRows => Cached<IReadOnlyList<EstimateLine>>(ref _lines, () => Estimate is not { } e ? [] : [.. e.Rows.Select(r => new EstimateLine(r, false)), .. e.Removed.Select(r => new EstimateLine(r, true))]);
    public IReadOnlyList<PurchaseRow> PurchaseRows => Estimate is { } e ? e.Purchases : [];

    partial void OnEditionIdChanged(Guid value)
    {
        (_estimate, _lines) = (null, null);
        NotifyEstimate();
    }

    public string EstimateSummary
    {
        get
        {
            if (Estimate is not { } e) return Tr.T("Смет нет. Создайте вариант: оборудование, материалы и работы попадут в него из проекта.");
            var f = e.Finance;
            var list = new List<string> { Revision is { } r ? Tr.F($"{Tr.Text(r.Title)}. Не меняется.{(r.Final ? "" : Tr.T(" Только черновик."))}") : Tr.T("Рабочая редакция"), Tr.F($"Всего для заказчика: {Money.Show(f.Total)}{(f.Tax != 0 ? $", {e.Settings.TaxName} {Money.Show(f.Tax)}" : "")}") };
            if (Revision is null && EstimateCheck.AtCost(e).Count is > 0 and int bare) list.Add(Tr.F($"НАЦЕНКА НЕ ЗАДАНА: цена клиента не выше закупочной, позиций {bare}. Кнопка «Наценки, налог и платежи»."));
            list.AddRange(e.Systems.Select(x => $"  {Tr.Text(x.System)}: {Money.Show(x.Net)}"));
            list.Add(Tr.F($"Себестоимость {Money.Show(f.Cost)}\n  оборудование {Money.Show(f.EquipmentCost)}\n  материалы {Money.Show(f.MaterialCost)}\n  зарплата {Money.Show(f.Salary)}\n  транспорт, аренда {Money.Show(f.Extras)}") + (f.Contingency != 0 ? Tr.F($"\n  непредвиденные {Money.Show(f.Contingency)}") : "") + (f.OwnCost != 0 ? Tr.F($"\n  своих ресурсов на {Money.Show(f.OwnCost)}") : ""));
            list.Add(Tr.F($"Прибыль{(f.Missing.IsEmpty ? "" : Tr.T(" предварительно"))} {Money.Show(f.Profit)}\nНаценка {Money.Percent(f.Markup)}, маржинальность {Money.Percent(f.Margin)}"));
            list.Add(Tr.F($"Работа: {e.Labor.Duration:0.##} ч, {e.Labor.ManHours:0.##} чел.-ч, смен {e.Labor.Shifts}; по нормам {e.Labor.NormHours:0.##} чел.-ч"));
            if (!e.Provided.IsEmpty) list.Add(Tr.F($"Предоставляет заказчик:\n{string.Join("\n", e.Provided.Select(p => $"  {p.Name} — {p.Quantity:0.##} {p.Unit}"))}"));
            if (!f.Missing.IsEmpty) list.Add(Tr.F($"ДАННЫЕ НЕПОЛНЫЕ:\n{string.Join("\n", Tr.Text(f.Missing).Distinct().Take(8).Select(m => $"  {m}"))}{(f.Missing.Length > 8 ? Tr.F($"\n  …и ещё {f.Missing.Length - 8}") : "")}"));
            return string.Join("\n", list);
        }
    }

    public string PurchaseSummary => Estimate is not { } e ? Tr.T("Смет нет.") : Tr.F($"Закупка: {Money.Show(e.Purchase)}\nПригодный остаток: {Money.Show(e.RemainderCost)}\n\n")
        + string.Join("\n", e.Purchases.GroupBy(p => p.Supplier).Select(g => $"{(g.Key.Length > 0 ? g.Key : Tr.T("Поставщик не выбран"))}: {Money.Show(g.Sum(p => p.Cost ?? 0))}{(g.Any(p => p.Cost is null) ? Tr.T(", есть позиции без цены") : "")}"))
        + Tr.T("\n\nКабель закупается целыми бухтами, лотки — целыми изделиями. Заказчик оплачивает отрезанные метры (Р08).");

    [ObservableProperty] public partial EstimateLine? SelectedEstimate { get; set; }
    partial void OnSelectedEstimateChanged(EstimateLine? value)
    {
        // Первый объект проекта, из которого получена строка, выделяется на плане.
        if (value is null || Revision is not null || value.R.Elements.IsEmpty) return;
        var id = value.R.Elements[0];
        if (State.Devices.ContainsKey(id)) GoTo(id);
        else if (State.Segments.TryGetValue(id, out var x)) { FloorId = State.Nodes[x.NodeA].FloorId; Selection = new(SelectionKind.Segment, id); }
        else if (State.PlanObjects.TryGetValue(id, out var o)) { FloorId = o.FloorId; Selection = new(SelectionKind.PlanObject, id); }
        else if (State.Lines.ContainsKey(id)) Selection = new(SelectionKind.Line, id);
    }

    /// <summary>Показывает строку сметы, к которой относится замечание.</summary>
    public void ShowRow(Issue i)
    {
        if (!State.Estimates.ContainsKey(i.Id)) return;
        EditionId = i.Id;
        SelectedEstimate = EstimateRows.FirstOrDefault(r => r.R.Key == i.RowKey);
    }

    /// <summary>Выполняет запись, которую отмена правок не убирает: утверждение, выпуск или решение.</summary>
    public bool Record(string title, Func<ProjectState, ProjectState> change)
    {
        try { Editor.Record(title, change); return true; }
        catch (DomainException e) { Status = Tr.Text(e.Message); return false; }
    }

    private void RefreshEstimate()
    {
        List<Choice<Guid>> list = [.. State.Estimates.Values.OrderBy(v => v.Order).Select(v => new Choice<Guid>(v.Id, v.Name)), .. State.Revisions.Values.OrderByDescending(r => r.Number).Select(r => new Choice<Guid>(r.Id, Tr.Text(r.Title)))];
        if (!list.SequenceEqual(Editions))
        {
            var id = EditionId;
            Editions = list;
            EditionId = list.Any(x => x.Value == id) ? id : list.Count > 0 ? list[0].Value : default;
            OnPropertyChanged(nameof(EditionId));
        }
        NotifyEstimate();
    }

    private void NotifyEstimate()
    {
        string? key = SelectedEstimate?.R.Key;
        if (Table is "estimate" or "purchase") RefreshTable();
        if (key is not null) SelectedEstimate = null;
        RefreshCost();
    }
}
