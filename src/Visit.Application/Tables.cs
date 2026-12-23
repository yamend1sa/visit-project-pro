using System.Globalization;
using System.Text;
using Visit.Core;

namespace Visit.Application;

public sealed record Table(string Title, string[] Headers, IReadOnlyList<object?[]> Rows);

/// <summary>Таблицы для выгрузки. Считаются по всему проекту, а не по видимому слою или этажу.</summary>
public static class Tables
{
    public const string PortNotChosen = "не выбран";

    /// <summary>Порт на конце линии. У линии, которая не относится к сети, порта нет.</summary>
    public static string PortText(ProjectState s, NetworkMap net, CableLine l, bool from) => !s.CableTypes[l.CableTypeId].IsNetwork ? "—" : net.PortText(l, from) ?? PortNotChosen;

    /// <summary>Тип подключения и сравниваемая с пределом длина.</summary>
    public static string LimitText(ProjectState s, LineResult l) => s.CableTypes[l.Line.CableTypeId].MaxLength is { } max ? $"{l.Net + l.Ends:0.##} из {max:0.##}" : "предел не задан";

    public static Table Journal(ProjectState s, ProjectResult r, NetworkMap net) => new("Кабельный журнал",
        ["Линия", "Система", "Начало", "Порт начала", "Конец", "Порт конца", "Кабель", "По плану, м", "По высоте, м", "Чистая, м", "Процент, м", "Концы, м", "Свой запас, м", "Итого, м", "Для предела, м", "Предел, м", "Источник предела", "Замечание"],
        [.. r.Lines.Select(l => new object?[] { l.Line.Name, Systems.Name(Systems.Of(s, l.Line)), l.From, PortText(s, net, l.Line, true), l.To, PortText(s, net, l.Line, false), l.Cable,
            l.Run, l.Vertical, l.Net, l.PercentSlack, l.Ends, l.Individual, l.Total, l.Net + l.Ends, s.CableTypes[l.Line.CableTypeId].MaxLength, s.CableTypes[l.Line.CableTypeId].LimitSource ?? "", l.Warning ?? (l.Preliminary ? "Масштаб не подтверждён" : "") })]);

    public static Table Trays(ProjectResult r) => new("Лотки",
        ["Участок", "Этаж", "Тип", "Длина, м", "Кабелей", "Заполнение, %", "Предел, %", "Нужное сечение, мм²", "Линии"],
        [.. r.Trays.Select(t => new object?[] { t.Name, t.Floor, t.Type?.Name ?? "не задан", t.Length, t.Cables.Count, t.Fill, t.Type?.FillLimit, t.Required, string.Join(", ", t.Cables) })]);

    public static Table MaterialList(IReadOnlyList<MaterialRow> m) => new("Материалы",
        ["Система", "Наименование", "Ед.", "Основание", "По расчёту", "Поправка", "Итого", "Примечание"],
        [.. m.Select(x => new object?[] { x.System, x.Name, x.Unit, x.Basis, x.Calculated, x.Adjustment, x.Total, (x.NeedsReview ? "Проверьте поправку. " : "") + x.Note })]);

    public static Table Cutting(IReadOnlyList<(CableType Cable, CutPlan Plan)> cuts) => new("Раскрой",
        ["Кабель", "Источник", "Длина, м", "Линии", "Расход, м", "Остаток, м", "Стоимость остатка, ₸"],
        [.. cuts.SelectMany(c => c.Plan.Sources.Select(x => new object?[] { c.Cable.Name, x.Name, x.Length, string.Join(", ", x.Lines.Select(l => $"{l.Name} ({l.Length:0.00})")),
                x.Lines.Sum(l => l.Length), x.Remainder, x.Price > 0 ? x.RemainderCost : null })
            .Concat(c.Plan.Unplaced.Select(u => new object?[] { c.Cable.Name, "НЕ РАЗМЕЩЕНА", u.Line.Length, u.Line.Name, null, null, null })))]);

    public static Table Issues(IReadOnlyList<Issue> issues) => new("Замечания",
        ["Важность", "Объект", "Причина", "Факт", "Предел", "Решение", "Источник правила"],
        [.. issues.Select(i => new object?[] { i.SeverityName, i.Object, i.Reason, i.Fact, i.Limit, i.Decision, i.Source })]);

    /// <summary>Внутренняя таблица сметы: содержит закупку и наценку.</summary>
    public static Table Estimate(EstimateResult? e) => new("Внутренняя смета",
        ["Система", "Раздел", "Наименование", "Условия", "Кол-во", "Ед.", "По проекту", "Цена, ₸", "Сумма, ₸", "Закупка, ₸", "Себестоимость, ₸", "Наценка, %", "Коэффициент", "Скидка, %", "Поставщик", "Основание", "Замечание"],
        [.. (e?.Rows ?? []).Select(r => new object?[] { r.System, ClientOffer.SectionName(r.Section), r.Name, r.Reasons, r.Quantity, r.Unit, r.ProjectQuantity, r.Price, r.Amount, r.Cost, r.CostTotal, r.Markup, r.Factor, r.Discount, r.Supplier, r.Basis, r.Problem ?? "" })]);

    public static Table Purchases(EstimateResult? e) => new("Закупка",
        ["Поставщик", "Наименование", "Купить", "Ед.", "Цена, ₸", "Сумма, ₸", "Останется", "Стоимость остатка, ₸", "Примечание"],
        [.. (e?.Purchases ?? []).Select(p => new object?[] { p.Supplier, p.Name, p.Quantity, p.Unit, p.Price, p.Cost, p.Remainder, p.RemainderCost, p.Note })]);

