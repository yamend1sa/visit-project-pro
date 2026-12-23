using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>
/// Каталог поставщика на этом компьютере. Приходит вместе с программой и обновляется новым прайс-листом. Действует тот, чья дата позже.
/// Файл — архив со списком товаров и фотографиями: фотография читается, только когда её показывают.
/// </summary>
public sealed class GoodsStore(string shipped, string directory) : IDisposable
{
    public const string FileName = "INTANT.visitgoods";
    private const string List = "goods.json";
    private sealed record GoodsFile(int Format, GoodsCatalog Catalog);
    private sealed record Terms(decimal Discount);

    private readonly Lock _gate = new();
    private ZipArchive? _zip;

    public GoodsCatalog Catalog { get; private set; } = GoodsCatalog.Empty;
    /// <summary>Скидка поставщика для этой организации, %.</summary>
    public decimal Discount { get; private set; }
    private string Own => Path.Combine(directory, FileName);
    private string TermsPath => Path.Combine(directory, "terms.json");

    /// <returns>Предупреждение, если загруженный каталог повреждён и открыт поставляемый.</returns>
    public string? Load()
    {
        string? warning = null;
        try { if (File.Exists(TermsPath) && JsonSerializer.Deserialize<Terms>(File.ReadAllBytes(TermsPath)) is { Discount: >= 0 and < 100 } t) Discount = t.Discount; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { warning = "Скидка поставщика не прочитана, цены показаны без неё."; }
        // Дата стоит в примечании архива: ради сравнения список целиком не читается. Повреждённый файл пробуется первым, иначе о нём никто не узнает.
        foreach (string path in new[] { Own, shipped }.Where(File.Exists).OrderByDescending(Stamp, StringComparer.Ordinal))
        {
            try { Open(path); return warning; }
            catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { warning ??= $"Каталог поставщика не прочитан: {path}. Загрузите прайс-лист ещё раз."; }
        }
        return warning;
    }

    private static string Stamp(string path)
    {
        try { using var zip = ZipFile.OpenRead(path); return zip.Comment; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return "\uFFFF"; }
    }

    private void Open(string path)
    {
        var zip = new ZipArchive(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        try
        {
            using var stream = (zip.GetEntry(List) ?? throw new InvalidDataException()).Open();
            var file = JsonSerializer.Deserialize<GoodsFile>(stream) ?? throw new JsonException();
            if (file.Format != 1) throw new NotSupportedException();
            lock (_gate) { _zip?.Dispose(); _zip = zip; Catalog = file.Catalog; }
        }
        catch { zip.Dispose(); throw; }
    }

    /// <summary>Читает прайс-лист и заменяет им каталог на этом компьютере. Прежний каталог остаётся, если новый не прошёл проверку.</summary>
    /// <exception cref="VisitFileException">Файл не прайс-лист или каталог не записан.</exception>
    public void Import(string priceList)
    {
        string temp = Own + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var fresh = Convert(priceList, temp);
            // При запуске действует более поздний каталог: загруженный старый молча исчез бы.
            if (fresh.Date < Catalog.Date) throw new VisitFileException($"Этот прайс-лист от {fresh.Date:dd.MM.yyyy}, а действует более поздний — от {Catalog.Date:dd.MM.yyyy}. Каталог не изменён.");
            lock (_gate) { _zip?.Dispose(); _zip = null; }
            File.Move(temp, Own, true);
            Open(Own);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { throw new VisitFileException($"Прайс-лист не загружен: {e.Message}", e); }
        finally { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <exception cref="VisitFileException">Скидка не записана.</exception>
    public void SaveDiscount(decimal discount)
    {
        try { Directory.CreateDirectory(directory); File.WriteAllBytes(TermsPath, JsonSerializer.SerializeToUtf8Bytes(new Terms(discount))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Скидка не сохранена: {e.Message}", e); }
        Discount = discount;
    }

    /// <summary>Делает из прайс-листа файл каталога.</summary>
    /// <returns>Прочитанный каталог.</returns>
    public static GoodsCatalog Convert(string priceList, string target)
    {
        using var book = OpenBook(priceList);
        var catalog = GoodsPriceList.Read(book);
        using var zip = new ZipArchive(new FileStream(target, FileMode.Create), ZipArchiveMode.Create);
        zip.Comment = catalog.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var names = new Dictionary<string, string>();
        foreach (string part in catalog.Items.Select(g => g.Photo).OfType<string>().Distinct())
        {
            names[part] = $"photo-{names.Count + 1}{Path.GetExtension(part).ToLowerInvariant()}";
            using var from = book.GetEntry(part)!.Open();
            using var to = zip.CreateEntry(names[part], CompressionLevel.NoCompression).Open();
            from.CopyTo(to);
        }
        catalog = catalog with { Items = [.. catalog.Items.Select(g => g.Photo is null ? g : g with { Photo = names[g.Photo] })] };
        using (var stream = zip.CreateEntry(List, CompressionLevel.SmallestSize).Open()) JsonSerializer.Serialize(stream, new GoodsFile(1, catalog));
        return catalog;
    }

    private static ZipArchive OpenBook(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try { return new ZipArchive(file); }
        catch (InvalidDataException e) { file.Dispose(); throw new VisitFileException("Файл не распознан как книга Excel (.xlsx). Если он в старом формате .xls, сохраните его в Excel как .xlsx.", e); }
    }

    /// <summary>Фотография товара; null — её нет.</summary>
    public byte[]? Photo(string? name)
    {
        if (name is null) return null;
        try
        {
            lock (_gate)
            {
                if (_zip?.GetEntry(name) is not { } entry) return null;
                using var stream = entry.Open();
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    public void Dispose() { lock (_gate) { _zip?.Dispose(); _zip = null; } }
}
