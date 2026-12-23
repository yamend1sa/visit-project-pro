namespace Visit.Core;

/// <summary>Подтверждённый факт монтажа. Новая запись по тому же элементу заменяет прежнюю, история сохраняется.</summary>
/// <param name="ElementId">Линия или устройство.</param>
/// <param name="Date">Дата подтверждения.</param>
/// <param name="Source">Чем подтверждено: замер, метки на кабеле, акт, фото.</param>
/// <param name="Length">Уложенная длина линии вместе с концами, м; для устройства не заполняется.</param>
/// <param name="Installed">Устройство установлено; false — подтверждено, что его нет.</param>
public sealed record InstallFact(Guid Id, Guid ElementId, DateOnly Date, string Source, double? Length, bool Installed, string Model, string Serial, string Place, string Note, DateTimeOffset RecordedAt) : IEntity;

/// <summary>Строка исполнительного журнала. Неизвестный факт остаётся пустым: проектное значение на его место не ставится.</summary>
/// <param name="Project">Проектная длина с добавками на концы, м.</param>
public sealed record LineFact(CableLine Line, LineResult Result, double Project, InstallFact? Fact, double? Limit)
{
    public double? Delta => Fact?.Length - Project;
    public bool TooLong => Fact?.Length > Limit + 1e-9;
}

public sealed record DeviceFact(Device Device, string ProjectModel, InstallFact? Fact)
{
    /// <summary>Чем факт отличается от проекта; пусто — расхождений нет или факта нет.</summary>
    public string Difference => Fact switch
    {
        null => "", { Installed: false } => "не установлено", { Model.Length: > 0 } f when !f.Model.Equals(ProjectModel, StringComparison.CurrentCultureIgnoreCase) => $"другая модель: {f.Model}", _ => "",
    };
}

public static class AsBuilt
{
    /// <summary>Действующий факт элемента: с последней датой, при равных датах — записанный позже.</summary>
    public static InstallFact? Of(ProjectState s, Guid element) => s.Facts.Values.Where(f => f.ElementId == element).OrderBy(f => f.Date).ThenBy(f => f.RecordedAt).LastOrDefault();

    public static IReadOnlyList<LineFact> Lines(ProjectState s, ProjectResult r) =>
        [.. r.Lines.OrderBy(l => l.Line.Number).Select(l => new LineFact(l.Line, l, l.Net + l.Ends, Of(s, l.Line.Id), s.CableTypes[l.Line.CableTypeId].MaxLength))];

    public static IReadOnlyList<DeviceFact> Devices(ProjectState s) =>
        [.. s.Devices.Values.Where(d => d.IsActive()).OrderBy(d => d.Type).ThenBy(d => d.Number).Select(d => new DeviceFact(d, s.ModelOf(d)?.Title ?? "", Of(s, d.Id)))];

    public static ProjectState Confirm(ProjectState s, InstallFact f, DateOnly today)
    {
        bool line = s.Lines.ContainsKey(f.ElementId);
        if (!line && !s.Devices.ContainsKey(f.ElementId)) throw new DomainException("Элемент проекта не найден.");
        if (f.Source.Trim().Length == 0) throw new DomainException("Укажите источник подтверждения: замер, метки на кабеле, акт, фото.");
        if (f.Date > today) throw new DomainException("Дата подтверждения ещё не наступила.");
        if (line && f.Length is not > 0) throw new DomainException($"Линия {s.Lines[f.ElementId].Name}: введите уложенную длину больше нуля.");
        return s with { Facts = s.Facts.SetItem(f.Id, f) };
    }

    /// <summary>Снимает подтверждение элемента вместе с его историей.</summary>
    public static ProjectState Clear(ProjectState s, Guid element) => s with { Facts = s.Facts.RemoveRange(s.Facts.Values.Where(f => f.ElementId == element).Select(f => f.Id)) };
}
