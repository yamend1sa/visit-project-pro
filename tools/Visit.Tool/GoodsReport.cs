using Visit.Core;
using Visit.Infrastructure;

/// <summary>Отчёт о каталоге поставщика: сколько прочитано и чего в прайсе не хватает.</summary>
internal static class GoodsReport
{
    public static void Summary(GoodsCatalog c)
    {
        var models = c.Models();
        Console.WriteLine($"{c.Supplier}, {c.Date:dd.MM.yyyy}: товаров {c.Items.Count}, разделов {c.Sections.Count}, с ценой {c.Items.Count(g => g.Price is not null)}, с фото {c.Items.Count(g => g.Photo is not null)}, распродажа {c.Items.Count(g => g.Sale)}, на план {models.Count}");
        foreach (var s in c.Sections.Where(s => s.Parent is null)) Console.WriteLine($"  {s.Name}: {c.Items.Count(g => c.Path(g.Section)[0] == s.Name)}");
        foreach (var g in models.Values.GroupBy(m => m.Type).OrderBy(g => g.Key))
        {
            var need = EquipmentEditor.Required(g.Key);
            Console.WriteLine($"  {EquipmentEditor.TypeName(g.Key)}: {g.Count()}, обязательные характеристики есть у {g.Count(m => need.All(p => m[p] is not null))}{string.Concat(need.Select(p => $"; {Params.Name(p).ToLowerInvariant()} {g.Count(m => m[p] is not null)}"))}");
        }
    }

    public static void Find(string file, IEnumerable<string> queries)
    {
        using var store = new GoodsStore(file, Path.GetTempPath());
        store.Load();
        var book = new GoodsBook(store.Catalog, 0);
        foreach (string q in queries)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var found = book.Find(null, q).ToList();
            Console.WriteLine($"«{q}»: {found.Count}, {watch.ElapsedMilliseconds} мс. {string.Join(" | ", found.Take(3).Select(g => g.Name))}");
        }
    }

    public static void Models(string file, DeviceType type)
    {
        using var store = new GoodsStore(file, Path.GetTempPath());
        store.Load();
        var models = store.Catalog.Models();
        foreach (var g in store.Catalog.Items.Where(g => models.GetValueOrDefault(g.Article)?.Type == type))
        {
            var m = models[g.Article];
            Console.WriteLine($"{g.Article}\t{m.Title} | {m.Note}\t{string.Join(" ", m.Specs.Where(s => s.Key != Param.PurchasePrice).Select(s => $"{s.Key}={s.Value.Text ?? s.Value.Value?.ToString("0.###")}{(s.Value.Source.Contains("комбинир") ? "*" : "")}"))}");
        }
    }
}
