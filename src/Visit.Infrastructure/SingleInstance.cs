using System.IO.Pipes;

namespace Visit.Infrastructure;

/// <summary>
/// Одна запущенная программа на пользователя и сеанс Windows. Повторный запуск передаёт файлы первой программе и закрывается.
/// Если первая не отвечает, вторая работает самостоятельно: файлы защищает замок проекта.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxFiles = 200;
    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(string name, Mutex mutex) => (_name, _mutex) = (name, mutex);

    /// <param name="patience">Сколько ждать ответа первой программы, в том числе пока она закрывается.</param>
    /// <returns>Null — файлы приняла уже запущенная программа.</returns>
    public static SingleInstance? Start(string name, IReadOnlyList<string> files, TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        while (true)
        {
            var mutex = new Mutex(false, name, out bool first);
            if (first || DateTime.UtcNow >= until) return new(name, mutex);
            mutex.Dispose();
            if (Send(name, files)) return null;
            Thread.Sleep(100);
        }
    }

    private static bool Send(string name, IReadOnlyList<string> files)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(500);
            using var w = new BinaryWriter(pipe, System.Text.Encoding.UTF8, true);
            w.Write(files.Count);
            foreach (var f in files) w.Write(Path.GetFullPath(f));
            w.Flush();
            // Ответ подтверждает, что файлы приняты, а не потеряны закрывающейся программой.
            return pipe.ReadByte() == 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Принимает файлы от повторных запусков.</summary>
    /// <param name="open">Вызывается не из потока окна.</param>
    public async Task Listen(Action<IReadOnlyList<string>> open)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var r = new BinaryReader(pipe, System.Text.Encoding.UTF8, true);
                int n = r.ReadInt32();
                if (n is < 0 or > MaxFiles) continue;
                var files = new string[n];
                for (int i = 0; i < n; i++) files[i] = r.ReadString();
                if (_stop.IsCancellationRequested) return;
                open(files);
                pipe.WriteByte(1);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Оборванное обращение не мешает следующим; занятое имя канала освободится, когда закроется прежняя программа.
                try { await Task.Delay(300, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }
}
