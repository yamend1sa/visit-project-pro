using System.Collections.Immutable;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

/// <summary>Размеченный набор этапа 7. Все примеры вымышлены: реальные планы и голоса добавляются в ту же папку.</summary>
public static class LabelMaker
{
    // Разметка наклонного скана поворачивается вместе с изображением.
    private static PlanLabel Turn(PlanLabel p, double deg, double cx, double cy)
    {
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        double X(double x, double y) => Math.Round(cx + (x - cx) * c - (y - cy) * s, 3);
        double Y(double x, double y) => Math.Round(cy + (x - cx) * s + (y - cy) * c, 3);
        return p with
        {
            Walls = [.. p.Walls.Select(w => new WallLabel(X(w.X0, w.Y0), Y(w.X0, w.Y0), X(w.X1, w.Y1), Y(w.X1, w.Y1)))],
            Openings = [.. p.Openings.Select(o => o with { X = X(o.X, o.Y), Y = Y(o.X, o.Y) })],
            Rooms = [.. p.Rooms.Select(r => r with { X = X(r.X, r.Y), Y = Y(r.X, r.Y) })],
            Sizes = [.. p.Sizes.Select(z => new SizeLabel(X(z.X0, z.Y0), Y(z.X0, z.Y0), X(z.X1, z.Y1), Y(z.X1, z.Y1), z.Meters))],
        };
    }

    /// <param name="seed">Начало случайных чисел: другие числа дают планы, на которых правила не настраивались.</param>
    public static IReadOnlyList<PlanLabel> Plans(string folder, int seed)
    {
        Directory.CreateDirectory(Path.Combine(folder, "планы"));
        var list = new List<PlanLabel>();
        void Save((Sheet Sheet, PlanLabel Label) p, double dpi = 0, double skew = 0, double noise = 0)
        {
            File.WriteAllBytes(Path.Combine(folder, p.Label.File), dpi == 0 ? DrawingFiles.Pdf("План", [p.Sheet]) : PlanMaker.Raster(p.Sheet, dpi, skew, noise, list.Count));
            list.Add(skew == 0 ? p.Label : Turn(p.Label, skew, p.Label.MetersWide / 2, p.Sheet.Height / p.Sheet.Width * p.Label.MetersWide / 2));
        }
        const string text = "PDF с текстом", clean = "PNG без текста", scan = "скан с шумом и наклоном";
        PlanMaker New(WallStyle s) => new(seed + list.Count, s);
        Save(New(WallStyle.Solid).Corridor("планы/01.pdf", text, 30, 16, 2.4, 5, 4, 1, false, false, true, true));
        Save(New(WallStyle.Solid).Corridor("планы/02.pdf", text, 42, 18, 3, 6, 7, 0.65, false, true, true, true));
        Save(New(WallStyle.Double).Corridor("планы/03.pdf", text, 24, 14, 2, 4, 3, 1, true, false, true, true));
        Save(New(WallStyle.Single).Corridor("планы/04.pdf", text, 28, 15, 2.2, 4, 4, 1, false, false, false, true));
        Save(New(WallStyle.Solid).Corridor("планы/05.png", clean, 26, 15, 2.2, 4, 4, 1, false, true, true, false), 150);
        Save(New(WallStyle.Solid).Corridor("планы/06.png", clean, 36, 17, 2.6, 5, 6, 0.7, true, false, true, true), 120);
        Save(New(WallStyle.Double).Corridor("планы/07.png", clean, 22, 13, 2, 3, 4, 1, false, false, false, true), 150);
        Save(New(WallStyle.Single).Corridor("планы/08.png", clean, 30, 14, 2.4, 5, 5, 1, false, false, false, false), 120);
        Save(New(WallStyle.Solid).Corridor("планы/09.png", scan, 28, 16, 2.4, 4, 5, 1, false, false, true, true), 120, 1.2, 14);
        Save(New(WallStyle.Solid).Corridor("планы/10.png", scan, 34, 18, 2.8, 5, 5, 0.6, false, true, false, true), 100, -0.8, 18);
        Save(New(WallStyle.Double).Corridor("планы/11.png", scan, 24, 14, 2.2, 4, 3, 1, false, false, true, false), 120, 0.6, 14);
        Save(New(WallStyle.Single).Corridor("планы/12.png", scan, 26, 14, 2.4, 4, 4, 1, true, false, false, true), 120, -1.5, 14);
        return list;
    }

