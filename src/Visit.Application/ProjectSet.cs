using Visit.Core;

namespace Visit.Application;

/// <summary>Кому выпускается комплект. Состав и разрешённые сведения различаются.</summary>
public enum Audience { Customer, Engineer, Installer }

public enum SetDocument { Title, Note, Plans, Routes, Network, Ports, Cabinets, Journal, Addresses, Specification, Works, Estimate, Offer, Act, FactJournal, FactEquipment, FactPlans }

/// <summary>Сведения для титульного листа, штампа и акта, которых нет в проекте.</summary>
/// <param name="Contract">Номер и дата договора; пусто — в акте остаётся место для записи.</param>
public sealed record SetInfo(DateOnly Date, string Edition, string Fingerprint, bool Draft, byte[]? Logo, string Author = "", string Checker = "", string Approver = "", string Contract = "", SheetFormat? Format = null, double? Scale = null);

/// <summary>Документ комплекта: либо текст и таблицы, либо листы чертежей.</summary>
public sealed record SetPart(SetDocument Document, string Name, Report? Report, IReadOnlyList<Sheet> Sheets);

/// <summary>Комплект § 20 ТЗ. Все документы собираются из одного состояния проекта и одной редакции сметы.</summary>
public static class ProjectSet
{
    public static string AudienceName(Audience a) => a switch { Audience.Customer => "Для заказчика", Audience.Engineer => "Для инженера", _ => "Для монтажника" };

    public static string Name(SetDocument d) => d switch
    {
        SetDocument.Title => "Титульный лист", SetDocument.Note => "Пояснительная записка", SetDocument.Plans => "Поэтажные планы", SetDocument.Routes => "Схемы оборудования и трасс",
        SetDocument.Network => "Структурная схема сети", SetDocument.Ports => "Коммутация портов", SetDocument.Cabinets => "Сборка шкафа", SetDocument.Journal => "Кабельный журнал",
        SetDocument.Addresses => "IP-адреса", SetDocument.Specification => "Спецификация", SetDocument.Works => "Ведомость объёмов работ", SetDocument.Estimate => "Смета",
        SetDocument.Offer => "Коммерческое предложение", SetDocument.Act => "Акт выполненных работ", SetDocument.FactJournal => "Исполнительный кабельный журнал",
        SetDocument.FactEquipment => "Исполнительная ведомость оборудования", _ => "Исполнительные схемы",
    };

    public static bool IsDrawing(SetDocument d) => d is SetDocument.Plans or SetDocument.Routes or SetDocument.Network or SetDocument.Cabinets or SetDocument.FactPlans;
    /// <summary>Таблицы выпускаются в Excel, остальные тексты — в PDF и Word.</summary>
    public static bool IsTable(SetDocument d) => d is SetDocument.Ports or SetDocument.Journal or SetDocument.Addresses or SetDocument.Specification or SetDocument.Works or SetDocument.Estimate or SetDocument.FactJournal or SetDocument.FactEquipment;

    /// <summary>Что можно включить. Монтажник не получает цен.</summary>
    public static IReadOnlyList<SetDocument> Allowed(Audience a) => [.. Enum.GetValues<SetDocument>().Where(d => a != Audience.Installer || d is not (SetDocument.Estimate or SetDocument.Offer or SetDocument.Act))];

    /// <summary>Что отмечено сразу. Адреса сети заказчику передаются только по отдельному решению, исполнительные документы — после монтажа.</summary>
    public static bool Default(Audience a, SetDocument d) => d < SetDocument.FactJournal && !(a == Audience.Customer && d == SetDocument.Addresses);

