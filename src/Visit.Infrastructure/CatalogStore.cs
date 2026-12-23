using System.Text.Json;
using System.Text.Json.Serialization;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Каталог оборудования на этом компьютере. Хранится отдельно от проектов; проект держит собственные снимки.</summary>
public sealed class CatalogStore(string directory)
{
    private sealed record File1(int Format, List<EquipmentModel> Models);
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private string FilePath => Path.Combine(directory, "catalog.json");
    private string Photos => Path.Combine(directory, "photos");

    public IReadOnlyList<EquipmentModel> Models { get; private set; } = [];

    /// <summary>Читает каталог. При первом запуске создаются тестовые карточки.</summary>
    /// <returns>Предупреждение, если файл повреждён.</returns>
    public string? Load()
    {
        if (!File.Exists(FilePath)) { Models = CatalogSeed.TestModels; return null; }
        try
        {
            var f = JsonSerializer.Deserialize<File1>(File.ReadAllBytes(FilePath), Json);
            if (f is null || f.Format > 1) throw new JsonException();
            Models = f.Models;
            return null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Models = CatalogSeed.TestModels;
            string kept = FilePath + $".bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(FilePath, kept, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return $"Каталог оборудования не прочитан, открыты тестовые карточки. Прежний файл сохранён: {kept}";
        }
    }

    /// <exception cref="VisitFileException">Каталог не записан, прежний файл цел.</exception>
    public void Save(IReadOnlyList<EquipmentModel> models)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new File1(1, [.. models]), Json));
            _ = JsonSerializer.Deserialize<File1>(File.ReadAllBytes(temp), Json) ?? throw new VisitFileException("Каталог не прошёл проверку после записи.");
            File.Move(temp, FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Каталог не сохранён: {e.Message}", e); }
        Models = models;
    }

    /// <summary>Копирует фотографию в каталог и возвращает имя файла.</summary>
    public string AddPhoto(byte[] data, string extension)
    {
        string name = VisitFile.Hash(data) + extension.ToLowerInvariant();
        try { Directory.CreateDirectory(Photos); File.WriteAllBytes(Path.Combine(Photos, name), data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Фотография не сохранена: {e.Message}", e); }
        return name;
    }

    /// <summary>Фотография карточки как вложение проекта; null — фотографии нет.</summary>
    public Attachment? Photo(EquipmentModel m)
    {
        if (m.PhotoFile is not { } name || Path.GetFileName(name) != name) return null;
        try
        {
            var data = File.ReadAllBytes(Path.Combine(Photos, name));
            return new(Guid.NewGuid(), name, VisitFile.Hash(data), data.LongLength) { Data = data };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
