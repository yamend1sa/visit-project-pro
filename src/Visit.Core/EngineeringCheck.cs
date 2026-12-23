namespace Visit.Core;

/// <summary>Проверки оборудования: модели, порты, PoE, адреса, магистрали, архив, ИБП, шкафы, обзор и Wi-Fi.</summary>
public static class EngineeringCheck
{
    public static List<Issue> Run(ProjectState s)
    {
        var list = new List<Issue>();
        var net = new NetworkMap(s);
        void Device(Severity v, Device d, string reason, string fact, string limit, string source, IssueCode code = IssueCode.None, int? port = null) =>
            list.Add(new(v, d.Name, reason, fact, limit, source, IssueTarget.Device, d.Id, d.FloorId, code) { Port = port });
        void Unknown(Device d, string check, IEnumerable<string> what)
        {
            var all = what.Distinct().ToList();
            if (all.Count > 0) Device(Severity.NotChecked, d, $"{check}: не хватает данных — {string.Join(", ", all.Take(4))}{(all.Count > 4 ? $" и ещё {all.Count - 4}" : "")}", "нет данных", "", "");
        }
        var active = s.Devices.Values.Where(d => d.IsActive()).OrderBy(d => d.Type).ThenBy(d => d.Number).ToList();

        // ---------- Модели ----------
        foreach (var d in active)
        {
            if (EquipmentEditor.Missing(s, d) is not { Count: > 0 } missing) continue;
            if (s.ModelOf(d) is null) Device(Severity.NotChecked, d, "Модель не выбрана, характеристики неизвестны", "нет модели", "", "", IssueCode.NoModel);
            else Unknown(d, $"Характеристики «{s.ModelOf(d)!.Title}»", missing);
        }

        // ---------- Порты ----------
        foreach (var l in s.Lines.Values.Where(l => s.CableTypes[l.CableTypeId].IsNetwork).OrderBy(l => l.Number))
            foreach (bool from in new[] { true, false })
            {
                if (net.End(l, from) is not { } p) continue;
                Device end = s.Devices[from ? l.FromDeviceId : l.ToDeviceId], far = s.Devices[from ? l.ToDeviceId : l.FromDeviceId];
                void Line(string reason, string fact, string limit) => list.Add(new(Severity.Critical, $"Линия {l.Name}", reason, fact, limit, "порты", IssueTarget.Line, l.Id, end.FloorId));
                if (!s.Devices.TryGetValue(p.DeviceId, out var owner) || p.DeviceId != end.Id && owner.CabinetId != end.Id) { Line("Порт назначен на оборудование, которого нет на этом конце линии", owner?.Name ?? "удалено", end.Name); continue; }
                if (net.Ports(owner.Id) is null) continue;
                if (net.Find(p) is not { } port) { Line($"У «{owner.Name}» нет порта {p.Number}", $"порт {p.Number}", $"{net.Ports(owner.Id)!.Count} портов"); continue; }
                if (far.IsActive() && net.Mismatch(port, l, far) is { } why && !why.StartsWith("нужно", StringComparison.Ordinal))
                    Device(Severity.Critical, owner, $"Порт {p.Number}: {why} ({far.Name}, линия {l.Name})", why, "совместимый порт", "порты", port: p.Number);
            }
        foreach (var d in active.Where(d => net.Ports(d.Id) is { Count: > 0 }))
            foreach (var row in net.Table(d))
            {
                if (row.State == PortState.Conflict) Device(Severity.Critical, d, $"Порт {row.Port.Ref.Number} назначен дважды: {row.With}", "2 подключения", "1", "порты", port: row.Port.Ref.Number);
                if (row.Exceeded) Device(Severity.Critical, d, $"Порт {row.Port.Ref.Number}: нагрузка больше предела PoE порта ({row.With})", $"{row.DemandW:0.##} Вт", $"{row.Port.PoeW:0.##} Вт", $"модель: {s.ModelOf(d)?.SourceOf(Param.PoePerPortW)}", IssueCode.PortPower, row.Port.Ref.Number);
            }
        foreach (var place in net.Locations)
        {
            var b = net.Balance(place);
            if (b.Need == 0) continue;
            if (b.Deficit > 0)
            {
                bool counted = net.Ports(place.Id) is not null || s.Devices.Values.Any(d => d.CabinetId == place.Id && d.IsActive() && d.Type == DeviceType.Switch && net.Ports(d.Id) is not null);
                string reasons = string.Join("; ", b.Failed.GroupBy(f => f.Reason).Select(g => $"{g.Key} ({string.Join(", ", g.Take(3).Select(f => f.Line.Name))}{(g.Count() > 3 ? $" и ещё {g.Count() - 3}" : "")})"));
                Device(counted ? Severity.Critical : Severity.NotChecked, place, $"Не хватает портов: {b.Deficit} — {reasons}. Соединения между коммутаторами не учтены", $"нужно {b.Need}", $"подходит {b.Free}", "порты", IssueCode.PortDeficit);
            }
            else Device(Severity.Advice, place, $"Порты не назначены линиям: {b.Need}. Свободных подходящих портов достаточно", $"нужно {b.Need}", $"подходит {b.Free}", "порты", IssueCode.PortDeficit);
        }
        foreach (var k in s.Links.Values.Where(k => k.Kind == LinkKind.Patch))
            foreach (var p in new[] { k.A, k.B })
                if (s.Devices.TryGetValue(p.DeviceId, out var panel) && NetworkMap.IsPassive(panel.Type) && !net.HopsAt(p).Any(h => h.IsLine))
                    Device(Severity.Advice, panel, $"Порт {p.Number}: патч-корд есть, кабельной линии нет", "нет линии", "", "порты", port: p.Number);

        // ---------- PoE ----------
        foreach (var d in active.Where(d => NetworkMap.CanFeed(d.Type)))
        {
            if (net.Budget(d) is not { } b) continue;
            string parts = $"устройства {b.Known:0.##} Вт{(b.Other > 0 ? $" + вне проекта {b.Other:0.##}" : "")}{(b.Reserve > 0 ? $" + резерв {b.Reserve:0.##}" : "")}";
            if (b.Exceeded) Device(Severity.Critical, d, $"Перегрузка PoE: не хватает {-b.Remainder:0.##} Вт ({parts}){(b.Missing.Count > 0 ? ". Данные неполные, дефицит может быть больше" : "")}", $"{b.Need:0.##} Вт", $"{b.Budget:0.##} Вт", $"модель: {s.ModelOf(d)?.SourceOf(Param.PoeBudgetW)}", IssueCode.PoeBudget);
            if (b.Missing.Count > 0) Unknown(d, "Суммарный PoE", b.Missing.Select(m => $"{m.Device.Name}: {m.What}"));
            else if (b.Budget is null && b.Load > 0) Unknown(d, "Суммарный PoE", ["общий бюджет коммутатора"]);
        }

        // ---------- Адреса ----------
        foreach (var g in active.Where(d => !string.IsNullOrWhiteSpace(d.Info.Ip)).GroupBy(d => NetworkMap.NetworkOf(s, d)))
        {
            var range = g.Key is { } n ? NetworkMap.Range(n.Subnet) : null;
            foreach (var d in g)
            {
                if (NetworkMap.Address(d.Info.Ip) is not { } ip) { Device(Severity.Warning, d, "IP-адрес записан неверно", d.Info.Ip!, "например, 192.168.1.10", "сеть"); continue; }
                if (range is { } r && (ip <= r.First || ip >= r.Last)) Device(Severity.Warning, d, $"IP-адрес вне подсети «{g.Key!.Name}»", d.Info.Ip!, g.Key.Subnet, "сеть", IssueCode.DuplicateIp);
                if (g.Key is { } own && NetworkMap.Address(own.Gateway) == ip) Device(Severity.Warning, d, $"IP-адрес занят шлюзом сети «{own.Name}»", d.Info.Ip!, "", "сеть", IssueCode.DuplicateIp);
            }
            foreach (var twins in g.Where(d => NetworkMap.Address(d.Info.Ip) is not null).GroupBy(d => NetworkMap.Address(d.Info.Ip)).Where(t => t.Count() > 1))
                foreach (var d in twins) Device(Severity.Warning, d, $"IP-адрес повторяется в сети «{g.Key?.Name}»: {string.Join(", ", twins.Where(x => x.Id != d.Id).Select(x => x.Name))}", d.Info.Ip!, "один адрес на сеть", "сеть", IssueCode.DuplicateIp);
        }

        // ---------- Магистрали и архив ----------
        var (trunks, lost) = net.Traffic();
        foreach (var t in trunks)
        {
            var hop = t.Channel.Hops[0];
            var owner = s.Devices[t.Channel.A.DeviceId];
            string flows = $"{t.Flows.Count} поток. ({string.Join(", ", t.Flows.Take(3).Select(f => f.Name))}{(t.Flows.Count > 3 ? "…" : "")})";
            if (t.Exceeded) list.Add(new(Severity.Critical, t.Name, $"Канал перегружен на {t.LoadMbps - t.LimitMbps:0.##} Мбит/с: {flows}", $"{t.LoadMbps:0.##} Мбит/с", $"{t.LimitMbps:0.##} Мбит/с", s.SourceOf(RuleKey.TrunkLimit),
                hop.IsLine ? IssueTarget.Line : IssueTarget.Device, hop.IsLine ? hop.Id : owner.Id, owner.FloorId));
            else if (t.LimitMbps is null) Unknown(owner, $"Нагрузка канала «{t.Name}», {t.LoadMbps:0.##} Мбит/с", t.Channel.Missing);
        }
        foreach (var (v, reason) in lost) if (s.Devices.TryGetValue(v.CameraId, out var c)) Unknown(c, $"Поток «{v.Name}»", [reason]);
        foreach (var d in Archive.Recorders(s))
        {
            var a = Archive.Calculate(s, d);
            if (a.Streams.Count == 0) { Device(Severity.Advice, d, "Регистратору не назначен ни один поток", "0 потоков", "", "архив"); continue; }
            if (a.Short) Device(Severity.Critical, d, $"Архиву не хватает {Archive.Show(-a.Remainder!.Value)} на {a.Days:0.##} сут.{(a.Estimated ? " Объём оценён по доле движения" : "")}", Archive.Show(a.Need), Archive.Show(a.Usable!.Value), s.SourceOf(RuleKey.ArchiveReserve), IssueCode.ArchiveShort);
            Unknown(d, "Архив", a.Missing);
            if (a.Storage is { DiskModelId: { } disk } st && s.Models.TryGetValue(disk, out var model) && Archive.Mismatch(s.ModelOf(d), model, st.DiskCount, st.Raid) is { } wrong) Device(Severity.Critical, d, $"Диски не подходят: {wrong}", wrong, "", "модель регистратора", IssueCode.ArchiveShort);
            foreach (var load in Archive.Loads(s, d))
            {
                if (load.Exceeded) Device(Severity.Critical, d, $"{load.Name}: нагрузка больше предела", $"{load.Load:0.##} {load.Unit}", $"{load.Limit:0.##} {load.Unit}", "модель");
                else Unknown(d, load.Name, load.Missing);
            }
        }

        // ---------- ИБП ----------
        foreach (var d in active.Where(d => d.Type == DeviceType.Ups))
        {
            var u = Ups.Calculate(s, net, d);
            if (u.Overloaded) Device(Severity.Critical, d, "Нагрузка больше мощности ИБП", $"{u.Need:0.##} Вт", $"{u.LimitW:0.##} Вт", "модель", IssueCode.UpsShort);
            if (u.Shortage is { } h) Device(Severity.Critical, d, $"Автономной работы не хватает на {h:0.##} ч при нагрузке {u.Need:0.##} Вт", $"{u.Hours:0.##} ч", $"{u.TargetHours:0.##} ч", "задание", IssueCode.UpsShort);
            Unknown(d, "Время автономной работы", u.Missing);
        }

        // ---------- Шкафы ----------
        foreach (var d in active.Where(d => d.Type == DeviceType.Cabinet))
        {
            var r = Rack.Report(s, d);
            if (r.Items.Count == 0 || s.ModelOf(d) is null) continue;
            const string source = "компоновка шкафа";
            foreach (var (a, b, u) in r.Overlaps) Device(Severity.Critical, d, $"Юнит {u} заняли сразу «{a.Device.Name}» и «{b.Device.Name}»", "2 устройства", "1", source, IssueCode.RackShort);
            foreach (var x in r.Outside) Device(Severity.Critical, x.Device, $"Не помещается по высоте шкафа «{d.Name}»", $"{x.From}–{x.To}U", $"{r.Height}U", source);
            foreach (var (x, depth) in r.TooDeep) Device(Severity.Critical, x.Device, $"Глубже шкафа «{d.Name}»", $"{depth:0} мм", $"{r.DepthMm:0} мм", source, IssueCode.None);
            if (r.Lack > 0) Device(Severity.Critical, d, $"В шкафу не хватает {r.Lack}U", $"нужно {r.Waiting}U", $"свободно {r.Free}U", source, IssueCode.RackShort);
            else
            {
                if (r.Waiting > 0) Device(Severity.Advice, d, "Не всё оборудование размещено по юнитам", $"{r.Waiting}U без места", $"свободно {r.Free}U", source, IssueCode.RackShort);
                if (r.ReserveU > r.Left) Device(Severity.Warning, d, "Резерв расширения меньше заданного", $"{r.Left}U", $"{r.ReserveU}U", s.SourceOf(RuleKey.RackReserve), IssueCode.RackShort);
            }
            foreach (var (name, sum, unit, limit) in new[] { ("Масса", r.Mass, "кг", "допустимая нагрузка шкафа"), ("Потребление", r.Power, "Вт", "подведённая мощность"), ("Тепло", r.Heat, "Вт", "отвод тепла") })
            {
                if (sum.Exceeded) Device(Severity.Critical, d, $"{name}: больше предела шкафа", $"{sum.Known:0.##} {unit}", $"{sum.Limit:0.##} {unit}", source, name == "Масса" ? IssueCode.RackShort : IssueCode.None);
                Unknown(d, $"{name} шкафа, известно {sum.Known:0.##} {unit}", [.. sum.Missing.Select(x => x.Name), .. sum.Limit is null ? new[] { limit } : []]);
            }
            Unknown(d, "Размеры в шкафу", [.. r.NoHeight.Select(x => $"высота «{x.Name}»"), .. r.NoDepth.Select(x => $"глубина «{x.Name}»")]);
        }

        // ---------- Оптика и радиоканалы ----------
        foreach (var l in s.Lines.Values.Where(l => s.CableTypes[l.CableTypeId].Medium == CableMedium.Fiber))
        {
            var from = s.Devices[l.FromDeviceId];
            bool sfp = new[] { true, false }.Any(e => net.End(l, e) is { } p && net.Find(p)?.Kind == PortKind.Sfp);
            var module = l.SfpModelId is { } id ? s.Models.GetValueOrDefault(id) : null;
            void Add(Severity v, string reason, string fact, string limit) => list.Add(new(v, $"Линия {l.Name}", reason, fact, limit, "SFP-модуль", IssueTarget.Line, l.Id, from.FloorId));
            if (module is null) { if (sfp) Add(Severity.NotChecked, "SFP-модули не выбраны, дальность и скорость не проверены", "нет модели", ""); continue; }
            double laid = Calculator.Calculate(s, l) is var r ? r.Net + r.Ends : 0;
            if (module[Param.RangeM] is { } range && laid > range + 1e-9) Add(Severity.Critical, "Линия длиннее дальности SFP-модуля", $"{laid:0.##} м", $"{range:0.##} м");
            foreach (bool e in new[] { true, false })
                if (net.End(l, e) is { } p && net.Find(p) is { Kind: PortKind.Sfp, Mbps: { } speed } && module[Param.LinkMbps] is { } own && own > speed) Add(Severity.Critical, $"SFP-модуль быстрее порта {p.Number} «{s.Devices[p.DeviceId].Name}»", $"{own:0} Мбит/с", $"{speed:0} Мбит/с");
        }
        foreach (var k in s.Links.Values.Where(k => k.Kind == LinkKind.Radio))
        {
            if (!s.Devices.TryGetValue(k.A.DeviceId, out var a) || !s.Devices.TryGetValue(k.B.DeviceId, out var b)) continue;
            double[] ranges = [.. new[] { a, b }.Select(d => s.ModelOf(d)?[Param.RangeM]).OfType<double>()];
            if (s.Floors[a.FloorId].BuildingId != s.Floors[b.FloorId].BuildingId) { Unknown(a, $"Радиоканал до «{b.Name}»", ["расстояние: корпуса на разных планах"]); continue; }
            double distance = Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z + s.Floors[a.FloorId].Elevation - b.Z - s.Floors[b.FloorId].Elevation, 2));
            if (ranges.Length > 0 && distance > ranges.Min() + 1e-9) Device(Severity.Critical, a, $"Радиоканал до «{b.Name}» длиннее дальности", $"{distance:0.##} м", $"{ranges.Min():0.##} м", "модель");
            else if (ranges.Length < 2) Unknown(a, $"Радиоканал до «{b.Name}»", ["дальность радиомоста"]);
        }

