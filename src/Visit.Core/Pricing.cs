using System.Globalization;
using System.Text.Json.Serialization;

namespace Visit.Core;

/// <summary>Предложение поставщика. Новая цена добавляется, прежняя остаётся в истории.</summary>
/// <param name="AnalogOf">Артикул, который заменяет эта позиция.</param>
public sealed record SupplierItem(Guid Id, string Supplier, string Brand, string Article, string Name, string Unit, decimal? Wholesale, decimal? Dealer, string Currency,
    string Availability, DateOnly PriceDate, DateOnly? CheckedAt, string AnalogOf, string Source)
{
    /// <summary>Название для строки сметы: бренд и артикул добавляются, если их в нём ещё нет.</summary>
    [JsonIgnore] public string Title => string.Join(' ', new[] { Name, Brand, Article }.Where((t, i) => t.Length > 0 && (i == 0 || !Name.Contains(t, StringComparison.OrdinalIgnoreCase))));
}

/// <summary>Курс: Units единиц валюты = Value тенге, либо при Inverse Units тенге = Value единиц валюты.</summary>
public sealed record CurrencyRate(Guid Id, string Currency, DateOnly Date, decimal Value, decimal Units, bool Inverse, string Source)
{
    public decimal TengePerUnit => Inverse ? Units / Value : Value / Units;
    public string Text => Inverse ? $"{Units:0.####} ₸ = {Value:0.######} {Currency}" : $"{Units:0.####} {Currency} = {Value:0.####} ₸";
}

/// <summary>Прайсы и курсы этого компьютера. В проект попадают только выбранные снимки цен.</summary>
public sealed record PriceBook(IReadOnlyList<SupplierItem> Items, IReadOnlyList<CurrencyRate> Rates)
{
    public static readonly PriceBook Empty = new([], []);

    /// <summary>Действующие предложения: последние по дате у каждого поставщика. Разные строки одного прайса с одним артикулом остаются все.</summary>
    public IReadOnlyList<SupplierItem> Current => [.. Items.GroupBy(Identity).SelectMany(g => { var last = g.Max(x => x.PriceDate); return g.Where(x => x.PriceDate == last); })];
    public IReadOnlyList<SupplierItem> History(SupplierItem x) => [.. Items.Where(i => Identity(i) == Identity(x)).OrderByDescending(i => i.PriceDate)];

    private static (string, string, string) Identity(SupplierItem x) => (Pricing.Norm(x.Supplier), Pricing.Norm(x.Brand), Pricing.Norm(x.Article.Length > 0 ? x.Article : x.Name));

    /// <summary>Последний курс не позже даты; null — курса нет.</summary>
    public CurrencyRate? RateOn(string currency, DateOnly date) => Rates.Where(r => r.Currency == currency && r.Date <= date).OrderByDescending(r => r.Date).FirstOrDefault();

    /// <summary>Загрузка прайса заменяет строки того же поставщика за ту же дату и сохраняет прежние даты.</summary>
    public PriceBook Import(IReadOnlyList<SupplierItem> items)
    {
        var same = items.Select(i => (Pricing.Norm(i.Supplier), i.PriceDate)).ToHashSet();
        return this with { Items = [.. Items.Where(i => !same.Contains((Pricing.Norm(i.Supplier), i.PriceDate))), .. items] };
    }

    public PriceBook Import(IReadOnlyList<CurrencyRate> rates)
    {
        var same = rates.Select(r => (r.Currency, r.Date)).ToHashSet();
        return this with { Rates = [.. Rates.Where(r => !same.Contains((r.Currency, r.Date))), .. rates] };
    }
}

public enum PriceField { Brand, Article, Name, Unit, Wholesale, Dealer, Currency, Availability, PriceDate, CheckedAt, AnalogOf }

/// <summary>Строка прайса в предварительном просмотре.</summary>
/// <param name="Problem">Почему строка не загрузится.</param>
/// <param name="Warning">На что обратить внимание: строка загрузится.</param>
public sealed record PriceLine(int Number, SupplierItem? Item, string? Problem, string? Warning)
{
    public string State => Problem is not null ? $"НЕ загрузится: {Problem}" : Warning is not null ? $"проверьте: {Warning}" : "загрузится";
}

/// <summary>Позиция проекта, которой нужна цена.</summary>
public sealed record PriceTarget(string Key, string Title, string Brand, string Article, decimal? Current);

