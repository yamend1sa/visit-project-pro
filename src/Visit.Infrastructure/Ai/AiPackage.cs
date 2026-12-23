using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Visit.Core;

namespace Visit.Infrastructure.Ai;

public enum AiKind { Model, Speech }
/// <summary>Программа, которая запускает модель. Whisper и Vosk работают внутри приложения.</summary>
public enum EngineKind { Ollama, Llama, Whisper }

public sealed record AiFile(string Path, long Size, string Sha256);

/// <summary>Описание набора файлов модели: что внутри, версии, лицензии и контрольные суммы.</summary>
/// <param name="Engine">Путь к программе внутри набора; пусто для распознавания речи.</param>
/// <param name="Model">Имя модели в хранилище Ollama или путь к файлу модели.</param>
/// <param name="Vision">Файл части модели, которая читает изображения (для llama.cpp).</param>
public sealed record AiManifest(string Id, AiKind Kind, string Title, string Version, EngineKind EngineKind, string EngineVersion, string Engine, string Model, string? Vision,
    string ModelLicense, string EngineLicense, bool CommercialUse, string Source, IReadOnlyList<string> LicenseFiles, IReadOnlyList<AiFile> Files)
{
    public const string FileName = "visit-ai.json";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public long Size => Files.Sum(f => f.Size);
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static AiManifest Read(string json)
    {
        AiManifest m;
        try { m = JsonSerializer.Deserialize<AiManifest>(json, Options) ?? throw new DomainException("Описание набора пустое."); }
        catch (JsonException e) { throw new DomainException($"Описание набора не прочитано: {e.Message}"); }
        if (string.IsNullOrWhiteSpace(m.Id) || m.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) || m.Id.StartsWith('.')) throw new DomainException("В описании набора неверный код. Допустимы латинские буквы, цифры, точка и дефис.");
        if (string.IsNullOrWhiteSpace(m.Title) || string.IsNullOrWhiteSpace(m.Model)) throw new DomainException("В описании набора нет названия или модели.");
        if (string.IsNullOrWhiteSpace(m.ModelLicense) || string.IsNullOrWhiteSpace(m.EngineLicense) || m.LicenseFiles is not { Count: > 0 }) throw new DomainException("В наборе не указаны лицензии модели и программы запуска. Без них набор не устанавливается.");
        if (!m.CommercialUse) throw new DomainException($"Лицензия «{m.ModelLicense}» отмечена как не разрешающая коммерческое использование. Набор не установлен.");
        return m;
    }
}

/// <summary>Наборы локального ИИ на этом компьютере. Устанавливаются из заранее подготовленной папки или ZIP, без сети.</summary>
public sealed class AiStore(string root)
{
    public string Root => root;
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VISIT Project Pro", "AI");