        // ---------- Обзор и Wi-Fi ----------
        foreach (var zone in s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone).OrderBy(o => o.Name, StringComparer.CurrentCulture))
        {
            var z = Coverage.Of(s, zone);
            void Add(Severity v, string reason, string fact, string limit, string source) => list.Add(new(v, zone.Name, reason, fact, limit, source, IssueTarget.PlanObject, zone.Id, zone.FloorId));
            if (z.Missing.Count > 0) Add(Severity.NotChecked, $"Обзор неполон: {string.Join(", ", z.Missing.Take(3).Select(m => $"{m.Camera.Name} — {m.What}"))}{(z.Missing.Count > 3 ? $" и ещё {z.Missing.Count - 3}" : "")}", "нет данных", "", "");
            double enough = z.Map.AtLeast(zone.Purpose);
            if (z.Map.Percent < 99.5) Add(Severity.Warning, $"Слепая часть зоны {z.Map.Blind:0.#} м²", $"покрытие {z.Map.Percent:0.#} %", "100 %", "обзор камер");
            if (s.Threshold(zone.Purpose) is { } t && enough < z.Map.Covered - 0.005 * zone.Area) Add(Severity.Advice, $"Для назначения «{Coverage.LevelName(zone.Purpose)}» плотности хватает на {enough:0.#} м² из {zone.Area:0.#}", $"{100 * enough / zone.Area:0.#} %", $"{t:0.##} пикс./м", s.SourceOf(RuleKey.DoriDetection + (int)zone.Purpose - 1));
        }
        foreach (var p in s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.WifiPoint).OrderBy(o => o.Name, StringComparer.CurrentCulture))
        {
            var w = Wifi.At(s, p);
            // По решению Р06 порог Wi-Fi не задан, поэтому выпуск не блокируется, но требует решения инженера.
            void Add(Severity v, string reason, string fact, string limit, string source) => list.Add(new(v, p.Name, reason, fact, limit, source, IssueTarget.PlanObject, p.Id, p.FloorId) { Optional = v == Severity.NotChecked && s.Get(RuleKey.WifiThreshold) is null });
            if (w.Ok == false) Add(Severity.Warning, $"Сигнал Wi-Fi ниже порога ({w.Source})", $"{w.Dbm:0.#} дБм", $"{s.Get(RuleKey.WifiThreshold):0.#} дБм", s.SourceOf(RuleKey.WifiThreshold));
            else if (w.Ok is null) Add(Severity.NotChecked, $"Wi-Fi не проверен, не хватает данных: {string.Join("; ", w.Missing)}", w.Dbm is { } v ? $"{v:0.#} дБм" : "нет данных", "", "");
        }
        return list;
    }
}
