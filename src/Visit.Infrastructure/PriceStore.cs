using System.Text.Json;
using System.Text.Json.Serialization;
using Visit.Core;

namespace Visit.Infrastructure;

/// <param name="Estimate">Ставки, условия, расценки и настройки для новой сметы.</param>
/// <param name="Company">Реквизиты организации, срок и условия предложения.</param>
public sealed record EstimateTemplate(EstimateVariant Estimate, Proposal Company, byte[]? Logo, string LogoName);

/// <summary>Прайсы поставщиков, курсы и шаблон сметы на этом компьютере. Проект хранит только выбранные снимки.</summary>
public sealed class PriceStore(string directory)
{
    private sealed record PriceFile(int Format, List<SupplierItem> Items, List<CurrencyRate> Rates);
    private sealed record TemplateFile(int Format, EstimateTemplate Template);
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true };
    private string PricePath => Path.Combine(directory, "prices.json");
    private string TemplatePath => Path.Combine(directory, "estimate-template.json");

    public PriceBook Book { get; private set; } = PriceBook.Empty;
    public EstimateTemplate Template { get; private set; } = Default;
    private static EstimateTemplate Default => new(EstimateDefaults.Template(), Proposal.Empty, null, "");

    /// <returns>Предупреждение, если файл повреждён. Повреждённый файл сохраняется рядом.</returns>
    public string? Load()
    {
        var warnings = new List<string>();
        if (Read<PriceFile>(PricePath, "Прайсы", warnings, f => f.Format == 1) is { } p) Book = new(p.Items, p.Rates);
        if (Read<TemplateFile>(TemplatePath, "Шаблон сметы", warnings, f => f.Format == 1) is { } t) Template = t.Template;
        return warnings.Count == 0 ? null : string.Join("\n", warnings);
    }

    public void Save(PriceBook book) { Write(PricePath, new PriceFile(1, [.. book.Items], [.. book.Rates])); Book = book; }
    public void Save(EstimateTemplate template) { Write(TemplatePath, new TemplateFile(1, template)); Template = template; }

    private static T? Read<T>(string path, string what, List<string> warnings, Func<T, bool> known) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json) is { } f && known(f) ? f : throw new JsonException(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            string kept = path + $".bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(path, kept, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            warnings.Add($"{what} не прочитаны. Прежний файл сохранён: {kept}");
            return null;
        }
    }

    private void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(value, Json));
            _ = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path + ".tmp"), Json) ?? throw new VisitFileException("Файл не прошёл проверку после записи.");
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Не сохранено: {e.Message}", e); }
    }
}
