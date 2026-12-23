using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Команды этапа 4: смета, цены, утверждение и выпуск документов.</summary>
public partial class MainWindow
{
    private static readonly string XlsxFilter = Tr.T("Книга Excel (*.xlsx)|*.xlsx");

    /// <summary>Рабочий вариант. Утверждённая редакция не меняется, поэтому команды правки её не принимают.</summary>
    private EstimateVariant Working => _vm.Variant ?? throw new DomainException(_vm.Revision is null ? Tr.T("Сначала создайте вариант сметы.") : Tr.T("Утверждённая редакция не меняется. Выберите рабочий вариант или откройте новую редакцию: команда «Новая редакция» на вкладке «Выпуск»."));

    private void EditVariant(string title, Func<Window, ProjectState, EstimateVariant, ProjectState?> ask) => Run(() =>
    {
        var v = Working;
        Edit($"{title}, «{v.Name}»", (o, s) => ask(o, s, v));
    });

    private T Busy<T>(Func<T> work)
    {
        try { Mouse.OverrideCursor = Cursors.Wait; return work(); }
        finally { Mouse.OverrideCursor = null; }
    }

    private void OnTable(object sender, SelectionChangedEventArgs e)
    {
        // Событие всплывает и от таблиц внутри вкладок.
        if (ReferenceEquals(e.OriginalSource, Tabs) && Tabs.SelectedItem is TabItem t && _vm is not null) _vm.Table = (string)t.Tag;
    }

    private void ShowTab(string tag) => Tabs.SelectedItem = Tabs.Items.OfType<TabItem>().First(t => (string)t.Tag == tag);

    // ---------- Варианты ----------

    private void OnNewVariant(object sender, RoutedEventArgs e) => Run(() =>
    {
        string template = Tr.T("шаблон VISIT SERVICE");
        var s = _vm.State;
        var all = s.Estimates.Values.OrderBy(v => v.Order).ToList();
        string free = EstimateEditor.Usual.OrderBy(n => n != "Стандарт").FirstOrDefault(n => all.All(v => v.Name != n)) ?? $"Вариант {all.Count + 1}";
        var id = Guid.Empty;
        var next = FormDialog.Ask(this, Tr.T("Новый вариант сметы"), Tr.T("Копия хранит свои цены, расценки, условия и замены моделей: дальше варианты меняются независимо. Количества всегда берутся из проекта."), Tr.T("Создать"),
            [new(Tr.T("Название"), free), new(Tr.T("На основе"), _vm.Variant?.Name ?? template, [.. all.Select(v => v.Name), template])], a =>
            {
                var from = all.FirstOrDefault(v => v.Name == a[1]) ?? _vm.Prices.Template.Estimate;
                (var start, id) = NewVariant(s, a[0], from);
                return start;
            });
        if (next is null || !_vm.Try(Tr.T("Новый вариант сметы"), _ => next)) return;
        _vm.EditionId = id;
        ShowTab("estimate");
    });

    /// <summary>Создаёт вариант сметы. Вместе с первым в проект приходят реквизиты и логотип из шаблона.</summary>
    private (ProjectState State, Guid Id) NewVariant(ProjectState s, string name, EstimateVariant from)
    {
        if (s.Proposal is null)
        {
            var t = _vm.Prices.Template;
            var logo = t.Logo is null ? null : new Attachment(Guid.NewGuid(), t.LogoName, VisitFile.Hash(t.Logo), t.Logo.LongLength) { Data = t.Logo };
            s = s with { Proposal = t.Company with { Id = Guid.NewGuid(), LogoId = logo?.Id }, Attachments = logo is null ? s.Attachments : s.Attachments.Add(logo.Id, logo) };
        }
        return EstimateEditor.Create(s, name, from);
    }

