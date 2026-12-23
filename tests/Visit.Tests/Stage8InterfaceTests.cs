using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

/// <summary>Проверка Д41 по ТЗ 1.1 в части логики: два проекта, группа, буфер, палитра. Окно проверяется вживую.</summary>
public sealed class Stage8InterfaceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s8-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static Guid Floor(ProjectState s) => s.Floors.Values.MinBy(f => f.Order)!.Id;
    private static Guid Utp(ProjectState s) => s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
    private static ProjectState Edit(ProjectState s, Guid id, Func<Device, Device> f) => s with { Devices = s.Devices.SetItem(id, f(s.Devices[id])) };
    private static EquipmentModel Model(DeviceType t, string name) => EquipmentModel.Create(t, "Тест", name, "проверка", (Param.Ports, 8), (Param.HfovWide, 90));
    private static Group Of(params Guid[] devices) => new([.. devices], []);

    private sealed record Sample(ProjectState S, Guid Camera, Guid Second, Guid Cabinet, Guid Switch, Guid Far, Guid Inner, Guid Wall);

    /// <summary>Две камеры и шкаф с коммутатором связаны линиями с изгибом, третья камера — вне группы.</summary>
    private static Sample Make()
    {
        var s = ProjectState.CreateNew("Первый");
        Guid Add(DeviceType t, double x, double y) { (s, var id) = ProjectCommands.AddDevice(s, t, Floor(s), new(x, y), t == DeviceType.Camera ? 3 : 0); return id; }
        Guid a = Add(DeviceType.Camera, 2, 2), b = Add(DeviceType.Camera, 8, 2), cabinet = Add(DeviceType.Cabinet, 2, 8), sw = Add(DeviceType.Switch, 2, 8), far = Add(DeviceType.Camera, 20, 2);
        s = EquipmentEditor.PutInCabinet(s, sw, cabinet);
        var photo = new Attachment(Guid.NewGuid(), "камера.jpg", "ABC", 3) { Data = [1, 2, 3] };
        s = EquipmentEditor.SetModel(s, a, Model(DeviceType.Camera, "К1"), photo);
        s = EquipmentEditor.SetModel(s, sw, Model(DeviceType.Switch, "С1"));
        s = Edit(s, a, d => d with { Name = "Вход", Info = d.Info with { Ip = "192.168.1.10", ExternalId = "ИНВ-7", BusyPorts = [2] } });
        s = Edit(s, sw, d => d with { Info = d.Info with { RackU = 3 } });
        Guid Line(Guid from, Guid to, params Point2[] by)
        {
            (s, var id) = RouteEditor.AddLine(s, Floor(s), [new AtDevice(from), .. by.Select(p => new Free(p, 3)), new AtDevice(to)], Utp(s), 3);
            return id;
        }
        var inner = Line(a, cabinet, new Point2(5, 5));
        Line(b, cabinet, new Point2(8, 8));
        Line(far, cabinet, new Point2(20, 12));
        s = s with { Lines = s.Lines.SetItem(inner, s.Lines[inner] with { ToPort = new(sw, 1) }) };
        (s, var wall) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, Floor(s), [new(0, 0), new(10, 0)]);
        Assert.Empty(RouteEditor.CheckIntegrity(s));
        return new(s, a, b, cabinet, sw, far, inner, wall);
    }

    private static LineResult[] Results(ProjectState s, IEnumerable<Guid> lines) => [.. Calculator.Calculate(s).Lines.Where(l => lines.Contains(l.Line.Id)).OrderBy(l => l.Net)];

    // ---------- Группа ----------

    [Fact]
    public void D41_GroupMoveIsOneEditAndKeepsInnerRoutes()
    {
        var x = Make();
        var g = new Group([x.Camera, x.Second, x.Cabinet], [x.Wall]);
        var e = new ProjectEditor(x.S);
        double before = e.Result.Lines.Single(l => l.Line.Id == x.Inner).Net;
        e.Execute("Перемещение группы", s => GroupCommands.Move(s, g, 3, 4));
        var s = e.State;
        Assert.Equal((5, 6), (s.Devices[x.Camera].X, s.Devices[x.Camera].Y));
        Assert.Equal((5, 12), (s.Devices[x.Switch].X, s.Devices[x.Switch].Y)); // содержимое шкафа идёт за ним
        Assert.Equal((20, 2), (s.Devices[x.Far].X, s.Devices[x.Far].Y));
        Assert.Equal(new Point2(3, 4), s.PlanObjects[x.Wall].Points[0]);
        Assert.Equal(before, e.Result.Lines.Single(l => l.Line.Id == x.Inner).Net, 6);
        Assert.Contains(s.Nodes.Values, n => n.DeviceId is null && Math.Abs(n.X - 8) < 1e-9 && Math.Abs(n.Y - 9) < 1e-9); // изгиб (5;5)
        Assert.Contains(s.Nodes.Values, n => n.DeviceId is null && Math.Abs(n.X - 20) < 1e-9 && Math.Abs(n.Y - 12) < 1e-9); // изгиб линии наружу на месте
        Assert.Empty(RouteEditor.CheckIntegrity(s));
        e.Undo();
        Assert.Same(x.S, e.State);
        Assert.Null(e.UndoTitle);
    }

    [Fact]
    public void D41_GroupDeleteIsOneEdit()
    {
        var x = Make();
        var e = new ProjectEditor(x.S);
        e.Execute("Удаление группы", s => GroupCommands.Delete(s, new([x.Camera, x.Second], [x.Wall])));
        Assert.Equal(3, e.State.Devices.Count);
        Assert.Single(e.State.Lines);
        Assert.Empty(e.State.PlanObjects);
        Assert.Empty(RouteEditor.CheckIntegrity(e.State));
        e.Undo();
        Assert.Same(x.S, e.State);
    }

    [Fact]
    public void D41_FloorGroupSkipsHiddenAndOtherFloors()
    {
        var x = Make();
        var (s, other) = ProjectCommands.AddFloor(x.S, "Этаж 2", 3);
        (s, var above) = ProjectCommands.AddDevice(s, DeviceType.Camera, other, new(1, 1), 3);
        var g = Group.OfFloor(s, Floor(s));
        Assert.Equal([x.Camera, x.Second, x.Cabinet, x.Far], g.Devices);
        Assert.Equal([x.Wall], g.Objects);
        Assert.Equal([above], Group.OfFloor(s, other).Devices);
        Assert.Equal(1, Of(x.Camera, Guid.NewGuid()).In(s).Count);
    }

    [Fact]
    public void D41_PinnedSegmentAsksBeforeGroupMove()
    {
        var x = Make();
        var s = RouteEditor.SetPinned(x.S, x.S.Lines[x.Inner].Path[1].SegmentId, true);
        var e = new ProjectEditor(s);
        ProjectState Move(ProjectState p) => GroupCommands.Move(p, Of(x.Camera, x.Cabinet), 1, 0);
        var conflict = Assert.Throws<PinConflictException>(() => e.Execute("Перемещение группы", Move));
        Assert.Same(s, e.State);
        e.ExecuteUnpinning("Перемещение группы", Move, conflict);
        Assert.Empty(RouteEditor.CheckIntegrity(e.State));
        e.Undo();
        Assert.Same(s, e.State);
    }

    // ---------- Буфер ----------

    [Fact]
    public void D41_PasteCopiesGroupWithInnerLinesOnly()
    {
        var x = Make();
        var e = new ProjectEditor(x.S);
        var clip = new Clip(x.S, new([x.Camera, x.Second, x.Cabinet], [x.Wall]));
        Pasted? p = null;
        e.Execute("Вставка", s => (p = clip.Paste(s, Floor(s), 0, 20)).State);
        var s = e.State;
        Assert.Empty(RouteEditor.CheckIntegrity(s));
        Assert.Equal(9, s.Devices.Count);
        Assert.Equal(2, p!.Lines);
        Assert.Equal(5, s.Lines.Count);
        Assert.Equal(3, p.Group.Devices.Count); // коммутатор внутри шкафа отдельно не выделяется
        Assert.Equal(2, s.PlanObjects.Count);

        // Новые номера и имена не повторяются.
        Assert.Equal(s.Devices.Count, s.Devices.Values.Select(d => (d.Type, d.Number)).Distinct().Count());
        Assert.Equal(s.Devices.Count, s.Devices.Values.Select(d => d.Name).Distinct().Count());
        Assert.Equal([1, 2, 3, 4, 5], s.Lines.Values.Select(l => l.Number).Order());
        Assert.Equal(5, s.Lines.Values.Select(l => l.Name).Distinct().Count());

        // Адрес, учёт и порты остаются только у исходных.
        Assert.Single(s.Devices.Values, d => d.Info.Ip is not null);
        Assert.Single(s.Devices.Values, d => d.Info.ExternalId is not null);
        Assert.Single(s.Devices.Values, d => d.Info.BusyPorts.Length > 0);
        Assert.Single(s.Lines.Values, l => l.ToPort is not null);
        Assert.Contains(p.Notes, n => n.StartsWith("IP-адреса"));
        Assert.Contains(p.Notes, n => n.Contains("вне группы не скопированы: 1"));

        // Коммутатор лежит в новом шкафу на том же юните.
        var cabinet = s.Devices.Values.Single(d => d.Type == DeviceType.Cabinet && d.Id != x.Cabinet);
        var inside = s.Devices.Values.Single(d => d.Type == DeviceType.Switch && d.Id != x.Switch);
        Assert.Equal((cabinet.Id, 3), (inside.CabinetId!.Value, inside.Info.RackU!.Value));
        Assert.True(EquipmentEditor.InsideOf(inside, cabinet));

        // Трасса копии той же длины.
        var old = x.S.Lines.Keys.ToHashSet();
        var copies = Results(s, s.Lines.Keys.Where(k => !old.Contains(k)));
        var originals = Results(s, x.S.Lines.Values.Where(l => l.FromDeviceId != x.Far).Select(l => l.Id));
        foreach (var (a, b) in originals.Zip(copies)) Assert.Equal(a.Net, b.Net, 6);

        e.Undo();
        Assert.Same(x.S, e.State);
    }

    [Fact]
    public void D41_PasteIntoSecondProjectBringsModelsAndLeavesItsHistory()
    {
        var x = Make();
        var first = new ProjectEditor(x.S);
        var second = new ProjectEditor(ProjectState.CreateNew("Второй"));
        second.Execute("Камера", s => ProjectCommands.AddDevice(s, DeviceType.Camera, Floor(s), new(1, 1), 3).State);
        var untouched = second.State;
        var clip = new Clip(first.State, Of(x.Camera, x.Cabinet));

        // Вставка и отмена в первом проекте второй не меняют.
        first.Execute("Вставка", s => clip.Paste(s, Floor(s), 1, 1).State);
        first.Undo();
        Assert.Same(untouched, second.State);
        Assert.Equal("Камера", second.UndoTitle);

        Pasted? p = null;
        second.Execute("Вставка", s => (p = clip.Paste(s, Floor(s), 0, 0)).State);
        var t = second.State;
        Assert.Same(x.S, first.State);
        Assert.Empty(RouteEditor.CheckIntegrity(t));
        Assert.Equal(2, t.Models.Count);
        var camera = t.Devices.Values.Single(d => d.Name == "Вход");
        Assert.Equal(2, camera.Number);
        Assert.Equal([1, 2, 3], t.Attachments[t.ModelOf(camera)!.PhotoId!.Value].Data);
        // Тип кабеля с тем же названием берётся из второго проекта.
        Assert.Equal(untouched.CableTypes.Count, t.CableTypes.Count);
        Assert.Equal(Utp(t), t.Lines.Values.Single().CableTypeId);
        Assert.All(t.Devices.Keys, id => Assert.False(x.S.Devices.ContainsKey(id)));

        // Файл с вставкой читается без потерь.
        string path = Path.Combine(_dir, "второй.visit");
        VisitFile.Save(path, t);
        Assert.Equal(t.Devices.Count, VisitFile.Load(path).State.Devices.Count);
    }

    [Fact]
    public void D41_UnknownCableAndTrayTypesAreAdded()
    {
        var x = Make();
        var cable = new CableType(Guid.NewGuid(), "Особый кабель", null, null, null, 99);
        var tray = new TrayType(Guid.NewGuid(), "Особый лоток", TrayKind.Tray, 1000, 40, 1.5, 3, null, 99);
        var s = x.S with { CableTypes = x.S.CableTypes.Add(cable.Id, cable), TrayTypes = x.S.TrayTypes.Add(tray.Id, tray) };
        s = s with { Lines = s.Lines.SetItem(x.Inner, s.Lines[x.Inner] with { CableTypeId = cable.Id }) };
        s = RouteEditor.SetSegmentKind(s, s.Lines[x.Inner].Path[1].SegmentId, SegmentKind.Tray, tray.Id);
        var t = new Clip(s, Of(x.Camera, x.Cabinet)).Paste(ProjectState.CreateNew("Второй"), Guid.Empty, 0, 0).State;
        Assert.Equal("Особый кабель", t.CableTypes[t.Lines.Values.Single().CableTypeId].Name);
        Assert.Equal("Особый лоток", t.TrayTypes[t.Segments.Values.Single(y => y.Kind == SegmentKind.Tray).TrayTypeId!.Value].Name);
    }

    [Fact]
    public void D41_ClipKeepsStateOfCopyMomentAndNamesStayFree()
    {
        var x = Make();
        var clip = new Clip(x.S, Of(x.Camera));
        var s = GroupCommands.Delete(x.S, Of(x.Camera)); // как «Вырезать»
        s = clip.Paste(s, Floor(s), 0, 0).State;
        Assert.Single(s.Devices.Values, d => d.Name == "Вход");
        s = clip.Paste(s, Floor(s), 1, 0).State;
        s = clip.Paste(s, Floor(s), 2, 0).State;
        Assert.Equal(["Вход", "Вход 2", "Вход 3"], s.Devices.Values.Select(d => d.Name).Where(n => n.StartsWith("Вход")).Order());
        Assert.Throws<DomainException>(() => new Clip(s, Group.Empty));
    }

    // ---------- Открытые проекты ----------

    [Fact]
    public void D41_OpenProjectsKeepSeparateFilesLocksAndCopies()
    {
        string copies = Path.Combine(_dir, "copies"), a = Path.Combine(_dir, "а.visit"), b = Path.Combine(_dir, "б.visit"), backups = Path.Combine(_dir, "backups");
        VisitFile.Save(a, Make().S);
        VisitFile.Save(b, ProjectState.CreateNew("Второй"));
        var (one, _) = OpenProject.Load(a, a, false, new(copies));
        var (two, _) = OpenProject.Load(b, b, false, new(copies));
        Assert.False(one.ReadOnly || two.ReadOnly);
        Assert.True(ProjectLock.Acquire(a).IsReadOnly);

        one.Editor.Execute("Имя", s => s with { Name = "Правка" });
        two.Autosave();
        Assert.Empty(new RecoveryStore(copies).FindAbandoned()); // без правок копия не нужна
        two.Editor.Execute("Имя", s => s with { Name = "Другая правка" });
        one.Autosave();
        two.Autosave();
        Assert.Equal([a, b], new RecoveryStore(copies).FindAbandoned().Select(c => c.OriginalPath).Order());

        // Запись одного проекта не трогает копию и файл другого.
        one.Save(a, one.Editor.State, backups, false);
        Assert.False(one.Editor.IsDirty);
        Assert.True(two.Editor.IsDirty);
        Assert.Equal(b, new RecoveryStore(copies).FindAbandoned().Single().OriginalPath);
        Assert.Equal("Второй", VisitFile.Load(b).State.Name);

        // Занятый файл не перезаписывается.
        Assert.Throws<VisitFileException>(() => two.Save(a, two.Editor.State, backups, true));
        Assert.Equal(b, two.Path);
        one.Dispose();
        two.Save(a, two.Editor.State, backups, true);
        Assert.Equal(a, two.Path);
        using (var free = ProjectLock.Acquire(b)) Assert.False(free.IsReadOnly);
        two.Dispose();
        Assert.Empty(new RecoveryStore(copies).FindAbandoned());
    }

    [Fact]
    public void D41_ForeignChangeOfFileIsNotOverwritten()
    {
        string a = Path.Combine(_dir, "а.visit");
        VisitFile.Save(a, ProjectState.CreateNew("Было"));
        var (p, _) = OpenProject.Load(a, a, false, new(Path.Combine(_dir, "c")));
        VisitFile.Save(a, ProjectState.CreateNew("Чужое"));
        p.Editor.Execute("Имя", s => s with { Name = "Моё" });
        Assert.Throws<VisitFileConflictException>(() => p.Save(a, p.Editor.State, _dir, false));
        Assert.Equal("Чужое", VisitFile.Load(a).State.Name);
        Assert.True(p.Editor.IsDirty);
        p.Dispose();
    }

    // ---------- Тема ----------

    [Fact]
    public void D41_TextContrastIsAtLeast4_5InBothThemes()
    {
        Assert.Equal(21, Palette.Contrast("#000000", "#FFFFFF"), 6);
        Assert.Equal(4.54, Palette.Contrast("#767676", "#FFFFFF"), 2); // справочное значение WCAG
        foreach (bool dark in new[] { false, true })
            foreach (var (text, back) in Palette.TextPairs)
            {
                double c = Palette.Contrast(Palette.Get(text, dark), Palette.Get(back, dark));
                Assert.True(c >= 4.5, $"{text} на {back}, {(dark ? "тёмная" : "светлая")}: {c:0.00}");
            }
        Assert.Equal(Palette.Tones.Count, Palette.Tones.Select(t => t.Key).Distinct().Count());
    }

    [Fact]
    public void D41_SystemCableAndStatusColorsAreReadable()
    {
        var s = ProjectState.CreateNew("Цвета");
        var colors = Systems.All.Select(Systems.Color).Concat(s.CableTypes.Values.Select(c => c.Color)).ToList();
        var marks = from supply in Enum.GetValues<Supply>() from work in Enum.GetValues<Work>() from m in Statuses.Marks(new() { Supply = supply, Work = work, Condition = Condition.Faulty }) select m.Color;
        foreach (bool dark in new[] { false, true })
            foreach (var back in new[] { "Surface", "Canvas", "Selection" })
                foreach (var c in colors.Concat(marks)) Assert.True(Palette.Contrast(Palette.Readable(c, Palette.Get(back, dark)), Palette.Get(back, dark)) >= 4.5, $"{c} на {back}");
        foreach (var c in colors.Concat(marks)) Assert.True(Palette.Contrast("#FFFFFF", Palette.Fill(c)) >= 4.5, $"белый текст на {c}");
        Assert.Equal("#1D2830", Palette.Readable("#1D2830", "#FFFFFF")); // читаемый цвет не меняется
    }

    [Fact]
    public void D41_HotKeysAreUniqueAndMenuTakesThemFromOneList()
    {
        var all = HotKeys.All;
        Assert.Equal(all.Count, all.Select(k => k.Keys).Distinct().Count());
        Assert.All(all, k => Assert.NotEmpty(k.Text));
        // Одиночные буквы, цифры, правка и удаление не должны мешать вводу текста.
        Assert.DoesNotContain(all, k => k.InField && (k.Keys.Length == 1 || k.Section == "Правка"));

        var file = Path.Combine(AppContext.BaseDirectory, "MainWindow.xaml");
        var items = System.Xml.Linq.XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "MenuItem").ToList();
        Assert.DoesNotContain(items, i => i.Attribute("InputGestureText") is not null);
        var tags = items.Select(i => (string?)i.Attribute("Tag")).OfType<string>().ToList();
        Assert.True(tags.Count >= 20);
        Assert.All(tags, id => Assert.NotEqual("", HotKeys.Of(id)));
    }

    [Fact]
    public void D41_WindowTakesColorsFromPalette()
    {
        var known = Palette.Tones.Select(t => t.Key).ToHashSet();
        foreach (var name in new[] { "MainWindow.xaml", "App.xaml", "Controls.xaml" })
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));
            Assert.DoesNotMatch("\"#[0-9A-Fa-f]{6,8}\"|\"(White|Black|Gray|LightGray)\"", text);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{DynamicResource (\w+)\}")) Assert.Contains(m.Groups[1].Value, known);
        }
    }
}
