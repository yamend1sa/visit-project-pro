using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visit.Application.Assist;

namespace Visit.Infrastructure.Ai;

public enum EngineState { Absent, Stopped, Starting, Ready, Busy, Failed }

/// <summary>
/// Локальная модель в отдельном процессе. Запускается при первом запросе, отвечает только по адресу 127.0.0.1
/// и освобождает память остановкой процесса. Сбой процесса не затрагивает приложение.
/// </summary>
public sealed class LocalEngine : ILocalModel, IDisposable
{
    private readonly AiManifest _manifest;
    private readonly string _folder;
    private readonly HttpClient _http;
    // Ключ на один запуск программы: без него к модели обратилась бы любая страница, открытая в браузере на этом компьютере.
    private readonly string _key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _idle;
    private readonly StringBuilder _log = new();
    private Process? _process;
    private IDisposable? _job;
    private int _port;
    private bool _closed;

    public LocalEngine(AiManifest manifest, string folder)
    {
        (_manifest, _folder) = (manifest, folder);
        // Системный прокси не используется: запрос не должен уйти с компьютера.
        _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };
        _idle = new(_ => { if (_gate.Wait(0)) try { if (State == EngineState.Ready) Kill(EngineState.Stopped); } finally { _gate.Release(); } });
        State = EngineState.Stopped;
    }

    public string Name => $"{_manifest.Title}, {_manifest.EngineKind} {_manifest.EngineVersion}";
    public EngineState State { get; private set; }
    public string? Failure { get; private set; }
    public event Action? Changed;

    /// <summary>Через сколько простоя модель выгружается и освобождает видеопамять.</summary>
    public TimeSpan IdleLimit { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan StartLimit { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan AnswerLimit { get; init; } = TimeSpan.FromMinutes(5);
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    private void Set(EngineState s, string? failure = null) { (State, Failure) = (s, failure); Changed?.Invoke(); }

    public async Task<string> Ask(ModelRequest r, CancellationToken stop)
    {
        await _gate.WaitAsync(stop);
        try
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            _idle.Change(Timeout.Infinite, Timeout.Infinite);
            await Start(stop);
            Set(EngineState.Busy);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(AnswerLimit);
            // Соединение может остаться открытым и после гибели процесса, поэтому за ним следим отдельно.
            var alive = _process!;
            alive.EnableRaisingEvents = true;
            void Gone(object? sender, EventArgs e) { try { limit.Cancel(); } catch (ObjectDisposedException) { } }
            alive.Exited += Gone;
            if (alive.HasExited) limit.Cancel();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Local("/v1/chat/completions")) { Content = new StringContent(Body(r), Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new("Bearer", _key);
                using var response = await _http.SendAsync(request, limit.Token);
                var text = await response.Content.ReadAsStringAsync(limit.Token);
                if (!response.IsSuccessStatusCode) throw new ModelException($"Модель вернула ошибку {(int)response.StatusCode}. {Short(text)}");
                using var json = JsonDocument.Parse(text);
                var answer = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
                Set(EngineState.Ready);
                return Clean(answer);
            }
            // Отмена: движок сам прекращает ответ, когда соединение закрыто.
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { Set(_process is { HasExited: false } ? EngineState.Ready : EngineState.Stopped); throw; }
            catch (OperationCanceledException e) when (_process is null or { HasExited: true }) { throw Fail("Программа запуска модели завершилась во время ответа.", e); }
            catch (OperationCanceledException e) { throw Fail($"Модель не ответила за {AnswerLimit.TotalMinutes:0.#} мин и остановлена.", e); }
            catch (ModelException) { if (_process is null or { HasExited: true }) throw Fail("Программа запуска модели завершилась во время ответа."); Set(EngineState.Ready); throw; }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                // Соединение обрывается чуть раньше, чем система отмечает завершение процесса.
                bool gone = _process is not { } p || p.HasExited || e is HttpRequestException or IOException && p.WaitForExit(1000);
                throw Fail(gone ? "Программа запуска модели завершилась во время ответа." : "Ответ модели не получен.", e);
            }
            finally { alive.Exited -= Gone; }
        }
        finally
        {
            if (State == EngineState.Ready) _idle.Change(IdleLimit, Timeout.InfiniteTimeSpan);
            _gate.Release();
        }
    }

    /// <summary>Выгружает модель: процесс завершается вместе с дочерними, память видеокарты освобождается.</summary>
    public async Task Unload()
    {
        await _gate.WaitAsync();
        try { Kill(EngineState.Stopped); }
        finally { _gate.Release(); }
    }

    /// <summary>Выбор порта; тесты подставляют занятый.</summary>
    public Func<int> Port { get; set; } = FreePort;

    private async Task Start(CancellationToken stop, bool again = false)
    {
        if (_process is { HasExited: false }) return;
        Kill(EngineState.Starting);
        _port = Port();
        var exe = Path.Combine(_folder, _manifest.Engine.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(exe)) throw Fail("Программа запуска модели не найдена. Установите набор заново.");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        string File_(string path) => Path.Combine(_folder, path.Replace('/', Path.DirectorySeparatorChar));
        if (_manifest.EngineKind == EngineKind.Ollama)
        {
            info.ArgumentList.Add("serve");
            // Собственные хранилище и папка данных: установленная пользователем Ollama не затрагивается.
            info.Environment["OLLAMA_HOST"] = $"127.0.0.1:{_port}";
            info.Environment["OLLAMA_MODELS"] = Path.Combine(_folder, "models");
            info.Environment["OLLAMA_NO_CLOUD"] = "1";
            info.Environment["OLLAMA_NOPRUNE"] = "1";
            info.Environment["OLLAMA_KEEP_ALIVE"] = "-1";
            info.Environment["OLLAMA_CONTEXT_LENGTH"] = "8192";
            var home = Path.Combine(_folder, ".data");
            Directory.CreateDirectory(home);
            info.Environment["HOME"] = info.Environment["USERPROFILE"] = home;
        }
        else
        {
            // Один ответ за раз и без копии переписки в оперативной памяти: у целевого компьютера её 16 ГБ.
            foreach (var a in new[] { "-m", File_(_manifest.Model), "--host", "127.0.0.1", "--port", $"{_port}", "-c", "8192", "-np", "1", "-ngl", "99", "--cache-ram", "0", "--offline", "--no-webui", "--no-slots", "--jinja" }) info.ArgumentList.Add(a);
            info.Environment["LLAMA_API_KEY"] = _key;
            if (_manifest.Vision is { } v) { info.ArgumentList.Add("--mmproj"); info.ArgumentList.Add(File_(v)); }
        }
        // Любая попытка движка выйти в сеть упирается в закрытый локальный порт.
        foreach (var k in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" }) info.Environment[k] = "http://127.0.0.1:9";
        info.Environment["NO_PROXY"] = info.Environment["no_proxy"] = "127.0.0.1,localhost";

        Set(EngineState.Starting);
        lock (_log) _log.Clear();
        try { _process = Process.Start(info)!; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { throw Fail($"Программа запуска модели не стартовала: {e.Message}", e); }
        _job = ProcessJob.Attach(_process);
        DataReceivedEventHandler keep = (_, e) => { if (e.Data is null) return; lock (_log) { _log.AppendLine(e.Data); if (_log.Length > 20_000) _log.Remove(0, 10_000); } };
        _process.OutputDataReceived += keep;
        _process.ErrorDataReceived += keep;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var time = Stopwatch.StartNew();
        bool taken = false;
        try
        {
            while (!taken)
            {
                // Порт свободен при выборе, но до запуска движка его могла занять другая программа: один раз берём другой.
                if (_process.HasExited && !again && Taken(_port)) { taken = true; break; }
                if (_process.HasExited) throw Fail($"Программа запуска модели завершилась с кодом {_process.ExitCode}. {LastLine()}");
                if (time.Elapsed > StartLimit) throw Fail($"Модель не запустилась за {StartLimit.TotalMinutes:0.#} мин.");
                // На занятом порту чужая программа может принять соединение и молчать.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                wait.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    using var r = await _http.GetAsync(Local(_manifest.EngineKind == EngineKind.Ollama ? "/api/version" : "/health"), wait.Token);
                    if (r.IsSuccessStatusCode && !_process.HasExited) return;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                await Task.Delay(200, stop);
            }
        }
        // Отмена во время запуска выгружает недозагруженную модель.
        catch (OperationCanceledException) { Kill(EngineState.Stopped); throw; }
        if (taken) await Start(stop, true);
    }

    private static bool Taken(int port)
    {
        try { using var l = new TcpListener(IPAddress.Loopback, port); l.Start(); return false; }
        catch (SocketException) { return true; }
    }

    private Uri Local(string path) => new($"http://127.0.0.1:{_port}{path}");

    private string Body(ModelRequest r)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = r.System } };
        foreach (var t in r.History.TakeLast(6)) messages.Add(new JsonObject { ["role"] = t.User ? "user" : "assistant", ["content"] = t.Text });
        JsonNode content = r.Png is null ? r.User : new JsonArray
        {
            new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + Convert.ToBase64String(r.Png) } },
            new JsonObject { ["type"] = "text", ["text"] = r.User },
        };
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        var body = new JsonObject { ["model"] = _manifest.EngineKind == EngineKind.Ollama ? _manifest.Model : "local", ["messages"] = messages, ["temperature"] = 0, ["seed"] = 1, ["max_tokens"] = r.MaxTokens, ["stream"] = false };
        if (r.Schema is { } schema) body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = JsonNode.Parse(schema) } };
        return body.ToJsonString();
    }

    /// <summary>Убирает рассуждения, если вариант модели их выводит.</summary>
    private static string Clean(string text)
    {
        int end = text.LastIndexOf("</think>", StringComparison.Ordinal);
        return (end >= 0 ? text[(end + 8)..] : text).Trim();
    }

    private ModelException Fail(string text, Exception? inner = null) { Kill(EngineState.Failed, text); return new(text, inner); }

    private void Kill(EngineState next, string? failure = null)
    {
        if (_process is { } p)
        {
            try { if (!p.HasExited) { p.Kill(true); p.WaitForExit(10_000); } }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
            _job?.Dispose();
            p.Dispose();
            (_process, _job) = (null, null);
        }
        Set(next, failure);
    }

    private string LastLine() { lock (_log) return Short(_log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? ""); }
    private static string Short(string s) => s.Length > 200 ? s[..200] + "…" : s;

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _idle.Dispose();
        Kill(EngineState.Stopped);
        _http.Dispose();
    }
}

/// <summary>Задание Windows: движок и его дочерние процессы завершаются вместе с приложением, даже если оно закрылось аварийно.</summary>
internal static partial class ProcessJob
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long PerProcessTime, PerJobTime; public uint Flags; public nuint MinSet, MaxSet; public uint Active; public nuint Affinity; public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }
    [LibraryImport("kernel32", EntryPoint = "CreateJobObjectW", SetLastError = true)] private static partial nint CreateJobObject(nint security, nint name);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(nint job, int kind, in Limits info, int size);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);

    private sealed class Handle(nint job) : IDisposable { private nint _job = job; public void Dispose() { if (_job != 0) CloseHandle(_job); _job = 0; } }

    public static IDisposable? Attach(Process p)
    {
        if (!OperatingSystem.IsWindows()) return null;
        nint job = CreateJobObject(0, 0);
        if (job == 0) return null;
        const int extended = 9;
        const uint killOnClose = 0x2000;
        try
        {
            if (SetInformationJobObject(job, extended, new Limits { Flags = killOnClose }, Marshal.SizeOf<Limits>()) && AssignProcessToJobObject(job, p.Handle)) return new Handle(job);
        }
        catch (InvalidOperationException) { }
        CloseHandle(job);
        return null;
    }
}