    public static Table Equipment(ProjectState s) => new("Оборудование",
        ["Идентификатор", "Тип", "Название", "Модель", "Этаж", "Место", "Источник поставки", "Состояние", "Работа", "Признаки", "Сеть", "IP-адрес", "Заменяет"],
        [.. s.Devices.Values.OrderBy(d => d.Type).ThenBy(d => d.Number).Select(d => new object?[] { d.Info.ExternalId ?? "", EquipmentEditor.TypeName(d.Type), d.Name, s.ModelOf(d)?.Title ?? "не выбрана", s.FloorTitle(d.FloorId), d.Info.Place,
            Statuses.Name(d.Info.Supply), Statuses.Name(d.Info.Condition), Statuses.Name(d.Info.Work), string.Join(", ", Statuses.Marks(d.Info).Select(m => m.Text)), NetworkMap.NetworkOf(s, d)?.Name ?? "", d.Info.Ip ?? "",
            d.Info.ReplacesId is { } old && s.Devices.TryGetValue(old, out var o) ? o.Name : "" })]);

    public static Table Need(ProjectState s) => new("Потребность в оборудовании",
        ["Тип", "Модель", "Всего", "Уже на объекте", "От заказчика", "У исполнителя", "Купить", "Снять", "Закупочная цена, ₸", "Закупка, ₸"],
        [.. EquipmentEditor.Need(s).Select(r => new object?[] { r.Type, r.Model, r.Total, r.Existing, r.Customer, r.Contractor, r.Buy, r.Removed, r.Price, r.Cost })]);

    public static Table Ports(ProjectState s, NetworkMap net) => new("Порты",
        ["Оборудование", "Порт", "Вид", "Скорость, Мбит/с", "Состояние", "Подключено", "Нагрузка PoE, Вт", "Предел порта, Вт"],
        [.. s.Devices.Values.Where(d => d.IsActive() && (NetworkMap.CanFeed(d.Type) || NetworkMap.IsPassive(d.Type) || d.Type == DeviceType.Server)).OrderBy(d => d.Type).ThenBy(d => d.Number).SelectMany(net.Table)
            .Select(p => new object?[] { p.Owner.Name, p.Port.Ref.Number, p.KindName, p.Port.Mbps, p.StateName, p.With, p.DemandUnknown ? "неизвестна" : p.DemandW, p.Port.PoeW })]);

    /// <summary>Потоки и итоги хранилищ. Объёмы в ГБ, 1 ГБ = 10⁹ байт.</summary>
    public static Table Video(ProjectState s) => new("Архив",
        ["Регистратор", "Поток", "Битрейт, Мбит/с", "Кодек", "Разрешение", "К/с", "Запись", "Доля активности, %", "Часов в неделю", "Срок, сут.", "Объём, ГБ", "Из них при постоянной записи, ГБ"],
        [.. Archive.Recorders(s).Select(d => Archive.Calculate(s, d)).SelectMany(a => a.Streams.Select(v => new object?[] { a.Recorder.Name, v.Stream.Name, v.Stream.BitsPerSecond / 1e6, Archive.CodecName(v.Stream.Codec),
                v.Stream.Width is { } w ? $"{w} × {v.Stream.Height}" : "", v.Stream.Fps, v.Stream.OnMotion ? "по движению" : "постоянно", v.Share * 100, v.SecondsPerWeek / 3600, a.Days, v.Bytes / Archive.Gb, v.Always / Archive.Gb })
            .Append([a.Recorder.Name, "ИТОГО с накладными и запасом", null, null, null, null, null, null, null, a.Days, a.Need / Archive.Gb, null]))]);

    public static Table RackLayout(ProjectState s, Device cabinet) => new($"Шкаф {cabinet.Name}",
        ["Юниты", "Сторона", "Оборудование", "Модель", "Высота, U", "Глубина, мм", "Масса, кг", "Потребление, Вт", "Тепло, Вт"],
        [.. Rack.Items(s, cabinet.Id).Select(x => new object?[] { x.From is { } f ? x.Units > 1 ? $"{f}–{x.To}" : $"{f}" : "не размещено", x.Rear ? "сзади" : "спереди", x.Device.Name, x.Model?.Title ?? "не выбрана",
            x.Units, x.Model?[Param.DepthMm], x.Model?[Param.MassKg], x.Model?[Param.MainsW], x.Model?[Param.HeatW] })]);

    /// <summary>CSV для Excel с русскими настройками: UTF-8 с BOM, точка с запятой, десятичная запятая.</summary>
    public static byte[] ToCsv(Table t)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var text = new StringBuilder();
        void Line(IEnumerable<object?> cells) => text.AppendJoin(';', cells.Select(Cell)).Append("\r\n");
        Line(t.Headers);
        foreach (var r in t.Rows) Line(r);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];

        string Cell(object? v)
        {
            if (v is int n) return n.ToString(ru);
            if (v is double d) return Math.Round(d, 3).ToString("0.###", ru);
            if (v is decimal m) return Math.Round(m, 4).ToString("0.####", ru);
            string s = v?.ToString() ?? "";
            // Excel не должен выполнить имя устройства как формулу.
            if (v is string && s.Length > 0 && "=+-@\t".Contains(s[0])) s = "'" + s;
            return s.AsSpan().IndexOfAny("\";\r\n") >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
        }
    }
}
