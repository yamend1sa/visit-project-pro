using System.Windows;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Команды каталога поставщика: большое окно, установка на план и строка сметы.</summary>
public partial class MainWindow
{
    private void OnGoods(object sender, RoutedEventArgs e) => OpenGoods(null);

    private void OpenGoods(Goods? at) => Run(() =>
    {
        var window = new GoodsWindow(this, _vm, at, AddGoods);
        window.ShowDialog();
        CatalogList.Fill();
        if (window.Chosen is { } m) _vm.StartPlacing(m);
    });

    /// <summary>Добавляет товар строкой в рабочий вариант сметы. Если смет в проекте ещё нет, сначала создаёт вариант по шаблону.</summary>
    /// <returns>Что сделано; null — отменено.</returns>
    /// <exception cref="DomainException">Открыта утверждённая редакция: она не меняется.</exception>
    private string? AddGoods(Window owner, Goods g)
    {
        var s = _vm.State;
        var v = s.Estimates.Count == 0 ? null : Working;
        string name = v?.Name ?? "Стандарт";
        var row = _vm.Goods.Row(g, 1);
        var about = new List<string> { g.Name, v is null ? Tr.F($"Сметы в проекте ещё нет: будет создан вариант «{name}» по шаблону VISIT SERVICE.") : Tr.F($"Строка добавится в вариант «{name}».") };
        // То, что стоит на плане, смета считает сама.
        if (_vm.Goods.Model(g) is { } m && s.Devices.Values.Count(d => d.Info.ModelId == m.Id) is > 0 and int placed) about.Add(Tr.F($"На плане уже стоит: {placed} шт. Они в смете есть, эта строка добавится сверх них."));
        var added = FormDialog.Ask(owner, Tr.T("Добавить в смету"), string.Join("\n\n", about), Tr.T("Добавить"),
        [
            new(Tr.F($"Количество, {g.Unit}"), "1"), new(Tr.T("Раздел"), Sections[(int)row.Section], Sections), new(Tr.T("Система"), Tr.Text(row.System), [.. Tr.Text(SystemNames)]),
            new(Tr.T("Наша цена за единицу, ₸"), TableDialog.M(row.Cost)), new(Tr.T("Цена клиента, ₸ (пусто — с наценкой)"), ""),
        ], a => ReadManual(row, [a[1], a[2], row.Name, row.Unit, a[0], a[3], a[4], row.Note]));
        if (added is null) return null;
        var id = v?.Id ?? Guid.Empty;
        if (!_vm.Try(Tr.F($"Строка сметы: {added.Name}"), x =>
        {
            if (v is null) (x, id) = NewVariant(x, name, _vm.Prices.Template.Estimate);
            return EstimateEditor.AddManual(x, id, added);
        })) return _vm.Status;
        _vm.EditionId = id;
        _vm.SelectedEstimate = _vm.EstimateRows.FirstOrDefault(x => x.R.Key == $"manual|{added.Id}");
        return _vm.Status = Tr.F($"В смету «{name}» добавлено: {added.Name} — {added.Quantity:0.##} {added.Unit}.");
    }
}