/// <param name="Tenge">Цена в тенге; null — нет курса.</param>
public sealed record PriceOffer(SupplierItem Item, decimal? Price, CurrencyRate? Rate, decimal? Tenge, bool Analog);

/// <param name="Auto">Единственное точное совпадение; null — нужен выбор инженера.</param>
public sealed record PriceMatch(PriceTarget Target, IReadOnlyList<PriceOffer> Offers, PriceOffer? Auto)
{
    public string State => Offers.Count == 0 ? "нет в прайсах" : Auto is not null ? "найдено" : Offers.All(o => o.Analog) ? "только аналоги" : "нужен выбор";
}

/// <summary>Импорт прайсов, сравнение поставщиков и перенос цены в смету.</summary>
public static class Pricing
{
    public const string Tenge = "KZT";

    public static readonly IReadOnlyList<(PriceField Field, string Name, string[] Synonyms)> Fields =
    [
        (PriceField.Brand, "Производитель", ["производитель", "бренд", "марка", "вендор"]), (PriceField.Article, "Артикул", ["артикул", "код производителя", "part number", "модель", "код", "sku"]),
        (PriceField.Name, "Наименование", ["наименование", "название", "товар", "номенклатура", "описание"]), (PriceField.Unit, "Единица", ["ед.", "ед", "единица", "ед. изм.", "ед.изм."]),
        (PriceField.Wholesale, "Оптовая цена", ["оптовая цена", "опт", "цена опт", "цена", "прайс", "цена, ₸"]), (PriceField.Dealer, "Дилерская цена", ["дилерская цена", "дилер", "цена дилер", "дилерская"]),
        (PriceField.Currency, "Валюта", ["валюта"]), (PriceField.Availability, "Наличие", ["наличие", "остаток", "склад", "в наличии"]), (PriceField.PriceDate, "Дата цены", ["дата цены", "дата", "дата прайса"]),
        (PriceField.CheckedAt, "Наличие проверено", ["наличие проверено", "дата проверки", "проверено", "дата проверки наличия"]), (PriceField.AnalogOf, "Аналог для", ["аналог для", "аналог", "замена для"]),
    ];

