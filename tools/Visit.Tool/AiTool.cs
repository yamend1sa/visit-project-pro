using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Infrastructure.Ai;

namespace Visit.Tool;

public static class AiTool
{
    /// <summary>Измеряет качество на наборе с установленной моделью или без неё.</summary>
    public static async Task<int> Measure(string folder, string? packages, string? only = null)
    {
        var set = LabelSet.Read(File.ReadAllText(Path.Combine(folder, LabelSet.FileName)));
        // Долгое измерение можно разбить на части: plans, commands, briefs, questions, needs, voices.
        bool On(string part) => only is null || only.Split(',').Contains(part);
        set = set with { Plans = On("plans") ? set.Plans : [], Commands = On("commands") ? set.Commands : [], Briefs = On("briefs") ? set.Briefs : [], Questions = On("questions") ? set.Questions : [], Needs = On("needs") ? set.Needs : [], Voices = On("voices") ? set.Voices : [] };
        var project = VisitFile.Load(Path.Combine(folder, set.Project)).State;
        var store = packages is null ? null : new AiStore(packages);
        using var engine = store?.Find(AiKind.Model) is { } m ? new LocalEngine(m.Manifest, m.Folder) : null;
        using var speech = store?.Find(AiKind.Speech) is { } v ? new WhisperSpeech(v.Manifest, v.Folder) : null;
        var scores = await Quality.Run(set, project, new Assistant(engine), speech, CatalogSeed.TestModels,
            p => PlanSource.Load(File.ReadAllBytes(Path.Combine(folder, p.File)), p.Format, 0), x => Wav.Read(File.ReadAllBytes(Path.Combine(folder, x.File))),
            new Progress<string>(x => Console.Error.WriteLine(x)));
        Console.WriteLine(Quality.Report(set, scores, $"{Environment.OSVersion}, потоков {Environment.ProcessorCount}", engine?.Name, speech?.Name));
        return 0;
    }

    /// <summary>
    /// Подставной движок для проверок программы: отвечает по тому же протоколу, но без модели.
    /// Слова запроса задают поведение: «вылет» завершает процесс, «тишина» не отвечает, «ошибка» возвращает 500, «мусор» — не JSON.
    /// </summary>
    public static async Task<int> FakeEngine(string[] args)
    {
        int at = Array.IndexOf(args, "--port");
        int port = at >= 0 ? int.Parse(args[at + 1]) : int.Parse(Environment.GetEnvironmentVariable("OLLAMA_HOST")!.Split(':')[1]);
        if (Environment.GetEnvironmentVariable("FAKE_START") == "fail") { Console.Error.WriteLine("error: не хватает памяти"); return 7; }
        if (Environment.GetEnvironmentVariable("FAKE_LOG") is { Length: > 0 } log)
            File.WriteAllLines(log, [string.Join(' ', args), .. new[] { "OLLAMA_NO_CLOUD", "OLLAMA_HOST", "OLLAMA_MODELS", "HTTPS_PROXY" }.Select(k => $"{k}={Environment.GetEnvironmentVariable(k)}")]);
        var labels = new Queue<string>((Environment.GetEnvironmentVariable("FAKE_LABELS") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries));
        using var http = new HttpListener();
        http.Prefixes.Add($"http://127.0.0.1:{port}/");
        http.Start();
        while (true)
        {
            var c = await http.GetContextAsync();
            _ = Task.Run(async () =>
            {
                string text = "{\"status\":\"ok\"}";
                if (c.Request.HttpMethod == "POST")
                {
                    var body = JsonNode.Parse(await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync())!;
                    var last = body["messages"]!.AsArray()[^1]!["content"]!;
                    var said = last is JsonArray parts ? parts[^1]!["text"]!.GetValue<string>() : last.GetValue<string>();
                    if (said.Contains("вылет")) Environment.Exit(3);
                    if (said.Contains("тишина")) await Task.Delay(TimeSpan.FromMinutes(2));
                    // Как и настоящий движок, без ключа не отвечает.
                    if (Environment.GetEnvironmentVariable("LLAMA_API_KEY") is { Length: > 0 } key && c.Request.Headers["Authorization"] != "Bearer " + key) c.Response.StatusCode = 401;
                    if (said.Contains("ошибка движка")) c.Response.StatusCode = 500;
                    string answer = said.Contains("мусор") ? "не знаю" : last is JsonArray ? new JsonObject { ["text"] = Next(labels) }.ToJsonString()
                        : body["response_format"] is null ? "Кабеля 999 м, это немного." : Reply(said);
                    text = JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer } } } });
                }
                var data = Encoding.UTF8.GetBytes(text);
                c.Response.ContentType = "application/json";
                try { c.Response.Close(data, true); } catch (HttpListenerException) { }
            });
        }
    }

    private static string Next(Queue<string> q) { lock (q) return q.TryDequeue(out var s) ? s : ""; }

    private static string Reply(string said) => said switch
    {
        _ when said.Contains("Просьба:") && said.Contains("правее на метр") => """{"command":"перенеси камеру 4 на 1 метр вправо","unclear":false}""",
        _ when said.Contains("Просьба:") && said.Contains("куда-нибудь") => """{"command":"перенеси камеру 4 на 7 метров вправо","unclear":false}""",
        _ when said.Contains("Просьба:") => """{"command":"","unclear":true}""",
        _ => """{"items":[{"device":"Camera","count":3,"place":"коридор","floor":0},{"device":"Camera","count":40,"place":"склад","floor":0}],"archiveDays":0,"slackPercent":0}""",
    };
}
