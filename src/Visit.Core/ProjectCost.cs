namespace Visit.Core;

/// <summary>Стоимость проекта для итоговой строки окна.</summary>
/// <param name="Total">Сумма для заказчика: итог рабочей сметы, а без неё — оборудование и материалы без работ.</param>
/// <param name="Unpriced">Позиции, у которых нет цены клиента: в сумму они не вошли.</param>
/// <param name="Estimate">Рабочая смета; null — смета не создана.</param>
public sealed record ProjectCost(decimal Total, int Unpriced, string? Estimate)
{
    public string Text => (Estimate, Total, Unpriced) switch
    {
        (null, 0, 0) => "Стоимость: пока нечего считать",
        (null, 0, _) => $"Стоимость: цены не заданы, позиций без цены: {Unpriced}",
        (null, _, _) => $"Стоимость без работ: {Money.Show(Total)}{Gap}. Смета не создана",
        _ => $"Стоимость по смете «{Estimate}»: {Money.Show(Total)}{Gap}",
    };

    private string Gap => Unpriced == 0 ? "" : $" — сумма неполная, позиций без цены: {Unpriced}";

    public static ProjectCost Of(ProjectState s, ProjectResult r, EstimateVariant? v)
    {
        var e = Estimator.Calculate(s, r, Materials.Calculate(s, r), Cutting.Plan(s, r), v ?? new(Guid.Empty, "", 0));
        if (v is not null) return new(e.Finance.Total, e.Rows.Count(x => x.Amount is null), v.Name);
        // Без сметы нет ни расценок, ни наценок: работы не оцениваются.
        var goods = e.Rows.Where(x => x.Section is Section.Equipment or Section.Material).ToList();
        return new(goods.Sum(x => x.Amount ?? 0), goods.Count(x => x.Amount is null), null);
    }
}
