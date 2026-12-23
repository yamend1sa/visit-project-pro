using System.IO.Compression;
using System.Security.Cryptography;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>
/// Вложения открытого файла. Нужное сейчас читается при первом обращении, остальные — следом в фоне, с проверкой каждого.
/// Файл удерживается, пока не прочитано всё: после этого проект не зависит от диска, с которого открыт.
/// </summary>
internal sealed class AttachmentReader : IDisposable
{
    private readonly Lock _gate = new();
    private readonly FileStream _file;
    private readonly ZipArchive _zip;
    private readonly Dictionary<Guid, (Attachment File, byte[]? Data, bool Done)> _items = [];
    private Task? _rest;

    /// <summary>Отпечаток файла; null, пока он не прочитан целиком.</summary>
    public string? Stamp { get; private set; }
    /// <summary>Почему файл не прочитан целиком.</summary>
    public string? Failure { get; private set; }

    public AttachmentReader(string path)
    {
        // Запись в файл запрещена, пока он читается: отпечаток и вложения относятся к одному содержимому.
        _file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { _zip = new(_file, ZipArchiveMode.Read, leaveOpen: true); }
        catch { _file.Dispose(); throw; }
    }

    public ZipArchive Zip => _zip;

    public Attachment Later(Attachment a)
    {
        _items[a.Id] = (a, null, false);
        return a with { Source = () => Read(a.Id) };
    }

    private byte[]? Read(Guid id)
    {
        lock (_gate)
        {
            var (a, data, done) = _items[id];
            if (done || Failure is not null) return data;
            try { data = VisitFile.Read(_zip, a); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { Failure = e.Message; return null; }
            _items[id] = (a, data, true);
            return data;
        }
    }

    /// <summary>Дочитывает файл в фоне. Повторный вызов возвращает ту же работу.</summary>
    public Task Finish() => _rest ??= Task.Run(() =>
    {
        try { Stamp = Hash(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { lock (_gate) Failure ??= e.Message; }
        foreach (var id in _items.Keys.ToList()) Read(id);
        Dispose();
    });

    /// <summary>Повреждённые вложения. После <see cref="Finish"/>.</summary>
    public IReadOnlyList<string> Broken => [.. _items.Values.Where(x => x is { Done: true, Data: null }).Select(x => VisitFile.BrokenPlan(x.File))];
    /// <summary>Файлы, которые прочитать не удалось.</summary>
    public IReadOnlyList<Guid> Unread => [.. _items.Where(x => !x.Value.Done).Select(x => x.Key)];

    private string Hash()
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long at = 0;
        // Положение в потоке не трогается: им в это время пользуется чтение вложений.
        for (int n; (n = RandomAccess.Read(_file.SafeFileHandle, buffer, at)) > 0; at += n) sha.AppendData(buffer, 0, n);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    public void Dispose()
    {
        lock (_gate) { _zip.Dispose(); _file.Dispose(); }
    }
}
