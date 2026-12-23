using System.Windows;
using Visit.Application.Assist;
using Visit.Infrastructure.Ai;

namespace Visit.Desktop;

/// <summary>
/// Установленные модели и их состояние. Модель загружается при первом обращении; без неё работают правила.
/// </summary>
public sealed class AssistantHost : IDisposable
{
    private LocalEngine? _engine;
    private WhisperSpeech? _speech;

    public AssistantHost() => Reload();

    public AiStore Store { get; } = new(AiStore.DefaultRoot);
    public Assistant Assistant { get; private set; } = new(null);
    public ISpeech? Speech => _speech;
    public LocalEngine? Engine => _engine;
    /// <summary>Причина, по которой установленный набор не читается.</summary>
    public string? Trouble { get; private set; }
    public event Action? Changed;

    /// <summary>Перечитывает установленные наборы. Работающая модель при этом выгружается.</summary>
    public void Reload()
    {
        Release();
        Trouble = null;
        try
        {
            if (Store.Find(AiKind.Model) is { } m) { _engine = new(m.Manifest, m.Folder); _engine.Changed += Notify; }
            if (Store.Find(AiKind.Speech) is { } s) _speech = new(s.Manifest, s.Folder);
        }
        catch (Exception e) when (e is Core.DomainException or System.IO.IOException or UnauthorizedAccessException) { Trouble = Tr.Text(e.Message); }
        Assistant = new(_engine);
        Changed?.Invoke();
    }

    private void Notify() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke());

    public async Task Unload()
    {
        var speech = _speech;
        if (_engine is { } e) await e.Unload();
        if (speech is not null) await Task.Run(speech.Unload);
        Changed?.Invoke();
    }

    public string State => Trouble is { } t ? Tr.F($"Набор модели не читается: {t}") : _engine is not { } e ? Tr.T("Модель не установлена: работают правила")
        : $"{e.Name}: " + e.State switch
        {
            EngineState.Starting => Tr.T("загружается…"), EngineState.Ready => Tr.T("загружена, память занята"), EngineState.Busy => Tr.T("отвечает…"),
            EngineState.Failed => Tr.T("сбой, работают правила"), _ => Tr.T("выгружена, загрузится при обращении"),
        };
    public string VoiceState => _speech is not { } s ? Tr.T("Голос не установлен") : $"{s.Name}: {(s.Loaded ? Tr.T("загружен") : Tr.T("загрузится при первой записи"))}";

    /// <summary>Состояние для отчёта о замере.</summary>
    public string Report => Tr.F($"ИИ: {State}. {VoiceState}.");

    private void Release()
    {
        if (_engine is not null) { _engine.Changed -= Notify; _engine.Dispose(); _engine = null; }
        _speech?.Dispose();
        _speech = null;
    }

    public void Dispose() => Release();
}