    /// <summary>Проверка Д37: план без масштаба, на нём прочитаны варианты 10 и 11 м одного размера.</summary>
    public static ProjectState Scenario37()
    {
        var pdf = DrawingFiles.Pdf("План", [new PlanMaker(37, WallStyle.Solid).TwoSizes("план.pdf").Sheet]);
        var s = ProjectState.CreateNew("Проверка 37");
        using var doc = new PdfDocument(pdf);
        var (w, h) = doc.PageSize(0);
        return ProjectCommands.SetPlan(s, s.Floors.Keys.Single(), new Attachment(Guid.NewGuid(), "план 10 м.pdf", VisitFile.Hash(pdf), pdf.LongLength) { Data = pdf }, PlanKind.Pdf, 0, w, h);
    }

    /// <summary>Работа проверки П06 на плане проверки Д37: две линии общей чистой длиной 70 м, регистратор, прокладка 500 ₸/м и удлинение одной ветви на 5 м.</summary>
    public static (ProjectState State, Func<ProjectState, ProjectState> Lengthen) WorkOn(ProjectState s)
    {
        const double z = 2.5;
        var f = s.Floors.Keys.Single();
        s = s with { Norms = ImmutableDictionary<Guid, MaterialNorm>.Empty };
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        EquipmentModel Model(string name) => CatalogSeed.TestModels.Single(m => m.Name == name);
        Guid Put(DeviceType t, double x, double y, string model, Guid? cabinet = null)
        {
            (s, var id) = ProjectCommands.AddDevice(s, t, f, new(x, y), z);
            s = EquipmentEditor.SetModel(s, id, Model(model));
            if (cabinet is { } c) s = EquipmentEditor.PutInCabinet(s, id, c);
            s = s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = s.Devices[id].Info with { Supply = Supply.Existing, Condition = Core.Condition.Working, Work = Work.None } }) };
            return id;
        }
        var cab = Put(DeviceType.Cabinet, 5, 5, "Шкаф настенный 12U");
        var nvr = Put(DeviceType.Recorder, 5, 5, "Регистратор 16 каналов", cab);
        var k1 = Put(DeviceType.Camera, 17, 5, "Камера 4 Мп, 4 мм");
        var k2 = Put(DeviceType.Camera, 17, 12, "Камера 4 Мп, 4 мм");
        RouteTarget Free(double x, double y) => new RouteTarget.Free(new(x, y), z);
        s = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(k1), new RouteTarget.AtDevice(cab)], utp, z).State;
        s = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(k2), Free(17, 8.5), Free(5, 8.5), new RouteTarget.AtDevice(cab)], utp, z).State;
        var branch = s.Lines.Values.MaxBy(l => l.Number)!.Path[0].SegmentId;
        s = RouteEditor.SetSegmentPlanLength(s, branch, 3.5 + 70 - Calculator.Calculate(s).Net);
        s = Archive.SetStorage(Archive.AddStreams(s, nvr), nvr, v => v with { RetentionDays = 30 });
        s = EstimateSamples.CustomerCable(s);
        s = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500)).State;
        double length = Calculator.PlanLength(s, s.Segments[branch]);
        return (s, x => RouteEditor.SetSegmentPlanLength(x, branch, length + 5));
    }

    // Проект команд — «Пример этапа 6», открыт первый этаж.
    private const string Phrases = """
        Покажи второй этаж = показать: этаж Этаж 2
        открой этаж 1 = показать: этаж Этаж 1
        Перейди на этаж два = показать: этаж Этаж 2
        Открой 3D модель = показать: Model
        покажи модель здания целиком = показать: Building
        Открой план = показать: Plan
        Вид с камеры 4 = показать: вид Камера 4
        покажи вид с камеры номер шесть = показать: вид Камера 6
        Выдели шкаф = показать: Шкаф 1
        найди камеру 5 = показать: Камера 5
        Где у нас регистратор = показать: Регистратор 1
        Проверь проект = показать: Check
        перенеси камеру 4 на 2 метра вправо = изменить: Камера 4: перенести вправо на 2 м
        Сдвинь камеру пять влево на полтора метра = изменить: Камера 5: перенести влево на 1,5 м
        передвинь шкаф 1 вниз на 0,5 м = изменить: Шкаф 1: перенести вниз на 0,5 м
        подвинь камеру 3 на 50 см вверх = изменить: Камера 3: перенести вверх на 0,5 м
        Перенеси камеру 6 = уточнить
        перенеси камеру на 1 метр вправо = уточнить
        Поверни камеру 4 на 90 градусов = изменить: Камера 4: поворот 315° → 45°
        поверни камеру 2 до 180 градусов = изменить: Камера 2: поворот 300° → 180°
        Разверни камеру 3 на сорок пять градусов влево = изменить: Камера 3: поворот 135° → 90°
        поверни камеру = уточнить
        Наклон камеры 4 двадцать градусов = изменить: Камера 4: наклон 15° → 20°
        Высота камеры 1 три метра = изменить: Камера 1: высота 2,8 → 3 м
        подними камеру 2 на 20 сантиметров = изменить: Камера 2: высота 2,8 → 3 м
        опусти камеру 5 до 2,5 метров = изменить: Камера 5: высота 2,8 → 2,5 м
        Удали камеру 3 = изменить: Удалить: Камера 3
        убери точку доступа = изменить: Удалить: Точка доступа 1
        Удали все камеры = уточнить
        не удаляй камеру 3 = уточнить
        удали камеру = уточнить
        Удали камеру 40 = уточнить
        Переименуй камеру 4 в «Холл север» = изменить: Камера 4: новое название «Холл север»
        Архив 30 дней = изменить: Срок хранения архива 30 дн.
        хранить запись две недели = изменить: Срок хранения архива 14 дн.
        Сделай архив на месяц = изменить: Срок хранения архива 30 дн.
        запас кабеля 15 процентов = изменить: Запас кабеля 10 → 15 %
        Поставь розетку в серверной = изменить: Розетка в Серверная
        Добавь две камеры в холле на втором этаже = изменить: Камера в Холл × 2
        размести точку доступа в серверной = изменить: Точка доступа в Серверная
        Поставь камеру = уточнить
        добавь три камеры в переговорной = уточнить
        отмени = отменить
        Отмени последнее действие = отменить
        повтори = повторить
        Сколько кабеля в проекте = вопрос: Cable
        Почему у линии ВН-1-001 такая длина? = вопрос: Line ВН-1-001
        Какая длина кабеля до камеры 2? = вопрос: Line ВН-1-002
        Хватает ли PoE? = вопрос: Poe
        на сколько дней хватит архива = вопрос: Archive
        Сколько стоит проект? = вопрос: Estimate
        Какая площадь серверной? = вопрос: Area Серверная
        Что не так в проекте? = вопрос: Checks
        сколько проработает от ИБП = вопрос: Ups
        Какая длина лотков? = вопрос: Tray
        Много ли слепых мест? = вопрос: Coverage
        Сколько у нас камер? = вопрос: Equipment
        Хочу посмотреть, что видит шестая камера = показать: вид Камера 6
        Верни как было до этого = отменить
        Давай глянем верхний этаж = показать: этаж Этаж 2
        Камеру 4 надо бы повыше, метра на 3 от пола = изменить: Камера 4: высота 2,8 → 3 м
        четвёртую камеру чуть правее, на метр = изменить: Камера 4: перенести вправо на 1 м
        Третья камера лишняя, выкинь её = изменить: Удалить: Камера 3
        Заказчик просит хранить видео 60 суток = изменить: Срок хранения архива 60 дн.
        Нам не хватает мощности на коммутаторе? = вопрос: Poe
        Какие есть ошибки = вопрос: Checks
        Закажи пиццу = не понято
        Какая завтра погода? = не понято
        Глянь-ка на второй этаж = показать: этаж Этаж 2
        Покажи модель в 3D = показать: Model
        Что снимает вторая камера? = показать: вид Камера 2
        Проверь, всё ли в порядке с проектом = показать: Check
        Найди точку доступа = показать: Точка доступа 1
        Вторую камеру подвинь левее на три метра = изменить: Камера 2: перенести влево на 3 м
        Камеру 6 опусти на 30 сантиметров = изменить: Камера 6: высота 2,8 → 2,5 м
        Пусть камера 1 висит на высоте 3,2 метра = изменить: Камера 1: высота 2,8 → 3,2 м
        Разверни камеру 5 на 30 градусов вправо = изменить: Камера 5: поворот 150° → 180°
        Точка доступа нам больше не нужна, удали = изменить: Удалить: Точка доступа 1
        Сотри вторую и третью камеры = уточнить
        Перенеси все камеры на метр вправо = уточнить
        Подними камеру = уточнить
        Запись надо хранить три недели = изменить: Срок хранения архива 21 дн.
        Увеличь запас кабеля до 20 % = изменить: Запас кабеля 10 → 20 %
        Добавь розетку в серверную = изменить: Розетка в Серверная
        Повесь ещё одну камеру в серверной = изменить: Камера в Серверная
        Верни последнее действие назад = отменить
        Сделай ещё раз то, что отменил = повторить
        Сколько метров кабеля уйдёт? = вопрос: Cable
        Как посчитана длина линии ВН-2-004? = вопрос: Line ВН-2-004
        Потянет ли коммутатор все камеры по питанию? = вопрос: Poe
        Сколько суток запишет регистратор? = вопрос: Archive
        Во сколько обойдётся проект? = вопрос: Estimate
        Сколько квадратов в холле? = вопрос: Area Холл
        Есть места, которые камеры не видят? = вопрос: Coverage
        Сколько минут протянем без электричества? = вопрос: Ups
        Сколько точек доступа в проекте? = вопрос: Equipment
        Расскажи анекдот = не понято
        Напиши письмо заказчику = не понято
        """;

    private const string Tasks = """
        Поставить 4 камеры в торговом зале и 1 камеру на складе. Архив 30 дней. = Camera 4 торговый зал; Camera 1 склад; архив 30
        Видеонаблюдение: холл — 2 камеры, коридор — 3 камеры. = Camera 2 холл; Camera 3 коридор
        На первом этаже 6 камер в коридоре. На втором этаже 4 камеры в холле. Запись хранить 14 суток. = Camera 6 коридор 1; Camera 4 холл 2; архив 14
        Установить две точки доступа Wi-Fi в переговорной, пять розеток в бухгалтерии. = AccessPoint 2 переговорная; Socket 5 бухгалтерия
        Нужны: 3 считывателя у входа; 1 домофон у входа. = Reader 3 вход; DoorPhone 1 вход
        Предусмотреть 8 уличных камер на парковке. Запас кабеля 10 процентов. = Camera 8 парковка; запас 10
        В кабинетах 101 и 102 установить по 2 розетки. = Socket 2 кабинет 101; Socket 2 кабинет 102
        Один шкаф в серверной, регистратор и коммутатор в шкаф. Архив не менее месяца. = Cabinet 1 серверная; Recorder 1 шкаф; Switch 1 шкаф; архив 30
        Требуется установить пожарные извещатели на складе, 6 штук. = FireDetector 6 склад
        в кассе поставь одну камеру, в холле две, архив две недели = Camera 1 касса; Camera 2 холл; архив 14
        Коридор должен просматриваться полностью, хватит трёх камер. = Camera 3 коридор
        Для охраны телефон и громкоговоритель в комнате охраны. = Phone 1 комната охраны; Speaker 1 комната охраны
        Оборудовать кассовую зону двумя камерами, склад — тремя. = Camera 2 кассовая зона; Camera 3 склад
        В вестибюле 2 камеры и 1 домофон. Срок хранения записи 60 суток. = Camera 2 вестибюль; DoorPhone 1 вестибюль; архив 60
        Установить на складе 4 пожарных извещателя, в офисе 2. = FireDetector 4 склад; FireDetector 2 офис
        По одной точке доступа в кабинетах 201, 202 и 203. = AccessPoint 1 кабинет 201; AccessPoint 1 кабинет 202; AccessPoint 1 кабинет 203
        Серверная: шкаф, бесперебойник, коммутатор. = Cabinet 1 серверная; Ups 1 серверная; Switch 1 серверная
        На третьем этаже нужны восемь розеток в переговорной. = Socket 8 переговорная 3
        У главного входа 2 камеры, у запасного выхода одна. = Camera 2 главный вход; Camera 1 запасный выход
        Архив должен храниться 90 дней, кабель взять с запасом 15 процентов. = архив 90; запас 15
        Датчики движения: коридор 4, архив 2. = MotionDetector 4 коридор; MotionDetector 2 архив
        Громкоговорители в торговом зале, 6 штук, и телефон на посту охраны. = Speaker 6 торговый зал; Phone 1 пост охраны
        """;

    // Контрольный список: составлен после настройки правил и подсказок и при настройке не использовался.
    // Первый контрольный список (30 фраз, 10 заданий) после измерения перенесён в настроечный.
    private const string ControlPhrases = """
        Хочу увидеть первый этаж = показать: этаж Этаж 1
        Переключись на трёхмерную модель = показать: Model
        Посмотреть глазами камеры 3 = показать: вид Камера 3
        Где стоит камера 5? = показать: Камера 5
        Запусти проверку = показать: Check
        Сдвинь камеру 1 вправо на полтора метра = изменить: Камера 1: перенести вправо на 1,5 м
        Пододвинь камеру 6 вниз на 40 см = изменить: Камера 6: перенести вниз на 0,4 м
        Камера 3 должна висеть на трёх метрах = изменить: Камера 3: высота 2,8 → 3 м
        Приподними пятую камеру на 20 сантиметров = изменить: Камера 5: высота 2,8 → 3 м
        Убери четвёртую камеру = изменить: Удалить: Камера 4
        Удали одну камеру = уточнить
        Удали две камеры = уточнить
        Снеси всё оборудование = уточнить
        Поверни камеру = уточнить
        Не удаляй камеру 3 = уточнить
        Сделай архив на 45 суток = изменить: Срок хранения архива 45 дн.
        Запас кабеля поставь 12 процентов = изменить: Запас кабеля 10 → 12 %
        Установи точку доступа в серверной = изменить: Точка доступа в Серверная
        Нужна ещё одна камера в серверной = изменить: Камера в Серверная
        Отмени последнее изменение = отменить
        Верни то, что я отменил = повторить
        Какой расход кабеля на объект? = вопрос: Cable
        Откуда взялась длина ВН-1-001? = вопрос: Line ВН-1-001
        Какая нагрузка PoE у коммутатора? = вопрос: Poe
        За сколько дней сохранится видео? = вопрос: Archive
        Сколько денег выходит по смете? = вопрос: Estimate
        Какой площади серверная? = вопрос: Area Серверная
        Всё ли пространство холла под наблюдением? = вопрос: Coverage
        Надолго ли хватит ИБП? = вопрос: Ups
        Какой у нас масштаб? = вопрос: Scale
        Поставь музыку = не понято
        Сколько будет дважды два? = не понято
        """;

    private const string ControlTasks = """
        Нужно поставить 5 камер на складе и 2 камеры на парковке. = Camera 5 склад; Camera 2 парковка
        Приёмная: 1 камера, 1 телефон, 2 розетки. = Camera 1 приёмная; Phone 1 приёмная; Socket 2 приёмная
        В каждом из кабинетов 301, 302, 303 по две розетки. = Socket 2 кабинет 301; Socket 2 кабинет 302; Socket 2 кабинет 303
        Камеры: вход 1, холл 3, касса 2. = Camera 1 вход; Camera 3 холл; Camera 2 касса
        На втором этаже в коридоре 3 камеры, архив 30 дней. = Camera 3 коридор 2; архив 30
        Контроль прохода: считыватель у входа и считыватель в серверной. = Reader 1 вход; Reader 1 серверная
        Обеспечить Wi-Fi: 3 точки доступа в зале. = AccessPoint 3 зал
        В актовом зале нужны 4 громкоговорителя, в вестибюле 1. = Speaker 4 актовый зал; Speaker 1 вестибюль
        Хранить записи полтора месяца. = архив 45
        Десять датчиков дыма на складе, запас кабеля 10 %. = FireDetector 10 склад; запас 10
        За кассами наблюдают две камеры, за входом — одна. = Camera 2 касса; Camera 1 вход
        Просим предусмотреть домофон на входе. = DoorPhone 1 вход
        """;

    /// <summary>Набор: планы, команды, задания, вопросы и подбор оборудования. Проект команд — «Пример этапа 6».</summary>
    public static LabelSet Create(string folder, int seed, ProjectState project, bool control = false)
    {
        var plans = Plans(folder, seed);
        VisitFile.Save(Path.Combine(folder, "проект.visit"), project);
        static IEnumerable<string[]> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split(" = "));
        var briefs = Lines(control ? ControlTasks : Tasks).Select(l =>
        {
            var items = new List<BriefLine>();
            double? days = null, slack = null;
            foreach (var part in l[1].Split("; "))
            {
                var w = part.Split(' ');
                if (w[0] == "архив") days = double.Parse(w[1]);
                else if (w[0] == "запас") slack = double.Parse(w[1]);
                else
                {
                    // Номер этажа — отдельная цифра в конце; «101» относится к названию.
                    int? floor = w.Length > 3 && w[^1].Length == 1 && int.TryParse(w[^1], out int f) ? f : null;
                    items.Add(new(Enum.Parse<DeviceType>(w[0]), int.Parse(w[1]), string.Join(' ', w[2..(floor is null ? w.Length : w.Length - 1)]), floor));
                }
            }
            return new BriefLabel(l[0], items, days, slack);
        }).ToList();

        var r = Calculator.Calculate(project);
        string M(double v) => $"{v:0.##}";
        LineResult Line(string name) => r.Lines.Single(l => l.Line.Name == name);
        var recorder = Archive.Recorders(project).First();
        var archive = Archive.Calculate(project, recorder);
        var switches = project.Devices.Values.First(d => d.Type == DeviceType.Switch);
        QuestionLabel[] questions =
        [
            new("Почему у линии ВН-1-001 такая длина?", Topic.Line, [M(Line("ВН-1-001").Net), M(Line("ВН-1-001").Total)]),
            new("Объясни длину ВН-2-004", Topic.Line, [M(Line("ВН-2-004").Net), M(Line("ВН-2-004").Total)]),
            new("Сколько всего кабеля?", Topic.Cable, [M(r.Net), M(r.Total)]),
            new("Сколько лотков в проекте?", Topic.Tray, [M(r.TrayLength)]),
            new("Хватает ли PoE на коммутаторе?", Topic.Poe, [M(new NetworkMap(project).Budget(switches)!.Load)]),
            new("На сколько дней хватит архива?", Topic.Archive, [recorder.Name, archive.Usable is { } u ? Archive.Show(u) : "не рассчитан"]),
            new("Какая площадь серверной?", Topic.Area, [M(project.PlanObjects.Values.Single(o => o.Name == "Серверная").Area)]),
            new("Сколько камер в проекте?", Topic.Equipment, [$"Камера: {project.Devices.Values.Count(d => d.Type == DeviceType.Camera)}"]),
            new("Какие замечания по проекту?", Topic.Checks, ["критических", "предупреждений"]),
            new("Какая стоимость?", Topic.Estimate, ["смет"]),
            new("Есть ли слепые зоны?", Topic.Coverage, ["Холл"]),
            new("Проверен ли масштаб плана?", Topic.Scale, ["40 м"]),
        ];
        // Правильный ответ посчитан вручную: порты камер и регистратора, ватты (резерв профиля 0 %), наименьший подходящий коммутатор.
        NeedLabel[] needs = [.. Needs.Select(n => new NeedLabel(n.Name, new Dictionary<string, int> { [n.Model] = n.Count }, n.Expect))];
        var set = new LabelSet(control ? "Контрольный набор этапа 7" : "Настроечный набор этапа 7", true, "Планы и фразы вымышлены и созданы программой. " + (control ? "Набор составлен после настройки правил и подсказок. После первого измерения по нему исправлены ошибки в четырёх фразах, первый результат записан в журнале. " : "По этому набору настраивались правила и подсказки, поэтому его результат завышен. ") + "Качество на реальных чертежах и живых голосах этим набором не подтверждается.", "проект.visit")
        {
            Plans = plans, Commands = [.. Lines(control ? ControlPhrases : Phrases).Select(l => new PhraseLabel(l[0], l[1]))], Briefs = briefs, Questions = questions, Needs = needs,
        };
        set = set with { Voices = Voices(folder, set.Commands) };
        File.WriteAllText(Path.Combine(folder, LabelSet.FileName), set.ToJson());
        return set;
    }

    // Записи произносит синтезатор речи, если он установлен: живую речь такой набор не заменяет.
    private static VoiceLabel[] Voices(string folder, IReadOnlyList<PhraseLabel> phrases)
    {
        var done = new List<VoiceLabel>();
        (string Program, Func<string, string, string[]> Args)[] voices =
        [
            ("espeak-ng", (file, text) => ["-v", "ru", "-s", "140", "-w", file, text]),
            ("RHVoice-test", (file, _) => ["-p", "Anna", "-o", file]),
            ("RHVoice-test", (file, _) => ["-p", "Aleksandr", "-o", file]),
        ];
        foreach (var (p, n) in phrases.Where((_, i) => i % Math.Max(1, phrases.Count / 24) == 0).Take(24).Select((p, i) => (p, i)))
        {
            var (program, args) = voices[n % voices.Length];
            string file = $"голос-{n + 1:00}.wav";
            var info = new System.Diagnostics.ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in args(Path.Combine(folder, file), p.Text)) info.ArgumentList.Add(a);
            try
            {
                using var run = System.Diagnostics.Process.Start(info)!;
                run.StandardInput.Write(p.Text);
                run.StandardInput.Close();
                run.WaitForExit(20_000);
            }
            catch (System.ComponentModel.Win32Exception) { continue; }
            if (File.Exists(Path.Combine(folder, file))) done.Add(new(file, p.Text, p.Expect));
        }
        return [.. done];
    }

    private const string Sw8 = "Коммутатор 8 портов, PoE 60 Вт", Sw16 = "Коммутатор 16 портов, PoE 230 Вт", Sw24 = "Коммутатор 24 портов, PoE 370 Вт", Sw48 = "Коммутатор 48 портов, PoE 740 Вт";
    private static readonly (string Name, string Model, int Count, string[] Expect)[] Needs =
    [
        ("4 камеры по 7 Вт", "Камера 4 Мп, 4 мм", 4, [$"{Sw8} × 1", "Регистратор 16 каналов × 1"]),
        ("8 камер по 7 Вт", "Камера 4 Мп, 4 мм", 8, [$"{Sw16} × 1", "Регистратор 16 каналов × 1"]),
        ("16 камер по 7 Вт", "Камера 4 Мп, 4 мм", 16, [$"{Sw24} × 1", "Регистратор 16 каналов × 1"]),
        ("12 камер по 18 Вт", "Камера с подогревом, 18 Вт", 12, [$"{Sw16} × 1", "Регистратор 16 каналов × 1"]),
        ("30 камер по 6 Вт", "Камера 2 Мп, 2,8 мм", 30, [$"{Sw48} × 1", "Регистратор 32 канала, RAID × 1"]),
        ("60 камер по 6 Вт", "Камера 2 Мп, 2,8 мм", 60, [$"{Sw48} × 2"]),
    ];
}
