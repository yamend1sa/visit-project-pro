using System.Collections.Immutable;
using System.Globalization;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Итог варианта сметы на момент сохранения.</summary>
public sealed record SavedEstimate(Guid Id, string Name, decimal Total);

/// <summary>Итоги на момент сохранения. По ним при открытии видно, что новая версия программы считает иначе.</summary>
/// <param name="Calculation">Версия правил расчёта, см. <see cref="Calculator.Version"/>.</param>
public sealed record SavedTotals(int Calculation, double Net, double Total, double Trays, ImmutableArray<SavedEstimate> Estimates)
{
    /// <summary>Null — проект пока нельзя рассчитать. Сохранению это не мешает.</summary>
    public static SavedTotals? Of(ProjectState s)
    {
        try
        {
            var r = Calculator.Calculate(s);
            var estimates = ImmutableArray<SavedEstimate>.Empty;
            if (!s.Estimates.IsEmpty)
            {
                var (materials, cutting) = (Materials.Calculate(s, r), Cutting.Plan(s, r));
                estimates = [.. s.Estimates.Values.OrderBy(v => v.Order).Select(v => new SavedEstimate(v.Id, v.Name, Estimator.Calculate(s, r, materials, cutting, v).Finance.Total))];
            }
            return new(Calculator.Version, Math.Round(r.Net, 3), Math.Round(r.Total, 3), Math.Round(r.TrayLength, 3), estimates);
        }
        catch (Exception e) when (e is DomainException or InvalidOperationException or KeyNotFoundException or ArithmeticException) { return null; }
    }

    /// <summary>Сообщение «было → стало», если файл рассчитан по другим правилам и итоги разошлись.</summary>
    public static string? Changes(SavedTotals? saved, ProjectState s)
    {
        // Файлы версий 0.2–0.9 итогов не содержат, но посчитаны по правилам версии 1.
        if ((saved?.Calculation ?? 1) == Calculator.Version) return null;
        if (saved is null) return "Правила расчёта в этой версии программы изменены, а прежние итоги в файл не записаны. Сверьте метраж и сметы с выпущенными документами.";
        if (Of(s) is not { } now) return null;
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var list = new List<string>();
        void Length(string name, double was, double become) { if (Math.Abs(was - become) >= 0.01) list.Add(string.Create(ru, $"{name}: было {was:N2} м → стало {become:N2} м")); }
        Length("Кабель без запаса", saved.Net, now.Net);
        Length("Кабель с запасом", saved.Total, now.Total);
        Length("Лотки", saved.Trays, now.Trays);
        foreach (var was in saved.Estimates)
            if (now.Estimates.FirstOrDefault(x => x.Id == was.Id) is { } become && become.Total != was.Total)
                list.Add(string.Create(ru, $"Смета «{was.Name}»: было {was.Total:N2} ₸ → стало {become.Total:N2} ₸"));
        return list.Count == 0 ? null : $"Правила расчёта в этой версии программы изменены, итоги проекта стали другими:\n{string.Join("\n", list)}\n\nУтверждённые редакции остались прежними. Файл не изменён, пока вы его не сохраните.";
    }
}
