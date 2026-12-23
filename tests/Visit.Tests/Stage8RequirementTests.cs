using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Пробелы, найденные сверкой ТЗ с программой (п. 28.1).</summary>
public sealed class Stage8RequirementTests
{
    [Fact]
    public void Requirement_10_1_new_estimate_starts_with_70_30_and_old_ones_keep_their_schedule()
    {
        var s = CrmSamples.TenMetres();
        (s, var id) = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template());
        Assert.Equal([("Аванс", 70m), ("После сдачи работ", 30m)], s.Estimates[id].Settings.Payments.Select(p => (p.Name, p.Percent)));
        s = s.Update(id, v => v with { Settings = v.Settings with { Payments = [new("Оплата", 100)] } });
        // Вариант из варианта берёт график исходного, а не начальный.
        (s, var copy) = EstimateEditor.Create(s, "Эконом", s.Estimates[id]);
        Assert.Equal(100, Assert.Single(s.Estimates[copy].Settings.Payments).Percent);
        // В вариантах прежних файлов без графика он сам не появляется.
        Assert.True(new EstimateSettings().Payments.IsEmpty);
    }
}
