using System.IO;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Каталог поставщика: приходит с программой, обновляется новым прайс-листом.</summary>
public sealed partial class MainViewModel
{
    private readonly GoodsStore _supplier = new(Path.Combine(AppContext.BaseDirectory, "Suppliers", GoodsStore.FileName), Path.Combine(App.DataDir, "Suppliers"));
    private Task<(GoodsBook Book, string? Warning)> _goods = Task.FromResult((GoodsBook.Empty, (string?)null));

    /// <summary>Каталог в работе. Чтение идёт в стороне и окно не задерживает; кому каталог нужен раньше, тот его дождётся.</summary>
    public GoodsBook Goods => _goods.GetAwaiter().GetResult().Book;
    public string? GoodsWarning => _goods.GetAwaiter().GetResult().Warning;

    public void LoadGoods() => _goods = Task.Run(() => { string? warning = _supplier.Load(); return (new GoodsBook(_supplier.Catalog, _supplier.Discount), warning); });

    /// <exception cref="VisitFileException">Файл не прайс-лист поставщика; прежний каталог действует.</exception>
    public void ImportGoods(string priceList)
    {
        _supplier.Import(priceList);
        _goods = Task.FromResult((new GoodsBook(_supplier.Catalog, _supplier.Discount), (string?)null));
    }

    public void SetGoodsDiscount(decimal percent)
    {
        _supplier.SaveDiscount(percent);
        _goods = Task.FromResult((new GoodsBook(_supplier.Catalog, percent), (string?)null));
    }

    /// <summary>Инструмент, которым модель ставится на план; null — на план она не ставится.</summary>
    public static Tool? ToolFor(EquipmentModel? m) => m is not null && Enum.TryParse<Tool>(m.Type.ToString(), out var t) ? t : null;

    /// <summary>Готовит модель к установке: дальше нужен щелчок по плану.</summary>
    public void StartPlacing(EquipmentModel m)
    {
        if (ToolFor(m) is not { } tool) return;
        View = CenterView.Plan;
        LastModels[m.Type] = m;
        Tool = tool;
        Status = Tr.F($"{m.Title}: щёлкните место установки. Esc — закончить.");
    }

    public byte[]? GoodsPhoto(Goods g) => _supplier.Photo(g.Photo);

    /// <summary>Фотография модели как вложение проекта: из каталога поставщика или из своего. null — фотографии нет.</summary>
    public Attachment? Photo(EquipmentModel m)
    {
        if (Goods.Of(m.Id) is not { } g) return Catalog.Photo(m);
        return GoodsPhoto(g) is { } data ? new(Guid.NewGuid(), g.Photo!, VisitFile.Hash(data), data.LongLength) { Data = data } : null;
    }

    /// <summary>Загруженные прайсы вместе с каталогом поставщика. Каталог ведётся отдельно и в общий список не записывается.</summary>
    public PriceBook PriceBook => Prices.Book with { Items = [.. Prices.Book.Items, .. Goods.Offers] };
}