    private void OnRenameVariant(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        if (InputDialog.Ask(this, Tr.T("Название варианта"), Tr.T("Применить"), (Tr.T("Название"), v.Name)) is { } a) _vm.Try(Tr.T("Название варианта"), s => EstimateEditor.Rename(s, v.Id, a[0]));
    });

    private void OnDeleteVariant(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        if (_vm.Confirm(Tr.F($"Удалить вариант «{v.Name}» с его ценами, расценками и правками? Утверждённые редакции сохранятся."))) _vm.Try(Tr.T("Удаление варианта"), s => s with { Estimates = s.Estimates.Remove(v.Id) });
    });

    private void OnCompare(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.Editions.Count < 2) throw new DomainException(Tr.T("Для сравнения нужны два варианта или утверждённая редакция."));
        EstimateDialogs.Compare(this, _vm);
    });

    private void OnRates(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Расценки работ"), TableDialog.Rates);
    private void OnConditionTable(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Условия сложности"), TableDialog.Conditions);
    private void OnExtras(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Транспорт и аренда"), TableDialog.Extras);
    private void OnCrew(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Бригада"), TableDialog.Crew);
    private void OnVariantPrices(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Цены"), TableDialog.VariantPrices);
    private void OnSupplies(object sender, RoutedEventArgs e) => Run(() => Edit(Tr.T("Материалы, которые уже есть"), (o, s) => TableDialog.Supplies(o, s, _vm.Materials)));

    private void OnSettings(object sender, RoutedEventArgs e) => EditVariant(Tr.T("Наценки и налог"), (owner, s, v) =>
    {
        var x = v.Settings;
        string[] tax = [Tr.T("без налога"), Tr.T("сверх цены"), Tr.T("включён в цену")];
        static decimal Number(string text, string what, decimal min = 0) => TableDialog.Dec(text, what, min) ?? 0;
        return FormDialog.Ask(owner, Tr.F($"Условия расчёта, вариант «{v.Name}»"), Tr.T("Наценка строки заменяет общую. Скидка применяется после наценки и коэффициентов. Программа не подставляет ставку налога: введите свою."), Tr.T("Применить"),
        [
            new(Tr.T("Наценка на оборудование, %"), TableDialog.M(x.EquipmentMarkup)), new(Tr.T("Наценка на материалы, %"), TableDialog.M(x.MaterialMarkup)), new(Tr.T("Наценка на работы, %"), TableDialog.M(x.WorkMarkup)), new(Tr.T("Общая скидка, %"), TableDialog.M(x.Discount)),
            new(Tr.T("Налог"), tax[(int)x.Tax], tax), new(Tr.T("Название налога"), x.TaxName), new(Tr.T("Ставка налога, %"), TableDialog.M(x.TaxRate)), new(Tr.T("Непредвиденные расходы, % себестоимости"), TableDialog.M(x.Contingency)), new(Tr.T("Часов в смене"), TableDialog.M(x.ShiftHours)),
            new(Tr.T("Оборудование покупает"), x.CustomerSupplies ? Tr.T("заказчик") : Tr.T("исполнитель"), [Tr.T("исполнитель"), Tr.T("заказчик")]), new(Tr.T("Платежи: название = процент"), string.Join("\n", x.Payments.Select(p => $"{p.Name} = {p.Percent:0.##}")), null, 4),
        ], a =>
        {
            var payments = a[10].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.LastIndexOf('=') is > 0 and var at && Pricing.TryNumber(l[(at + 1)..], out var p) && p > 0 ? new PaymentPart(l[..at].Trim(), p) : throw new DomainException(Tr.F($"Платёж «{l}»: напишите «Аванс = 70»."))).ToImmutableArray();
            if (!payments.IsEmpty && payments.Sum(p => p.Percent) != 100) throw new DomainException(Tr.F($"Платежи составляют {payments.Sum(p => p.Percent):0.##} %, нужно 100 %."));
            var next = new EstimateSettings
            {
                EquipmentMarkup = Number(a[0], Tr.T("Наценка на оборудование"), -100), MaterialMarkup = Number(a[1], Tr.T("Наценка на материалы"), -100), WorkMarkup = Number(a[2], Tr.T("Наценка на работы"), -100), Discount = Number(a[3], Tr.T("Скидка")),
                Tax = (TaxMode)Array.IndexOf(tax, a[4]), TaxName = a[5].Length > 0 ? a[5] : "Налог", TaxRate = Number(a[6], Tr.T("Ставка налога")), Contingency = Number(a[7], Tr.T("Непредвиденные расходы")), ShiftHours = Number(a[8], Tr.T("Часов в смене"), 0.5m), CustomerSupplies = a[9] == Tr.T("заказчик"), Payments = payments,
            };
            if (next.Discount > 100 || next.ShiftHours is <= 0 or > 24) throw new DomainException(Tr.T("Скидка — до 100 %, смена — до 24 часов."));
            if (next.Tax != TaxMode.None && next.TaxRate == 0) throw new DomainException(Tr.T("Введите ставку налога или выберите «без налога»."));
            return EstimateEditor.Update(s, v.Id, y => y with { Settings = next });
        });
    });

    private void OnConditions(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var s = _vm.State;
        var id = _vm.Selection.Id;
        (string? Name, IReadOnlyList<Guid> Ids) at = _vm.Selection.Kind switch
        {
            SelectionKind.Device => (Tr.F($"Выделено: {s.Devices[id].Name}"), [id]),
            SelectionKind.Segment => (Tr.T("Выделенный участок трассы"), [id]),
            SelectionKind.PlanObject => (Tr.F($"Выделено: {s.PlanObjects[id].Name}"), [id]),
            SelectionKind.Line => (Tr.F($"Вся трасса линии {s.Lines[id].Name}"), [.. s.Lines[id].Path.Select(p => p.SegmentId).Distinct()]),
            _ => (null, []),
        };
        if (EstimateDialogs.Conditions(this, _vm, v, at.Name, at.Ids) is { } next) _vm.Try(Tr.T("Условия работ"), _ => next);
    });

    private void OnSubstitute(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var s = _vm.State;
        var used = s.Devices.Values.Where(d => d.IsActive() && d.Info.ModelId is not null).GroupBy(d => d.Info.ModelId!.Value).ToDictionary(g => g.Key, g => g.Count());
        var now = v.Substitutions.ToDictionary(x => x.ModelId, x => x.Model);
        var rows = s.Models.Values.Where(m => used.ContainsKey(m.Id)).OrderBy(m => m.Type).ThenBy(m => m.Title).SelectMany(m => now.ContainsKey(m.Id) ? new[] { (Model: m, Back: true), (Model: m, Back: false) } : [(Model: m, Back: false)]).Select(x => new Tuple<EquipmentModel, bool>(x.Model, x.Back)).ToList();
        if (rows.Count == 0) throw new DomainException(Tr.T("Выберите модели у устройств проекта: заменять пока нечего."));
        if (PickDialog.Ask(this, Tr.F($"Замены моделей, вариант «{v.Name}»"), Tr.T("Замена действует только в этом варианте. Модели проекта и другие варианты не меняются."), [(Tr.T("Модель проекта"), 260), (Tr.T("Шт."), 45), (Tr.T("В этом варианте"), 260), (Tr.T("Действие"), 190)], rows,
            x => [x.Item1.Title, $"{used[x.Item1.Id]}", now.GetValueOrDefault(x.Item1.Id)?.Title ?? Tr.T("как в проекте"), x.Item2 ? Tr.T("вернуть модель проекта") : Tr.T("выбрать замену")], Tr.T("Далее")) is not { } row) return;
        EquipmentModel? to = null;
        if (!row.Item2 && (to = CatalogWindow.Pick(this, _vm, row.Item1.Type)) is null) return;
        var next = EstimateEditor.Substitute(s, v.Id, row.Item1.Id, to);
        // Инженер видит, как замена влияет на расчёты, до её применения.
        int Critical(ProjectState x) => EngineeringCheck.Run(EstimateEditor.Applied(x, x.Estimates[v.Id])).Count(i => i.Severity == Severity.Critical);
        var (before, after) = Busy(() => (Estimator.Calculate(s, v).Finance, Estimator.Calculate(next, next.Estimates[v.Id]).Finance));
        var unknown = after.Missing.Except(before.Missing).ToList();
        string incomplete = unknown.Count == 0 ? "" : Tr.F($"\nСТОИМОСТЬ НЕПОЛНАЯ, новая сумма занижена:\n{string.Join("\n", unknown.Take(5).Select(m => $"  {m}"))}");
        if (_vm.Confirm(Tr.F($"{row.Item1.Title} → {(to ?? row.Item1).Title}\n\nСмета: {Money.Show(before.Total)} → {Money.Show(after.Total)}{incomplete}\nКритических замечаний по оборудованию варианта: {Critical(s)} → {Critical(next)}\n\nПрименить?"))) _vm.Try(Tr.T("Замена модели в варианте"), _ => next);
    });

    // ---------- Строки ----------

    private EstimateRow SelectedRow() => (_vm.SelectedEstimate ?? throw new DomainException(Tr.T("Выделите строку сметы."))).R;
    private static readonly string[] Sections = [Tr.T("Оборудование"), Tr.T("Материалы"), Tr.T("Работы"), Tr.T("Прочее")];

    // Система строки хранится по-русски: она печатается в смете и КП.
    private static readonly string[] SystemNames = [Materials.Shared, .. Systems.All.Select(k => Systems.Name(k))];

    private Field[] ManualFields(ManualRow r) =>
    [
        new(Tr.T("Раздел"), Sections[(int)r.Section], Sections), new(Tr.T("Система"), Tr.Text(r.System), [.. Tr.Text(SystemNames)]), new(Tr.T("Наименование"), r.Name), new(Tr.T("Единица"), r.Unit), new(Tr.T("Количество"), TableDialog.M(r.Quantity)),
        new(Tr.T("Наша цена за единицу, ₸"), TableDialog.M(r.Cost)), new(Tr.T("Цена клиента, ₸ (пусто — с наценкой)"), TableDialog.M(r.Price)), new(Tr.T("Служебная пометка"), r.Note),
    ];

    private static ManualRow ReadManual(ManualRow r, string[] a) => a[2].Length == 0 || TableDialog.Dec(a[4], Tr.T("Количество")) is not > 0 ? throw new DomainException(Tr.T("Укажите наименование и количество больше нуля.")) : r with
    {
        Section = (Section)Array.IndexOf(Sections, a[0]), System = Tr.Stored(a[1], SystemNames), Name = a[2], Unit = a[3], Quantity = TableDialog.Dec(a[4], Tr.T("Количество"))!.Value, Cost = TableDialog.Dec(a[5], Tr.T("Наша цена")), Price = TableDialog.Dec(a[6], Tr.T("Цена клиента")), Note = a[7],
    };

    private void OnEditRow(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (e is MouseButtonEventArgs m && PickDialog.Ancestor<DataGridRow>(m.OriginalSource as DependencyObject) is null) return;
        var v = Working;
        var r = SelectedRow();
        if (r.Key.StartsWith("extra|", StringComparison.Ordinal)) { OnExtras(this, e); return; }
        if (r.Key.StartsWith("manual|", StringComparison.Ordinal) && v.Manual.FirstOrDefault(x => $"manual|{x.Id}" == r.Key) is { } own)
        {
            if (FormDialog.Ask(this, Tr.T("Строка, добавленная вручную"), "", Tr.T("Применить"), ManualFields(own), a => ReadManual(own, a)) is { } changed) _vm.Try(Tr.F($"Строка сметы: {changed.Name}"), s => EstimateEditor.Update(s, v.Id, x => x with { Manual = x.Manual.Replace(own, changed) }));
            return;
        }
        var old = v.Edits.FirstOrDefault(x => x.Key == r.Key) ?? new RowEdit(r.Key);
        string cost = r.HasCost ? Tr.T("Закупочная цена, ₸") : Tr.T("Себестоимость работы считается по бригаде");
        var next = FormDialog.Ask(this, r.Name, Tr.F($"Пустое поле — действует расчёт. Сейчас: {r.Quantity:0.##} {r.Unit}, цена клиента {Money.Show(r.Price)}, наценка {r.Markup:0.##} %, скидка {r.Discount:0.##} %, сумма {Money.Show(r.Amount)}.\nПо проекту: {r.ProjectQuantity:0.##} {r.Unit} ({r.Basis})."), Tr.T("Применить"),
        [
            new(Tr.F($"Количество, {r.Unit}"), TableDialog.M(old.Quantity)), new(Tr.T("Цена клиента до скидки, ₸ (без наценки и коэффициентов)"), TableDialog.M(old.Price)), .. r.HasCost ? new[] { new Field(cost, TableDialog.M(old.Cost)) } : [],
            new(Tr.T("Своя наценка, %"), TableDialog.M(old.Markup)), new(Tr.T("Своя скидка, %"), TableDialog.M(old.Discount)), new(Tr.T("Служебная пометка"), old.Note),
        ], a =>
        {
            int k = r.HasCost ? 1 : 0;
            var x = old with { Removed = false, Quantity = TableDialog.Dec(a[0], Tr.T("Количество")), Price = TableDialog.Dec(a[1], Tr.T("Цена клиента")), Cost = r.HasCost ? TableDialog.Dec(a[2], Tr.T("Закупочная цена")) : null, Markup = TableDialog.Dec(a[2 + k], Tr.T("Наценка"), -100), Discount = TableDialog.Dec(a[3 + k], Tr.T("Скидка"), 0, 100), Note = a[4 + k] };
            EstimateEditor.SetEdit(_vm.State, v.Id, r.Key, _ => x);
            return x;
        });
        if (next is not null && next != old) _vm.Try(Tr.F($"Строка сметы: {r.Name}"), s => EstimateEditor.SetEdit(s, v.Id, r.Key, _ => next));
    });

    private sealed record Source(string Kind, string Name, string Price, string From, ManualRow Row);

    private void OnAddRow(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var list = new List<Source> { new(Tr.T("своя"), Tr.T("Пустая строка"), "", "", new(Guid.NewGuid(), Section.Work, Materials.Shared, "", "шт", 1, null, null, null, "")) };
        list.AddRange(v.Rates.Where(r => r.Basis == WorkBasis.Manual).Select(r => new Source(Tr.T("работа"), r.Name, r.Rate is { } p ? $"{p:#,0.##} ₸" : Tr.T("ставка не задана"), Tr.T("расценки варианта"), new(Guid.NewGuid(), Section.Work, Materials.Shared, r.Name, r.Unit, 1, null, r.Rate, null, ""))));
        list.AddRange(_vm.PriceBook.Current.OrderBy(x => x.Supplier).ThenBy(x => x.Name).Select(x => Pricing.Offer(_vm.PriceBook, x, true, today)).Select(o => new Source(Tr.T("прайс"), o.Item.Title,
            o.Tenge is { } t ? $"{t:#,0.##} ₸" : Tr.F($"{o.Price:0.##} {o.Item.Currency}, нет курса"), $"{o.Item.Supplier}, {o.Item.PriceDate:dd.MM.yyyy}", _vm.Goods.Of(o.Item.Id) is { } g ? _vm.Goods.Row(g, 1)
                : new(Guid.NewGuid(), Section.Material, Materials.Shared, o.Item.Title, o.Item.Unit is { Length: > 0 } u ? u : "шт", 1, o.Tenge, null, null, $"прайс {o.Item.Supplier} от {o.Item.PriceDate:dd.MM.yyyy}") { Supplier = new(o.Item.Supplier, o.Item.Article) })));
        if ((list.Count == 1 ? list[0] : PickDialog.Ask(this, Tr.T("Что добавить"), Tr.T("Строка добавится только в этот вариант."), [(Tr.T("Вид"), 60), (Tr.T("Наименование"), 330), (Tr.T("Цена"), 130), (Tr.T("Источник"), 220)], list, x => [x.Kind, x.Name, x.Price, x.From], Tr.T("Далее"))) is not { } from) return;
        if (FormDialog.Ask(this, Tr.T("Новая строка сметы"), "", Tr.T("Добавить"), ManualFields(from.Row), a => ReadManual(from.Row, a)) is not { } row) return;
        if (_vm.Try(Tr.F($"Строка сметы: {row.Name}"), s => EstimateEditor.AddManual(s, v.Id, row))) _vm.SelectedEstimate = _vm.EstimateRows.FirstOrDefault(x => x.R.Key == $"manual|{row.Id}");
    });

    private void OnRemoveRow(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var r = SelectedRow();
        if (_vm.SelectedEstimate!.Removed) throw new DomainException(Tr.T("Строка уже удалена. «Как в проекте» вернёт её."));
        _vm.Try(Tr.F($"Удаление из сметы: {r.Name}"), s => EstimateEditor.RemoveRow(s, v.Id, r.Key));
    });

    private void OnResetRow(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var r = SelectedRow();
        if (v.Edits.All(x => x.Key != r.Key)) throw new DomainException(Tr.T("Ручных правок у этой строки нет."));
        _vm.Try(Tr.F($"Без ручных правок: {r.Name}"), s => EstimateEditor.SetEdit(s, v.Id, r.Key, _ => new(r.Key)));
    });

    // ---------- Прайсы и курсы ----------

    private void WithFile(string title, Action<string, byte[]> read)
    {
        var d = new OpenFileDialog { Filter = XlsxFilter, Title = title };
        if (d.ShowDialog(this) != true) return;
        try { read(Path.GetFileName(d.FileName), File.ReadAllBytes(d.FileName)); }
        catch (Exception x) when (x is DomainException or VisitFileException or IOException or UnauthorizedAccessException) { Warn(Tr.Text(x.Message)); }
    }

    private void OnImportPrices(object sender, RoutedEventArgs e) => Run(() => WithFile(Tr.T("Прайс поставщика"), (name, data) =>
    {
        if (EstimateDialogs.Import(this, Xlsx.Read(data), name) is not { } items) return;
        _vm.Prices.Save(_vm.Prices.Book.Import(items));
        _vm.Status = Tr.F($"Загружено из {name}: {items.Count} строк. Цены сметы не изменились: перенесите их командой «Подобрать цены поставщиков».");
        if (_vm.Variant is not null && _vm.Confirm(Tr.F($"Загружено строк: {items.Count}.\n\nПодобрать цены для варианта «{_vm.Variant.Name}» сейчас?"))) OnMatchPrices(this, e);
    }));

    private void OnMatchPrices(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var targets = Pricing.Targets(_vm.State, v);
        if (targets.Count == 0) throw new DomainException(Tr.T("В смете нет позиций с закупочной ценой: выберите модели оборудования или проложите кабель."));
        if (_vm.PriceBook.Items.Count == 0) throw new DomainException(Tr.T("Прайсы не загружены: команда «Загрузить прайс поставщика» на вкладке «Смета»."));
        if (EstimateDialogs.Match(this, _vm.PriceBook, targets) is not { } chosen) return;
        if (_vm.Try(Tr.T("Цены поставщиков"), s => chosen.Aggregate(s, (x, c) => EstimateEditor.SetPrice(x, v.Id, Pricing.Snapshot(c.Target, c.Offer))))) _vm.Status = Tr.F($"Перенесено цен: {chosen.Count}. Утверждённые редакции и другие варианты не изменились.");
    });

    private void SaveRates(PriceBook book)
    {
        try { _vm.Prices.Save(book); _vm.Status = Tr.T("Курсы сохранены. Цены, уже перенесённые в смету, не изменились."); }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    }

    private void OnCurrency(object sender, RoutedEventArgs e) => Run(() => { if (TableDialog.CurrencyRates(this, _vm.Prices.Book) is { } book) SaveRates(book); });

    private void OnImportRates(object sender, RoutedEventArgs e) => Run(() => WithFile(Tr.T("Курсы валют"), (name, data) =>
    {
        var rates = Pricing.ParseRates(Xlsx.Read(data), $"файл {name}");
        if (rates.Count == 0) throw new DomainException(Tr.T("Курсы не найдены. Нужны столбцы: валюта, дата, курс, при необходимости — единиц и направление."));
        if (_vm.Confirm(Tr.F($"Курсы из {name}:\n{string.Join("\n", rates.Take(20).Select(r => $"{r.Date:dd.MM.yyyy}: {r.Text}"))}{(rates.Count > 20 ? Tr.F($"\n…и ещё {rates.Count - 20}") : "")}\n\nЗаписать?"))) SaveRates(_vm.Prices.Book.Import(rates));
    }));

    // ---------- Предложение ----------

    private void OnProposal(object sender, RoutedEventArgs e) => Run(() =>
    {
        var p = _vm.State.Proposal ?? _vm.Prices.Template.Company with { Id = Guid.NewGuid(), LogoId = null };
        var next = FormDialog.Ask(this, Tr.T("Реквизиты и условия предложения"), Tr.T("Служебные заметки и поля сметы с закупкой в файлы для заказчика не попадают."), Tr.T("Применить"),
        [
            new(Tr.T("Исполнитель"), p.Company), new(Tr.T("БИН или ИИН"), p.Bin), new(Tr.T("Адрес"), p.Address), new(Tr.T("Телефон"), p.Phone), new(Tr.T("Электронная почта"), p.Email), new(Tr.T("Банковские реквизиты"), p.Bank, null, 3), new(Tr.T("Заказчик"), p.Customer), new(Tr.T("Объект"), p.Object), new(Tr.T("Номер предложения"), p.Number),
            new(Tr.T("Действует, дней (пусто — не указывать)"), p.ValidDays > 0 ? $"{p.ValidDays}" : ""), new(Tr.T("Срок работ"), p.Term), new(Tr.T("Гарантия"), p.Warranty), new(Tr.T("Условия"), p.Terms, null, 3), new(Tr.T("Служебные заметки (не для заказчика)"), p.ServiceNotes, null, 3),
        ], a => p with
        {
            Company = a[0].Length > 0 ? a[0] : throw new DomainException(Tr.T("Укажите исполнителя.")), Bin = a[1], Address = a[2], Phone = a[3], Email = a[4], Bank = a[5], Customer = a[6], Object = a[7], Number = a[8],
            ValidDays = a[9].Trim().Length == 0 ? 0 : int.TryParse(a[9], out int n) && n is > 0 and <= 3650 ? n : throw new DomainException(Tr.T("Срок действия — целое число дней.")), Term = a[10], Warranty = a[11], Terms = a[12], ServiceNotes = a[13],
        }, 560);
        if (next is not null) _vm.Try(Tr.T("Реквизиты предложения"), s => s with { Proposal = next });
    });

    private void OnLogo(object sender, RoutedEventArgs e) => Run(() =>
    {
        var d = new OpenFileDialog { Filter = Tr.T("Изображение (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"), Title = Tr.T("Логотип для документов") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            byte[] data = File.ReadAllBytes(d.FileName);
            if (data.Length > 5_000_000) throw new DomainException(Tr.T("Логотип больше 5 МБ. Уменьшите изображение."));
            if (ReportFiles.ImageSize(data) is null) throw new DomainException(Tr.T("Файл не похож на PNG или JPEG."));
            data = LogoImage.Normalize(data);
            var file = new Attachment(Guid.NewGuid(), Path.ChangeExtension(Path.GetFileName(d.FileName), ".png"), VisitFile.Hash(data), data.LongLength) { Data = data };
            _vm.Try(Tr.T("Логотип"), s =>
            {
                var p = s.Proposal ?? Proposal.Empty;
                // Прежний логотип остаётся в проекте, если с ним утверждена редакция.
                var files = p.LogoId is { } old && s.Revisions.Values.All(r => r.Proposal.LogoId != old) ? s.Attachments.Remove(old) : s.Attachments;
                return s with { Attachments = files.Add(file.Id, file), Proposal = p with { LogoId = file.Id } };
            });
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Warn(Tr.Text(x.Message)); }
    });

    private byte[]? Logo(Proposal p) => p.LogoId is { } id ? _vm.State.Attachments.GetValueOrDefault(id)?.Data : null;

    private void OnSaveTemplate(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var p = _vm.State.Proposal ?? Proposal.Empty;
        if (!_vm.Confirm(Tr.F($"Расценки, условия, наценки варианта «{v.Name}», реквизиты и логотип станут шаблоном для новых проектов. Прежний шаблон заменится. Цены, заказчик и правки строк в шаблон не попадут.\n\nСохранить?"))) return;
        try
        {
            _vm.Prices.Save(new EstimateTemplate(new EstimateVariant(Guid.NewGuid(), v.Name, 1) { Settings = v.Settings, Rates = v.Rates, Conditions = v.Conditions },
                p with { Customer = "", Object = "", Number = "", ServiceNotes = "", LogoId = null }, Logo(p), p.LogoId is { } id ? _vm.State.Attachments.GetValueOrDefault(id)?.FileName ?? "" : ""));
            _vm.Status = Tr.T("Шаблон сметы сохранён на этом компьютере.");
        }
        catch (VisitFileException x) { Warn(Tr.Text(x.Message)); }
    });

    // ---------- Проверка, утверждение, выпуск ----------

    private async void OnCheckProject(object sender, RoutedEventArgs e)
    {
        App.CommitFocusedInput();
        var s = _vm.State;
        _vm.Status = Tr.T("Проверка проекта…");
        try
        {
            var found = await Task.Run(() => CheckReport.Create(s));
            _vm.Report = CheckReport.Newer(_vm.Report, found, _vm.State);
            if (!ReferenceEquals(_vm.Report, found)) { _vm.Status = Tr.T("Проект изменился во время проверки. Результат не показан: проверьте ещё раз."); return; }
            ShowTab("issues");
            var verdict = ReleasePolicy.Evaluate(_vm.State, found);
            _vm.Status = verdict.Final ? Tr.T("Проверен весь проект. Окончательные документы разрешены.") : Tr.F($"Проверен весь проект. Пока возможен только черновик, причин: {verdict.Blocks.Count}.");
        }
        catch (DomainException x) { _vm.Status = Tr.Text(x.Message); }
    }

    private void OnShowRow(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.SelectedIssue is not { Target: IssueTarget.Estimate } i) return;
        ShowTab("estimate");
        _vm.ShowRow(i);
        if (_vm.SelectedEstimate is { } row) Dispatcher.BeginInvoke(() => EstimateGrid.ScrollIntoView(row));
    });

    private void OnDecide(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.SelectedIssue is not { } i) return;
        if (FormDialog.Ask(this, Tr.T("Решение инженера"), Tr.F($"{Shown.Object(i)}: {Tr.Text(i.Reason)}.\nФакт: {Tr.Text(i.Fact)}. Предел: {Tr.Text(i.Limit)}.\n\nРешение относится к этому факту и пределу: если они изменятся, понадобится новое. Отмена правок его не убирает."), Tr.T("Записать"), [new(Tr.T("Решение"), i.Decision, null, 3)],
            a => ReleasePolicy.Decide(_vm.State, i, a[0], DateTimeOffset.Now) is null ? null! : a[0]) is { } text) _vm.Record(Tr.T("Решение инженера записано"), s => ReleasePolicy.Decide(s, i, text, DateTimeOffset.Now));
    });

    private static string Reasons(IReadOnlyList<string> blocks) => string.Join("\n", blocks.Take(8).Select(b => $"• {Tr.Block(b)}")) + (blocks.Count > 8 ? Tr.F($"\n…и ещё {blocks.Count - 8}") : "");

    private void OnApprove(object sender, RoutedEventArgs e) => Run(() =>
    {
        var v = Working;
        var s = _vm.State;
        var report = Busy(() => CheckReport.Create(s));
        _vm.Report = report;
        var verdict = ReleasePolicy.Evaluate(s, report);
        var total = Estimator.Calculate(s, v).Finance;
        if (!_vm.Confirm(Tr.F($"Утвердить вариант «{v.Name}» на {Money.Show(total.Total)}?\n\nРедакция сохранит количества, цены, условия и реквизиты и больше не изменится. Новые условия вносятся в новую рабочую редакцию.\n\n")
            + (verdict.Final ? Tr.T("Проверка пройдена: по редакции можно выпустить окончательные документы.") : Tr.F($"По этой редакции будет разрешён ТОЛЬКО ЧЕРНОВИК:\n{Reasons(verdict.Blocks)}")))) return;
        ApprovedEstimate? done = null;
        if (!_vm.Record(Tr.F($"Утверждён вариант «{v.Name}»"), x => { (x, done) = EstimateEditor.Approve(x, v.Id, report, VisitFile.Fingerprint(x), DateTimeOffset.Now); return x; })) return;
        _vm.EditionId = done!.Id;
        ShowTab("estimate");
        _vm.Status = Tr.F($"Сохранена редакция {done.Number}. Не забудьте сохранить проект.");
    });

    private void OnReopen(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.Revision is not { } r) throw new DomainException(Tr.T("Выберите утверждённую редакцию в списке на вкладке «Смета»."));
        var id = Guid.Empty;
        if (!_vm.Try(Tr.F($"Новая рабочая редакция из ред. {r.Number}"), s => { (s, id) = EstimateEditor.Reopen(s, r.Id); return s; })) return;
        _vm.EditionId = id;
        _vm.Status = Tr.T("Открыта рабочая редакция с прежними ценами и условиями. Разницу показывает «Сравнить варианты и редакции».");
    });

    private void OnRelease(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (_vm.Estimate is not { } r) throw new DomainException(Tr.T("Сначала создайте вариант сметы."));
        var s = _vm.State;
        var rev = _vm.Revision;
        var source = rev?.Source ?? _vm.Variant!;
        var p = rev?.Proposal ?? s.Proposal ?? Proposal.Empty;
        bool draft = rev is not { Final: true };
        string note = rev is null ? Tr.T("Рабочая редакция: файлы получат пометку «Черновик». Окончательные документы выпускаются по утверждённой редакции.") : rev.Final ? Tr.F($"{Tr.Text(rev.Title)}: окончательные документы.") : Tr.F($"{Tr.Text(rev.Title)}: только черновик.\n{Reasons(rev.Blocks)}");
        if (EstimateDialogs.Release(this, r, 0, note) is not { } c) return;
        var folder = new OpenFolderDialog { Title = Tr.T("Папка для документов") };
        if (folder.ShowDialog(this) != true) return;
        var day = DateOnly.FromDateTime(rev?.ApprovedAt.LocalDateTime ?? DateTime.Today);
        string edition = rev is null ? "Рабочая редакция" : $"Редакция {rev.Number}", tail = $"{r.Name}, {edition.ToLowerInvariant()}";
        try
        {
            var files = Busy(() =>
            {
                var report = _vm.Report is { } known && ReferenceEquals(known.State, s) ? known : CheckReport.Create(s);
                switch (c.Document)
                {
                    case 1:
                        IReadOnlyList<string> blocks = rev?.Blocks ?? (IReadOnlyList<string>)ReleasePolicy.Evaluate(s, report).Blocks;
                        return Releases.Build(InternalDocument.Create(r, p, day, edition, blocks, report.Issues, [.. s.Decisions.Values]), Releases.SafeName($"ВНУТРЕННЯЯ смета — {tail}"), c.Formats, null);
                    case 2:
                        // Сравнение считается по рабочим вариантам, поэтому пометку определяет текущая проверка.
                        if (s.Estimates.Count < 2) throw new DomainException(Tr.T("Для сравнения нужны хотя бы два варианта."));
                        draft = !ReleasePolicy.Evaluate(s, report).Final;
                        rev = null;
                        var all = s.Estimates.Values.OrderBy(v => v.Order).Select(v => (Variant: v, Result: Estimator.Calculate(s, v))).ToList();
                        p = s.Proposal ?? Proposal.Empty;
                        var hidden = new InternalSecrets([.. all.SelectMany(x => InternalSecrets.From(x.Result, p, x.Variant, s).Texts).Distinct()]);
                        return Releases.Build(VariantComparison.Create(s, all, p, Logo(p), DateOnly.FromDateTime(DateTime.Today), draft), "Сравнение вариантов", c.Formats, hidden);
                    default:
                        var secrets = InternalSecrets.From(r, p, source, s);
                        var parts = c.Each ? r.Systems.Select(x => (string?)x.System).Prepend(null) : [c.System];
                        return [.. parts.SelectMany(system => Releases.Build(ClientOffer.Create(r, p, Logo(p), day, edition, draft, system).ToReport(), Releases.SafeName($"КП{(p.Number.Length > 0 ? $" {p.Number}" : "")} — {tail}{(system is null ? "" : $", {system}")}"), c.Formats, secrets))];
                }
            });
            var exist = files.Where(f => File.Exists(Path.Combine(folder.FolderName, f.Name))).Select(f => f.Name).ToList();
            if (exist.Count > 0 && !_vm.Confirm(Tr.F($"В папке уже есть:\n{string.Join("\n", exist)}\n\nЗаменить?"))) return;
            Releases.Save(folder.FolderName, files);
            bool client = c.Document != 1;
            string title = c.Document switch { 0 => "Коммерческое предложение", 1 => "Внутренняя смета", _ => "Сравнение вариантов" };
            _vm.Record(Tr.F($"Выпущено: {Tr.Low(title)}, файлов {files.Count}"), x =>
            {
                var record = new ReleaseRecord(Guid.NewGuid(), DateTimeOffset.Now, title, client, draft, rev?.Id, c.Document == 2 ? "все варианты" : r.Name, rev?.Fingerprint ?? VisitFile.Fingerprint(x), [.. files.Select(f => new ReleasedFile(f.Name, VisitFile.Hash(f.Data)))], client ? files[0].Verdict!.Text : "внутренний документ");
                return x with { Releases = x.Releases.Add(record.Id, record) };
            });
            _vm.Status = Tr.F($"{Tr.Text(title)}{(draft ? Tr.T(" (черновик)") : "")}: {files.Count} файл(ов) в {folder.FolderName}.{(client ? Tr.T(" Готовые файлы проверены: внутренних сведений нет.") : Tr.T(" НЕ отправляйте заказчику."))}");
        }
        catch (Exception x) when (x is VisitFileException) { Warn(Tr.Text(x.Message)); }
    });

    private void OnReleases(object sender, RoutedEventArgs e) => Run(() =>
    {
        var s = _vm.State;
        if (s.Releases.IsEmpty) throw new DomainException(Tr.T("Документы ещё не выпускались."));
        PickDialog.Ask(this, Tr.T("Журнал выпусков"), Tr.T("Каждая запись связана с редакцией сметы и состоянием проекта."), [(Tr.T("Когда"), 115), (Tr.T("Документ"), 190), (Tr.T("Для кого"), 90), (Tr.T("Вид"), 125), (Tr.T("Вариант"), 160), (Tr.T("Редакция"), 75), (Tr.T("Проект"), 90)], s.Releases.Values.OrderByDescending(r => r.At).ToList(),
            r => [$"{r.At.LocalDateTime:dd.MM.yyyy HH:mm}", Tr.Text(r.Document), r.Client ? Tr.T("заказчик") : Tr.T("внутри"), r.Draft ? Tr.T("черновик") : Tr.T("окончательный"), r.RevisionId is null && r.Variant == "все варианты" ? Tr.Text(r.Variant) : r.Variant, r.RevisionId is { } id && s.Revisions.TryGetValue(id, out var v) ? $"{v.Number}" : Tr.T("рабочая"), r.Fingerprint[..10]], Tr.T("Закрыть"),
            r => Tr.F($"Проверка: {Tr.Text(r.Check)}.\n{string.Join("\n", r.Files.Select(f => $"{f.Name}  SHA-256 {f.Sha256[..16]}…"))}"));
    });
}