    public IReadOnlyList<(AiManifest Manifest, string Folder)> Installed()
    {
        if (!Directory.Exists(root)) return [];
        var list = new List<(AiManifest, string)>();
        foreach (var d in Directory.EnumerateDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal))
            try { if (File.Exists(Path.Combine(d, AiManifest.FileName))) list.Add((AiManifest.Read(File.ReadAllText(Path.Combine(d, AiManifest.FileName))), d)); }
            catch (Exception e) when (e is DomainException or IOException or UnauthorizedAccessException) { }
        return list;
    }

    public (AiManifest Manifest, string Folder)? Find(AiKind kind) => Installed().Where(x => x.Manifest.Kind == kind).Select(x => ((AiManifest, string)?)x).FirstOrDefault();

    /// <summary>Копирует набор, сверяя размер и контрольную сумму каждого файла. Прежний набор заменяется только после полной проверки.</summary>
    /// <param name="source">Папка или ZIP с файлом visit-ai.json.</param>
    public AiManifest Install(string source, IProgress<(string File, double Percent)>? progress = null, CancellationToken stop = default)
    {
        using var zip = File.Exists(source) ? OpenZip(source) : null;
        if (zip is null && !Directory.Exists(source)) throw new DomainException("Папка или файл набора не найдены.");
        Stream? Open(string path)
        {
            if (zip is not null) return zip.GetEntry(path)?.Open();
            var file = Path.Combine(source, path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) ? File.OpenRead(file) : null;
        }
        AiManifest m;
        using (var s = Open(AiManifest.FileName) ?? throw new DomainException($"В наборе нет файла {AiManifest.FileName}. Выберите папку или ZIP целиком."))
        using (var r = new StreamReader(s)) m = AiManifest.Read(r.ReadToEnd());
        foreach (var f in m.Files) Check(f.Path);
        foreach (var need in m.LicenseFiles.Append(m.Vision).Append(m.EngineKind == EngineKind.Ollama ? null : m.Model).Append(m.Engine).Where(x => !string.IsNullOrEmpty(x)))
            if (!m.Files.Any(f => f.Path == need)) throw new DomainException($"В описании набора нет контрольной суммы файла «{need}».");

        Directory.CreateDirectory(root);
        long free = new DriveInfo(Path.GetFullPath(root)).AvailableFreeSpace;
        if (free < m.Size + 200_000_000) throw new DomainException($"Не хватает места: нужно {m.Size / 1e9:0.0} ГБ, свободно {free / 1e9:0.0} ГБ.");
        var temp = Path.Combine(root, $".new-{Guid.NewGuid():N}");
        try
        {
            long done = 0;
            var buffer = new byte[1 << 20];
            foreach (var f in m.Files)
            {
                using var from = Open(f.Path) ?? throw new DomainException($"В наборе нет файла «{f.Path}».");
                var target = Path.Combine(temp, f.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long size = 0;
                using (var to = File.Create(target))
                    for (int n; (n = from.Read(buffer)) > 0;)
                    {
                        stop.ThrowIfCancellationRequested();
                        size += n;
                        if (size > f.Size) break;
                        to.Write(buffer, 0, n);
                        hash.AppendData(buffer, 0, n);
                        done += n;
                        progress?.Report((f.Path, m.Size > 0 ? 100.0 * done / m.Size : 100));
                    }
                if (size != f.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new DomainException($"Файл «{f.Path}» повреждён: контрольная сумма не совпадает. Скопируйте набор заново. Прежний набор не изменён.");
                if (!OperatingSystem.IsWindows() && f.Path == m.Engine) File.SetUnixFileMode(target, (UnixFileMode)0b111_101_101);
            }
            File.WriteAllText(Path.Combine(temp, AiManifest.FileName), m.ToJson());

            var final = Path.Combine(root, m.Id);
            var old = Path.Combine(root, $".old-{Guid.NewGuid():N}");
            try
            {
                if (Directory.Exists(final)) Directory.Move(final, old);
                Directory.Move(temp, final);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (Directory.Exists(old) && !Directory.Exists(final)) Directory.Move(old, final);
                throw new DomainException($"Набор занят. Остановите модель и повторите установку. ({e.Message})");
            }
            Drop(old);
            // Одновременно используется один набор каждого вида.
            foreach (var (other, folder) in Installed().Where(x => x.Manifest.Kind == m.Kind && x.Manifest.Id != m.Id)) Drop(folder);
            return m;
        }
        finally { Drop(temp); }
    }

    public void Remove(AiKind kind) { foreach (var (m, folder) in Installed()) if (m.Kind == kind) Drop(folder); }

    private static void Drop(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static ZipArchive OpenZip(string file)
    {
        try { return ZipFile.OpenRead(file); }
        catch (Exception e) when (e is InvalidDataException or IOException) { throw new DomainException($"ZIP набора не открывается: {e.Message}"); }
    }

    private static void Check(string path)
    {
        var parts = path.Split('/');
        if (path.Length == 0 || path.Contains('\\') || path.Contains(':') || parts.Any(p => p is "" or "." or "..") || path == AiManifest.FileName) throw new DomainException($"Недопустимый путь в наборе: «{path}».");
    }

    /// <summary>Дописывает в описание перечень файлов папки с контрольными суммами. Используется при подготовке набора.</summary>
    public static AiManifest Seal(string folder, AiManifest draft)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => (Full: f, Name: Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/'))).Where(f => f.Name != AiManifest.FileName).OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => { using var s = File.OpenRead(f.Full); return new AiFile(f.Name, s.Length, Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant()); }).ToList();
        var m = draft with { Files = files };
        File.WriteAllText(Path.Combine(folder, AiManifest.FileName), m.ToJson());
        return m;
    }
}