    public static string Norm(string? t) => string.Join(' ', (t ?? "").Trim().ToLowerInvariant().Replace('ё', 'е').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    /// <summary>Артикул сравнивается без пробелов и дефисов.</summary>
    private static string Code(string? t) => new([.. Norm(t).Where(char.IsLetterOrDigit)]);

    /// <summary>Строка заголовков и предполагаемое соответствие столбцов.</summary>
    public static (int Header, Dictionary<PriceField, int> Map) Guess(IReadOnlyList<IReadOnlyList<string>> sheet)
    {
        int best = -1;
        Dictionary<PriceField, int> map = [];
        for (int i = 0; i < Math.Min(20, sheet.Count); i++)
        {
            var found = new Dictionary<PriceField, int>();
            foreach (var (field, name, synonyms) in Fields)
                for (int rank = 0; rank < synonyms.Length && !found.ContainsKey(field); rank++)
                    for (int c = 0; c < sheet[i].Count; c++)
                        if (Norm(sheet[i][c]) == synonyms[rank] && !found.ContainsValue(c)) { found[field] = c; break; }
            if (found.Count > map.Count) (best, map) = (i, found);
        }
        return (best, map);
    }

    public static bool TryNumber(string text, out decimal v) =>
        decimal.TryParse(Numbers.Plain(text), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out v);

    /// <summary>Дата текстом «22.12.2026» или числом Excel.</summary>
    public static bool TryDate(string text, out DateOnly d)
    {
        if (DateOnly.TryParseExact(text.Trim().Split(' ')[0], ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return true;
        if (!TryNumber(text, out var n) || n is < 20000 or > 80000) return false;
        d = DateOnly.FromDateTime(DateTime.FromOADate((double)n));
        return true;
    }

    private static string Currency(string text) => Norm(text) switch { "" or "₸" or "тг" or "тенге" or "kzt" => Tenge, "$" or "usd" or "доллар" => "USD", "€" or "eur" or "евро" => "EUR", "₽" or "руб" or "rub" => "RUB", "¥" or "cny" or "юань" => "CNY", var x => x.ToUpperInvariant() };

    /// <summary>Разбирает прайс без записи. Строки с ошибкой видны и не загружаются.</summary>
    public static IReadOnlyList<PriceLine> Preview(IReadOnlyList<IReadOnlyList<string>> sheet, int header, IReadOnlyDictionary<PriceField, int> map, string supplier, string currency, DateOnly date, string source)
    {
        if (supplier.Trim().Length == 0) throw new DomainException("Укажите поставщика.");
        if (!map.ContainsKey(PriceField.Article) && !map.ContainsKey(PriceField.Name)) throw new DomainException("Выберите столбец артикула или наименования.");
        if (!map.ContainsKey(PriceField.Wholesale) && !map.ContainsKey(PriceField.Dealer)) throw new DomainException("Выберите столбец оптовой или дилерской цены.");
        if (map.Values.Distinct().Count() != map.Count) throw new DomainException("Один столбец выбран для двух полей.");
        var lines = new List<PriceLine>();
        for (int i = header + 1; i < sheet.Count; i++)
        {
            if (sheet[i].All(string.IsNullOrWhiteSpace)) continue;
            string Cell(PriceField f) => map.TryGetValue(f, out int c) && c < sheet[i].Count ? sheet[i][c].Trim() : "";
            var errors = new List<string>();
            decimal? Price(PriceField f)
            {
                if (Cell(f).Length == 0) return null;
                if (TryNumber(Cell(f), out var v) && v > 0) return v;
                errors.Add($"«{Cell(f)}» — не цена");
                return null;
            }
            DateOnly? Date(PriceField f)
            {
                if (Cell(f).Length == 0) return null;
                if (TryDate(Cell(f), out var d)) return d;
                errors.Add($"«{Cell(f)}» — не дата");
                return null;
            }
            decimal? wholesale = Price(PriceField.Wholesale), dealer = Price(PriceField.Dealer);
            DateOnly? day = Date(PriceField.PriceDate), check = Date(PriceField.CheckedAt);
            if (Cell(PriceField.Article).Length == 0 && Cell(PriceField.Name).Length == 0) errors.Add("нет артикула и наименования");
            if (wholesale is null && dealer is null && errors.Count == 0) errors.Add("нет цены");
            var item = new SupplierItem(Guid.NewGuid(), supplier.Trim(), Cell(PriceField.Brand), Cell(PriceField.Article), Cell(PriceField.Name), Cell(PriceField.Unit) is { Length: > 0 } u ? u : "шт", wholesale, dealer,
                Currency(Cell(PriceField.Currency) is { Length: > 0 } own ? own : currency), Cell(PriceField.Availability), day ?? date, check, Cell(PriceField.AnalogOf), source);
            lines.Add(new(i + 1, errors.Count == 0 ? item : null, errors.Count == 0 ? null : string.Join("; ", errors), null));
        }
        // Повтор артикула не выбирается молча: обе строки загрузятся, но цену для сметы укажет инженер.
        var twice = lines.Where(l => l.Item is { Article.Length: > 0 }).GroupBy(l => (Norm(l.Item!.Brand), Code(l.Item.Article), l.Item.PriceDate)).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        return [.. lines.Select(l => twice.Contains(l) ? l with { Warning = "артикул повторяется, цену выберете при переносе в смету" } : l)];
    }

    /// <summary>Курсы из таблицы со столбцами «Валюта», «Дата», «Курс», необязательно «Единиц» и «Направление» («₸ за валюту» или «валюта за ₸»).</summary>
    public static IReadOnlyList<CurrencyRate> ParseRates(IReadOnlyList<IReadOnlyList<string>> sheet, string source)
    {
        int head = Enumerable.Range(0, Math.Min(20, sheet.Count)).FirstOrDefault(i => sheet[i].Any(c => Norm(c) == "валюта") && sheet[i].Any(c => Norm(c) == "курс"), -1);
        if (head < 0) throw new DomainException("Не найдены заголовки «Валюта», «Дата», «Курс».");
        int At(string name) => Enumerable.Range(0, sheet[head].Count).FirstOrDefault(c => Norm(sheet[head][c]) == name, -1);
        int cur = At("валюта"), day = At("дата"), rate = At("курс"), units = At("единиц"), way = At("направление");
        if (day < 0) throw new DomainException("Не найден столбец «Дата».");
        var list = new List<CurrencyRate>();
        for (int i = head + 1; i < sheet.Count; i++)
        {
            string Cell(int c) => c >= 0 && c < sheet[i].Count ? sheet[i][c].Trim() : "";
            if (sheet[i].All(string.IsNullOrWhiteSpace)) continue;
            decimal count = 1;
            if (Cell(cur).Length == 0 || !TryDate(Cell(day), out var d) || !TryNumber(Cell(rate), out var v) || v <= 0 || Cell(units).Length > 0 && (!TryNumber(Cell(units), out count) || count <= 0))
                throw new DomainException($"Курсы не загружены: проверьте строку {i + 1}.");
            bool? inverse = Norm(Cell(way)) switch { "" or "₸ за валюту" or "тенге за валюту" => false, "валюта за ₸" or "валюта за тенге" => true, _ => null };
            if (inverse is null) throw new DomainException($"Курсы не загружены: в строке {i + 1} направление «{Cell(way)}» не распознано.");
            list.Add(new(Guid.NewGuid(), Currency(Cell(cur)), d, v, count, inverse.Value, source));
        }
        return list;
    }

    /// <summary>Позиции проекта, для которых в смете нужна закупочная цена.</summary>
    public static IReadOnlyList<PriceTarget> Targets(ProjectState s, EstimateVariant v)
    {
        var models = s.Models.Values.Concat(v.Substitutions.Select(x => x.Model)).DistinctBy(m => m.Id).ToDictionary(m => m.Id);
        return [.. Estimator.Calculate(s, v).Rows.Where(r => r.PriceKey is not null).GroupBy(r => r.PriceKey!).Select(g =>
        {
            var r = g.First();
            if (g.Key.StartsWith("model:") && Guid.TryParse(g.Key[6..], out var id) && models.TryGetValue(id, out var m)) return new PriceTarget(g.Key, r.Name, m.Brand, m.Name, r.Cost);
            return new PriceTarget(g.Key, r.Name, "", r.Name.StartsWith("Кабель ") && g.Key.StartsWith("cable:") ? r.Name[7..] : r.Name, r.Cost);
        })];
    }

    public static PriceOffer Offer(PriceBook book, SupplierItem x, bool dealer, DateOnly today, bool analog = false)
    {
        decimal? price = dealer ? x.Dealer ?? x.Wholesale : x.Wholesale ?? x.Dealer;
        if (x.Currency == Tenge) return new(x, price, null, price, analog);
        var rate = book.RateOn(x.Currency, today);
        return new(x, price, rate, rate is null || price is null ? null : Money.Round(price.Value * rate.TengePerUnit), analog);
    }

    /// <summary>Ищет предложения по производителю и артикулу. Проект не меняется.</summary>
    public static IReadOnlyList<PriceMatch> Match(PriceBook book, IReadOnlyList<PriceTarget> targets, bool dealer, DateOnly today)
    {
        var current = book.Current;
        return [.. targets.Select(t =>
        {
            bool Same(string brand) => t.Brand.Length == 0 || brand.Length == 0 || Norm(brand) == Norm(t.Brand);
            string code = Code(t.Article);
            bool Exact(SupplierItem x) => Same(x.Brand) && (Code(x.Article) == code || x.Article.Length == 0 && Code(x.Name) is var n && (n == code || n == Code($"{t.Brand}{t.Article}")));
            var offers = current.Where(x => code.Length > 0 && Exact(x)).Select(x => Offer(book, x, dealer, today))
                .Concat(current.Where(x => code.Length > 0 && x.AnalogOf.Length > 0 && Code(x.AnalogOf) == code && !Exact(x)).Select(x => Offer(book, x, dealer, today, true)))
                .OrderBy(o => o.Analog).ThenBy(o => o.Tenge ?? decimal.MaxValue).ToList();
            var exact = offers.Where(o => !o.Analog).ToList();
            return new PriceMatch(t, offers, exact is [{ Tenge: not null } only] ? only : null);
        })];
    }

    public static PriceSnapshot Snapshot(PriceTarget t, PriceOffer o)
    {
        if (o.Tenge is not { } cost) throw new DomainException($"«{t.Title}»: нет курса {o.Item.Currency}. Введите курс с датой.");
        string rate = o.Rate is null ? "" : $", {o.Price:0.####} {o.Item.Currency} по курсу {o.Rate.Text} от {o.Rate.Date:dd.MM.yyyy}";
        return new(t.Key, cost, null, o.Item.Supplier, o.Item.Currency, o.Price, o.Rate?.TengePerUnit ?? 1, o.Item.PriceDate, o.Rate?.Date, o.Item.Availability, o.Item.CheckedAt,
            $"{o.Item.Supplier}, прайс от {o.Item.PriceDate:dd.MM.yyyy}{rate}{(o.Analog ? $", аналог {o.Item.Article}" : "")}");
    }
}