    /// <param name="variant">Вариант сметы: замены моделей из него действуют и в чертежах. null — смета ещё не составлена.</param>
    /// <param name="estimate">Рассчитанная либо утверждённая смета.</param>
    /// <param name="underlay">Чтение подложки этажа.</param>
    /// <param name="skipped">Почему документ не сформирован.</param>
    public static IReadOnlyList<SetPart> Create(ProjectState project, EstimateVariant? variant, EstimateResult? estimate, Proposal p, Audience audience, IReadOnlyCollection<SetDocument> chosen, SetInfo info,
        Func<ProjectState, Guid, Underlay?> underlay, CheckReport? check, out IReadOnlyList<string> skipped)
    {
        var s = variant is null ? project : EstimateEditor.Applied(project, variant);
        var r = Calculator.Calculate(s);
        var net = new NetworkMap(s);
        var parts = new List<SetPart>();
        var missed = new List<string>();
        var documents = Allowed(audience).Where(chosen.Contains).ToList();
        bool addresses = documents.Contains(SetDocument.Addresses);
        string mark = info.Draft ? "ЧЕРНОВИК" : "", code = info.Fingerprint.Length >= 8 ? info.Fingerprint[..8].ToUpperInvariant() : info.Fingerprint, edition = $"{info.Edition}, состояние проекта {code}";
        string site = p.Object.Length > 0 ? p.Object : s.Name;
        var settings = new SheetSettings(p.Company, p.Customer, site, s.Name, edition, info.Date, info.Author, info.Checker, info.Approver, info.Draft ? "Ч" : "Р", info.Logo, mark, info.Format, info.Scale);
        var floors = s.Floors.Values.OrderBy(f => f.Elevation).ToList();
        var cabinets = s.Devices.Values.Where(d => d.Type == DeviceType.Cabinet && d.IsActive()).OrderBy(d => d.Number).ToList();
        var volumes = estimate?.Rows.Where(x => x.Section == Section.Work).ToList() ?? [];

        foreach (var d in documents)
            try
            {
                switch (d)
                {
                    case SetDocument.Title: Text(d, false, TitleBlocks()); break;
                    case SetDocument.Note: Text(d, false, Note()); break;
                    case SetDocument.Plans: Draw(d, [.. floors.Select(f => Plan(f, FloorDrawing.Plan))]); break;
                    case SetDocument.Routes: Draw(d, [.. floors.Select(f => Plan(f, FloorDrawing.Routes))]); break;
                    case SetDocument.Network: Draw(d, [(n, all) => Drawings.Network(s, net, addresses || audience == Audience.Engineer, settings, n, all)]); break;
                    case SetDocument.Cabinets:
                        if (cabinets.Count == 0) throw new DomainException("в проекте нет шкафа.");
                        // Масштаб, выбранный для планов, к шкафу не относится: у него свой ряд.
                        Draw(d, [.. cabinets.SelectMany(c => Drawings.Cabinet(s, net, c, settings with { Scale = null }))]);
                        break;
                    case SetDocument.Ports: List(d, Ports(), "в проекте нет оборудования с портами."); break;
                    case SetDocument.Journal: List(d, Journal(), "в проекте нет кабельных линий."); break;
                    case SetDocument.Addresses: List(d, Addresses(), "в проекте не заданы IP-адреса."); break;
                    case SetDocument.Specification: Text(d, false, Specification()); break;
                    case SetDocument.Works:
                        Need();
                        List(d, [Grid([new("№", 10, true), new("Система", 32), new("Наименование работ", 90), new("Ед.", 16), new("Кол-во", 20, true)],
                            volumes.Select((x, i) => new object?[] { i + 1, x.System, x.Conditions.Length > 0 ? $"{x.Name} ({x.Conditions})" : x.Name, x.Unit, Report.Quantity(x.Quantity) }))], "в смете нет работ.");
                        break;
                    case SetDocument.Estimate:
                        Need();
                        if (audience == Audience.Engineer) parts.Add(new(d, "Внутренняя смета", InternalDocument.Create(estimate!, p, info.Date, edition, info.Draft ? ["комплект выпущен как черновик"] : [], check?.Issues ?? [], [.. s.Decisions.Values]), []));
                        else Text(d, false, EstimateBlocks());
                        break;
                    case SetDocument.Offer: Need(); parts.Add(new(d, Name(d), ClientOffer.Create(estimate!, p, info.Logo, info.Date, edition, info.Draft).ToReport(), [])); break;
                    case SetDocument.Act: Need(); Text(d, false, Act()); break;
                    case SetDocument.FactJournal: List(d, FactLines(), "в проекте нет кабельных линий."); break;
                    case SetDocument.FactEquipment: List(d, FactDevices(), "в проекте нет оборудования."); break;
                    case SetDocument.FactPlans:
                        if (s.Facts.IsEmpty) throw new DomainException("фактические данные монтажа не введены.");
                        Draw(d, [.. floors.Select(f => Plan(f, FloorDrawing.AsBuilt))]);
                        break;
                }
            }
            catch (DomainException e) { missed.Add($"{Name(d)}: {e.Message}"); }
        // Сквозная нумерация листов: сначала известен состав, затем листы собираются с общим числом.
        int total = parts.Sum(x => x.Sheets.Count), at = 0;
        var result = new List<SetPart>();
        foreach (var x in parts) result.Add(x with { Sheets = [.. x.Sheets.Select(q => Numbered(q, ++at, total))] });
        skipped = missed;
        return result;

        void Need() { if (estimate is null) throw new DomainException("сначала создайте вариант сметы."); }
        Func<int, int, Sheet> Plan(Floor f, FloorDrawing kind) => (n, all) => Drawings.Floor(s, r, f.Id, kind, underlay(s, f.Id), settings, n, all);
        void Draw(SetDocument d, IReadOnlyList<Func<int, int, Sheet>> make) => parts.Add(new(d, Name(d), null, [.. make.Select(m => m(0, 0))]));
        void Text(SetDocument d, bool landscape, IReadOnlyList<ReportBlock> blocks) => parts.Add(new(d, Name(d), new(Name(d), Name(d), mark, info.Logo, landscape, blocks), []));
        void List(SetDocument d, IReadOnlyList<ReportBlock> blocks, string empty)
        {
            if (!blocks.OfType<ReportTable>().Any(t => t.Rows.Count > 0)) throw new DomainException(empty);
            Text(d, true, [new ReportHeading(Name(d)), .. Head(), .. blocks]);
        }
        IEnumerable<ReportBlock> Head()
        {
            yield return new ReportText($"Объект: {site}");
            yield return new ReportText($"{edition}, {info.Date:dd.MM.yyyy}");
        }

        IReadOnlyList<ReportBlock> TitleBlocks()
        {
            var list = new List<ReportBlock> { new ReportText(p.Company, true) };
            string requisites = string.Join(", ", new[] { p.Bin.Length > 0 ? $"БИН {p.Bin}" : "", p.Address, p.Phone, p.Email }.Where(t => t.Length > 0));
            if (requisites.Length > 0) list.Add(new ReportText(requisites));
            list.Add(new ReportHeading(documents.Exists(x => x >= SetDocument.FactJournal) && !documents.Exists(x => x is not SetDocument.Title and < SetDocument.FactJournal) ? "Исполнительная документация" : "Проектная документация. Слаботочные системы"));
            list.Add(new ReportText($"Объект: {site}", true));
            if (p.Customer.Length > 0) list.Add(new ReportText($"Заказчик: {p.Customer}"));
            list.Add(new ReportText($"Проект: {s.Name}"));
            list.Add(new ReportText(edition));
            list.Add(new ReportText($"Дата выпуска: {info.Date:dd.MM.yyyy}"));
            list.Add(new ReportText($"Комплект: {AudienceName(audience).ToLowerInvariant()}"));
            list.Add(new ReportHeading("Состав комплекта"));
            list.Add(Grid([new("№", 12, true), new("Документ", 130)], documents.Select((x, i) => new object?[] { i + 1, Name(x) })));
            foreach (var (role, person) in new[] { ("Разработал", info.Author), ("Проверил", info.Checker), ("Утвердил", info.Approver) }) list.Add(new ReportText($"{role}: {(person.Length > 0 ? person : "____________________")}   подпись ____________   дата ____________"));
            return list;
        }

        IReadOnlyList<ReportBlock> Note()
        {
            var active = s.Devices.Values.Where(d => d.IsActive()).ToList();
            var list = new List<ReportBlock> { new ReportHeading("Пояснительная записка") };
            list.AddRange(Head());
            list.Add(new ReportHeading("1. Общие сведения"));
            list.Add(new ReportText($"Этажей в проекте: {floors.Count} ({string.Join(", ", floors.Select(f => s.FloorTitle(f.Id)))}). Системы: {string.Join(", ", active.Select(d => Systems.Name(d.System)).Distinct().Order(StringComparer.CurrentCulture))}."));
            list.Add(new ReportHeading("2. Оборудование"));
            list.Add(Grid([new("Система", 60), new("Тип", 60), new("Количество", 26, true)], active.GroupBy(d => (Systems.Name(d.System), Type: EquipmentEditor.TypeName(d.Type))).OrderBy(g => g.Key.Item1, StringComparer.CurrentCulture).ThenBy(g => g.Key.Type, StringComparer.CurrentCulture).Select(g => new object?[] { g.Key.Item1, g.Key.Type, g.Count() })));
            var recorders = Archive.Recorders(s).Select(d => Archive.Calculate(s, d)).Where(a => a.Streams.Count > 0).ToList();
            if (recorders.Count > 0)
            {
                list.Add(new ReportHeading("3. Видеоархив"));
                foreach (var a in recorders) list.Add(new ReportText($"{a.Recorder.Name}: потоков {a.Streams.Count}, срок хранения {a.Days:0.##} сут., требуемый объём {(a.Missing.Count > 0 ? $"не рассчитан, не хватает данных: {string.Join(", ", a.Missing)}" : $"{Archive.Show(a.Need)}{(a.Usable is { } u ? $", полезный объём накопителей {Archive.Show(u)}" : "")}")}{(a.Estimated ? ". Часть потоков записывается по движению, объём зависит от фактической активности" : "")}."));
            }
            list.Add(new ReportHeading($"{(recorders.Count > 0 ? 4 : 3)}. Кабельные линии"));
            if (r.Lines.Count == 0) list.Add(new ReportText("Кабельных линий в проекте нет."));
            else list.Add(Grid([new("Кабель", 70), new("Линий", 22, true), new("Чистая длина, м", 34, true), new("С запасом, м", 34, true)], r.Lines.GroupBy(l => l.Cable).OrderBy(g => g.Key, StringComparer.CurrentCulture).Select(g => new object?[] { g.Key, g.Count(), Metres(g.Sum(l => l.Net)), Metres(g.Sum(l => l.Total)) })));
            if (r.Trays.Count > 0) list.Add(new ReportText($"Лотки, каналы и трубы: {r.TrayLength:0.##} м. Каждый участок учтён один раз независимо от числа кабелей."));
            var ups = s.Devices.Values.Where(d => d.Type == DeviceType.Ups && d.IsActive()).Select(d => Visit.Core.Ups.Calculate(s, net, d)).ToList();
            if (ups.Count > 0)
            {
                list.Add(new ReportHeading($"{(recorders.Count > 0 ? 5 : 4)}. Резервное питание"));
                foreach (var u in ups) list.Add(new ReportText($"{u.Ups.Name}: нагрузка {u.LoadW:0.#} Вт, {(u.Missing.Count == 0 && u.Hours is { } h ? $"расчётное время работы {h * 60:0} мин при номинальной ёмкости батарей" : "время работы не рассчитано: не хватает данных")}."));
            }
            list.Add(new ReportHeading("Принятые правила"));
            list.Add(new ReportText("Длины считаются по плану с учётом подъёмов и спусков. Технологический запас добавлен один раз на линию. Размеры на чертежах действительны при печати без подгонки под страницу: контрольный отрезок на каждом листе равен 100 мм ± 1 мм."));
            if (s.Plans.Values.Any(x => !x.ScaleConfirmed)) list.Add(new ReportText("Масштаб части планов не подтверждён контрольным размером, длины по ним предварительные.", true));
            if (audience == Audience.Engineer && check is { Issues.Count: > 0 })
            {
                list.Add(new ReportHeading("Замечания проверки"));
                list.Add(Grid([new("Важность", 30), new("Объект", 44), new("Причина", 70), new("Факт", 24), new("Предел", 24)], check.Issues.Select(i => new object?[] { i.SeverityName, i.Object, i.Reason, i.Fact, i.Limit })));
            }
            return list;
        }

        IReadOnlyList<ReportBlock> Ports() => [Grid([new("Оборудование", 48), new("Порт", 14, true), new("Вид", 34), new("Скорость, Мбит/с", 28, true), new("Состояние", 30), new("Подключено", 84)],
            s.Devices.Values.Where(d => d.IsActive() && (NetworkMap.CanFeed(d.Type) || NetworkMap.IsPassive(d.Type) || d.Type is DeviceType.Server or DeviceType.Recorder)).OrderBy(d => d.Type).ThenBy(d => d.Number).SelectMany(net.Table)
                .Select(x => new object?[] { x.Owner.Name, x.Port.Ref.Number, x.KindName, x.Port.Mbps is { } v ? Number(v) : null, x.StateName, x.With }))];

        IReadOnlyList<ReportBlock> Journal() => [Grid([new("Линия", 24), new("Система", 30), new("Начало", 34), new("Порт", 26), new("Конец", 34), new("Порт", 34), new("Кабель", 34), new("Чистая, м", 18, true), new("Запас, м", 18, true), new("Всего, м", 18, true), new("Примечание", 34)],
            r.Lines.OrderBy(l => l.Line.Number).Select(l => new object?[] { l.Line.Name, Systems.Name(Systems.Of(s, l.Line)), l.From, Tables.PortText(s, net, l.Line, true), l.To, Tables.PortText(s, net, l.Line, false), l.Cable, Metres(l.Net), Metres(l.Total - l.Net), Metres(l.Total), l.Warning ?? (l.Preliminary ? "Масштаб не подтверждён" : "") }),
            ["Итого", null, null, null, null, null, null, Metres(r.Net), Metres(r.Total - r.Net), Metres(r.Total), null])];

        IReadOnlyList<ReportBlock> Addresses()
        {
            var list = new List<ReportBlock>();
            foreach (var n in s.Networks.Values.OrderBy(n => n.Order)) list.Add(new ReportText($"{n.Name}: подсеть {(n.Subnet.Length > 0 ? n.Subnet : "не задана")}, шлюз {(n.Gateway.Length > 0 ? n.Gateway : "не задан")}"));
            list.Add(Grid([new("Устройство", 60), new("Модель", 80), new("IP-адрес", 40), new("Сеть", 50), new("Этаж", 34)],
                s.Devices.Values.Where(d => d.IsActive() && !string.IsNullOrEmpty(d.Info.Ip)).OrderBy(d => NetworkMap.NetworkOf(s, d)?.Order).ThenBy(d => d.Type).ThenBy(d => d.Number).Select(d => new object?[] { d.Name, s.ModelOf(d)?.Title ?? "не выбрана", d.Info.Ip, NetworkMap.NetworkOf(s, d)?.Name ?? "", s.FloorTitle(d.FloorId) })));
            return list;
        }

        IReadOnlyList<ReportBlock> Specification()
        {
            var list = new List<ReportBlock> { new ReportHeading("Спецификация оборудования и материалов") };
            list.AddRange(Head());
            list.Add(new ReportHeading("Оборудование"));
            list.Add(Grid([new("№", 10, true), new("Тип", 38), new("Модель", 66), new("Всего", 16, true), new("Новое", 16, true), new("На объекте", 18, true), new("Заказчика", 18, true)],
                EquipmentEditor.Need(s).Where(x => x.Total > 0).Select((x, i) => new object?[] { i + 1, x.Type, x.Model, x.Total, x.Total - x.Existing - x.Customer, x.Existing, x.Customer })));
            var materials = Materials.Calculate(s, r).Where(m => m.Total > 0).ToList();
            if (materials.Count > 0)
            {
                list.Add(new ReportHeading("Кабель и материалы"));
                list.Add(Grid([new("№", 10, true), new("Система", 36), new("Наименование", 94), new("Ед.", 16), new("Кол-во", 24, true)], materials.Select((m, i) => new object?[] { i + 1, m.System, m.Name, m.Unit, Number(m.Total) })));
            }
            return list;
        }

        IReadOnlyList<ReportBlock> EstimateBlocks()
        {
            // Смета заказчика берёт строки из того же разрешённого набора, что и предложение, без условий оплаты.
            var offer = ClientOffer.Create(estimate!, p with { Term = "", Warranty = "", Terms = "", ValidDays = 0 }, info.Logo, info.Date, edition, info.Draft) with { Payments = [] };
            return [.. offer.ToReport().Blocks.Select(b => b is ReportHeading { Text: var t } && t.StartsWith("Коммерческое предложение", StringComparison.Ordinal) ? new ReportHeading($"Смета от {info.Date:dd.MM.yyyy}") : b)];
        }

        IReadOnlyList<ReportBlock> Act()
        {
            var offer = ClientOffer.Create(estimate!, p, info.Logo, info.Date, edition, info.Draft);
            var list = new List<ReportBlock>
            {
                new ReportHeading("Акт выполненных работ № ______ от «____» ______________ 20____ г."),
                new ReportText(info.Contract.Length > 0 ? $"Договор: {info.Contract}" : "Договор № ____________ от «____» ______________ 20____ г."),
                new ReportText($"Исполнитель: {p.Company}{(p.Bin.Length > 0 ? $", БИН {p.Bin}" : "")}"), new ReportText($"Заказчик: {(p.Customer.Length > 0 ? p.Customer : "______________________________")}"), new ReportText($"Объект: {site}"),
                new ReportText($"Основание: {edition}. Количество по смете приведено для справки; фактически выполненное заполняется при приёмке."),
            };
            var rows = new List<ReportRow>();
            int n = 0;
            foreach (var x in offer.Rows) rows.Add(new([++n, x.Name, x.Unit, Report.Quantity(x.Quantity), null, x.Amount is null ? "цена уточняется" : x.Price is { } price ? Money.Round(price) : null, null]));
            list.Add(new ReportTable([new("№", 10), new("Наименование", 70), new("Ед.", 14), new("По смете", 20, true), new("Выполнено", 22, true), new("Цена, ₸", 24, true), new("Сумма, ₸", 25, true)], rows));
            list.Add(new ReportText($"Всего выполнено и принято на сумму ______________________________ ₸, {offer.TaxText}."));
            list.Add(new ReportText("Замечания заказчика: ____________________________________________________________"));
            list.Add(new ReportText("Работы сдал (исполнитель): ____________________ / ____________________ /   «____» ______________ 20____ г."));
            list.Add(new ReportText("Работы принял (заказчик): ____________________ / ____________________ /   «____» ______________ 20____ г."));
            return list;
        }

        IReadOnlyList<ReportBlock> FactLines()
        {
            var lines = AsBuilt.Lines(s, r);
            return
            [
                new ReportText($"Подтверждено линий: {lines.Count(l => l.Fact is not null)} из {lines.Count}. Для остальных фактическая длина не указана: проектное значение её не заменяет."),
                Grid([new("Линия", 26), new("Начало", 38), new("Конец", 38), new("Кабель", 38), new("По проекту, м", 22, true), new("Факт, м", 20, true), new("Разница, м", 20, true), new("Дата", 30), new("Источник", 38), new("Примечание", 34)],
                    lines.Select(l => new object?[] { l.Line.Name, l.Result.From, l.Result.To, l.Result.Cable, Metres(l.Project), l.Fact is { Length: { } v } ? Metres(v) : null, l.Delta is { } x ? Metres(x) : null, l.Fact is null ? "не подтверждено" : $"{l.Fact.Date:dd.MM.yyyy}", l.Fact?.Source ?? "",
                        string.Join("; ", new[] { l.TooLong ? $"длиннее предела {l.Limit:0.##} м" : "", l.Fact?.Note ?? "" }.Where(t => t.Length > 0)) })),
            ];
        }

        IReadOnlyList<ReportBlock> FactDevices()
        {
            var all = AsBuilt.Devices(s);
            return
            [
                new ReportText($"Подтверждено устройств: {all.Count(x => x.Fact is not null)} из {all.Count}. Неподтверждённые сведения оставлены пустыми."),
                Grid([new("Устройство", 34), new("Модель по проекту", 48), new("Установлено", 30), new("Фактическая модель", 44), new("Серийный номер", 34), new("Место", 32), new("Расхождение", 38), new("Дата", 22), new("Источник", 34)],
                    all.Select(x => new object?[] { x.Device.Name, x.ProjectModel.Length > 0 ? x.ProjectModel : "не выбрана", x.Fact is null ? "не подтверждено" : x.Fact.Installed ? "да" : "нет", x.Fact?.Model ?? "", x.Fact?.Serial ?? "", x.Fact?.Place ?? "", x.Difference, x.Fact is null ? "" : $"{x.Fact.Date:dd.MM.yyyy}", x.Fact?.Source ?? "" })),
            ];
        }
    }

    private static ReportTable Grid(IReadOnlyList<ReportColumn> columns, IEnumerable<object?[]> rows, object?[]? total = null) => new(columns, [.. rows.Select(x => new ReportRow(x)), .. total is null ? [] : new[] { new ReportRow(total, true) }]);
    private static object Metres(double v) => Money.Round((decimal)v);
    private static object Number(double v) => Report.Quantity(Math.Round((decimal)v, 3));

    /// <summary>Подставляет номер листа и общее число в готовый штамп.</summary>
    private static Sheet Numbered(Sheet s, int number, int total) => s with { Items = [.. s.Items.Select(i => i is SheetText { Layer: Layers.Stamp } t ? t.Text switch { SheetLayout.NumberMark => t with { Text = $"{number}" }, SheetLayout.TotalMark => t with { Text = $"{total}" }, _ => t } : i)] };
}
