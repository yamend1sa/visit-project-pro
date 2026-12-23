using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Infrastructure.Ai;

namespace Visit.Desktop;

/// <summary>Чат помощника. Показ выполняется сразу, а всё, что меняет проект, ждёт решения инженера.</summary>
public sealed class AssistantWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AssistantHost _host;
    private readonly Action<Command.Show> _show;
    private readonly StackPanel _talk = new() { Margin = new Thickness(12, 8, 12, 8) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 46, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, _busyText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly DockPanel _busy = new() { Margin = new Thickness(12, 0, 12, 6), Visibility = Visibility.Collapsed };
    private readonly Button _send, _voice, _file, _unload;
    private readonly WrapPanel _tasks;
    private readonly Func<ProjectEditor, string> _name;
    private readonly List<ModelTurn> _history = [];
    private CancellationTokenSource? _stop;
    private Microphone? _microphone;

    /// <param name="show">Показ в главном окне: этаж, вид, выделение, проверка.</param>
    /// <param name="name">Имя проекта на его вкладке.</param>
    public AssistantWindow(Window owner, MainViewModel vm, AssistantHost host, Action<Command.Show> show, Func<ProjectEditor, string> name)
    {
        (_vm, _host, _show, _name) = (vm, host, show, name);
        Owner = owner;
        (Width, Height, MinWidth, MinHeight) = (470, 660, 380, 420);
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        (FontFamily, FontSize) = (new("Segoe UI"), 13);
        this.Use(BackgroundProperty, "Panel");

        _unload = Make(Tr.T("Освободить память"), async () => { _stop?.Cancel(); await _host.Unload(); }, Tr.T("Выгружает модель. При следующем обращении она загрузится снова"));
        var models = Make(Tr.T("Модели…"), () => { if (_stop is null) AiDialog.Show(this, _host, _vm); }, Tr.T("Установка из файлов, лицензии, проверка качества"));
        var top = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
        var side = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Children = { _unload, models } };
        DockPanel.SetDock(side, Dock.Right);
        top.Children.Add(side);
        top.Children.Add(_state);

        _tasks = new WrapPanel
        {
            Margin = new Thickness(12, 0, 12, 0),
            Children =
            {
                Make(Tr.T("Распознать план"), RecognizePlan, Tr.T("Стены, двери, окна, помещения и размеры текущего этажа")), Make(Tr.T("Разобрать задание…"), ReadBrief, Tr.T("Текст задания заказчика")),
                Make(Tr.T("Подобрать оборудование"), Equipment, Tr.T("Коммутатор и регистратор для устройств проекта")),
            },
        };
        _send = Make(Tr.T("Отправить"), Send, Tr.T("Enter. Новая строка — Shift+Enter"));
        _voice = Make(Tr.T("Голос"), Voice, Tr.T("Начать запись. Распознанный текст появится в поле ввода, его можно исправить"));
        _file = Make(Tr.T("Запись из файла…"), VoiceFile, Tr.T("Распознать запись WAV"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 10), Children = { _send, _voice, _file } };
        var cancel = Make(Tr.T("Прервать"), () => _stop?.Cancel(), "Esc");
        DockPanel.SetDock(cancel, Dock.Right);
        _busy.Children.Add(cancel);
        _busy.Children.Add(_busyText);

        _scroll = new ScrollViewer { Content = _talk, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }.Use(BackgroundProperty, "Surface");
        var root = new DockPanel();
        void Put(UIElement e, Dock at) { DockPanel.SetDock(e, at); root.Children.Add(e); }
        Put(top, Dock.Top);
        Put(buttons, Dock.Bottom);
        Put(new Border { Child = _input, Padding = new Thickness(12, 0, 12, 0) }, Dock.Bottom);
        Put(_tasks, Dock.Bottom);
        Put(_busy, Dock.Bottom);
        root.Children.Add(new Border { Child = _scroll, BorderThickness = new Thickness(0, 1, 0, 1), Margin = new Thickness(0, 0, 0, 8) }.Use(Border.BorderBrushProperty, "Border"));
        Content = root;

        _input.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Send(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _stop is not null) { e.Handled = true; _stop.Cancel(); } };
        _host.Changed += ShowState;
        Loaded += (_, _) =>
        {
            Left = Math.Max(0, owner.Left + owner.ActualWidth - ActualWidth - 24);
            Top = Math.Max(0, owner.Top + 90);
            _input.Focus();
        };
        // Закрытое окно не держит модель в видеопамяти.
        Closing += (_, _) => _stop?.Cancel();
        Closed += async (_, _) => { _host.Changed -= ShowState; _microphone?.Dispose(); _microphone = null; await _host.Unload(); };
        ShowState();
        Follow();
        Say(Tr.T("Я понимаю команды и вопросы. Данные проекта меняются только после вашего подтверждения.\n\n") + (Tr.IsRussian ? "" : Tr.T("Команды и вопросы пишите и произносите по-русски.") + "\n\n") + Tr.Text(CommandParser.Examples));
    }

    private static Brush Brush(string key) => Theme.Get(key);

    private static Button Make(string text, Action click, string tip)
    {
        var b = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 6, 6) };
        b.Click += (_, _) => click();
        return b;
    }

    private void ShowState()
    {
        _state.Text = $"{_host.State}\n{_host.VoiceState}";
        _state.ToolTip = _host.Engine?.Failure;
        _unload.IsEnabled = _host.Engine?.ProcessId is not null || _host.Speech is WhisperSpeech { Loaded: true };
        _voice.IsEnabled = _host.Speech is not null && (_stop is null || _microphone is not null);
        _voice.ToolTip = _host.Speech is null ? Tr.T("Установите набор распознавания речи: «Модели…»") : Tr.T("Начать запись. Распознанный текст появится в поле ввода, его можно исправить");
    }

    // ---------- Переписка ----------

    private StackPanel Card(bool mine = false)
    {
        var panel = new StackPanel();
        _talk.Children.Add(new Border
        {
            Child = panel, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(mine ? 50 : 0, 0, mine ? 0 : 30, 8), HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
        }.Use(Border.BackgroundProperty, mine ? "Panel" : "Surface").Use(Border.BorderBrushProperty, "Border"));
        _scroll.UpdateLayout();
        Dispatcher.BeginInvoke(_scroll.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
        return panel;
    }

    private static TextBox Text(string text, bool muted = false) => new TextBox
    {
        // Текст ответа можно выделить и скопировать.
        Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
    }.Use(ForegroundProperty, muted ? "Muted" : "Ink");

    // ---------- Проект ----------

    private ProjectEditor? _seen;

    /// <summary>Показан другой проект. Прежние предложения остаются в переписке, но выполняются только в своём проекте.</summary>
    public void Follow()
    {
        Title = Tr.F($"Помощник — {_name(_vm.Editor)}");
        if (_seen == _vm.Editor) return;
        if (_seen is not null)
        {
            _history.Clear();
            Say(Tr.F($"Теперь открыт проект «{_name(_vm.Editor)}». Команды относятся к нему. Предложения выше принимаются только в том проекте, для которого сделаны."));
        }
        _seen = _vm.Editor;
    }

    private bool Here(ProjectEditor editor) => editor == _vm.Editor;
    private string Elsewhere(ProjectEditor editor) => Tr.F($"Это относится к проекту «{_name(editor)}». Перейдите на его вкладку и повторите. Открытый сейчас проект не изменён.");

    private void Say(string text) => Card().Children.Add(Text(text));
    private void Trouble(string text)
    {
        var c = Card();
        c.Children.Add(Text(Tr.F($"{text}\nПроект, расчёты и документы доступны без модели.")));
    }

    // ---------- Долгие действия ----------

    private async Task Run(string what, Func<IProgress<string>, CancellationToken, Task> work)
    {
        if (_stop is not null) return;
        using var stop = _stop = new CancellationTokenSource();
        Busy(what);
        try { await work(new Progress<string>(t => { if (_stop == stop) _busyText.Text = t; }), stop.Token); }
        catch (OperationCanceledException) { Say(Tr.T("Прервано. Проект не изменён.")); }
        catch (Exception e) when (e is ModelException or DomainException or VisitFileException or IOException or UnauthorizedAccessException or NotSupportedException) { Trouble(Tr.Text(e.Message)); }
        finally { _stop = null; Busy(null); }
    }

    private void Busy(string? what)
    {
        _busyText.Text = what ?? "";
        _busy.Visibility = what is null ? Visibility.Collapsed : Visibility.Visible;
        _send.IsEnabled = _file.IsEnabled = _tasks.IsEnabled = what is null;
        ShowState();
    }

    // ---------- Команды ----------

    private void Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || _stop is not null) return;
        _input.Clear();
        Ask(text);
    }

    private async void Ask(string text)
    {
        Card(true).Children.Add(Text(text));
        await Run(Tr.T("Разбираю команду…"), async (_, stop) =>
        {
            var (state, floor, editor) = (_vm.State, _vm.FloorId, _vm.Editor);
            Guid? selected = _vm.Selection.Kind is SelectionKind.Device or SelectionKind.PlanObject or SelectionKind.Line ? _vm.Selection.Id : null;
            var u = await _host.Assistant.Understand(text, state, floor, selected, _vm.AllModels, stop);
            if (u.Trouble is { } t) Trouble(Tr.Text(t));
            if (!Here(editor)) { Say(Elsewhere(editor)); return; }
            if (u.Reading is { } r) Card().Children.Add(Text(Tr.F($"Модель прочитала просьбу так: «{r}»."), true));
            switch (u.Command)
            {
                case Command.Show show:
                    _show(show);
                    Say(Tr.Text(show.Text));
                    break;
                case Command.Propose p: Propose(editor, p.Set); break;
                case Command.History h: History(h); break;
                case Command.Clarify c: Clarify(c); break;
                case Command.Explain or Command.Unknown when u.Command is Command.Explain || _host.Assistant.Model is not null && u.Trouble is null: await Answer(text, u.Command, stop); break;
                default: Say(Tr.T("Не понял команду. Проект не изменён.\n\n") + Tr.Text(CommandParser.Examples)); break;
            }
        });
        _input.Focus();
    }

    private async Task Answer(string text, Command command, CancellationToken stop)
    {
        if (_host.Assistant.Model is not null) _busyText.Text = Tr.T("Модель готовит ответ…");
        var editor = _vm.Editor;
        var (s, r) = (editor.State, editor.Result);
        var a = await _host.Assistant.Reply(text, command, s, r, [.. _history.TakeLast(6)], stop);
        if (a.Trouble is { } t) Trouble(Tr.Text(t));
        if (!Here(editor)) Say(Tr.F($"Ответ ниже относится к проекту «{_name(editor)}»."));
        if (a.Facts is null && a.Note is null) { if (a.Trouble is null) Say(Tr.T("Ответа нет. Спросите иначе.")); return; }
        var card = Card();
        if (a.Facts is { } f)
        {
            card.Children.Add(new TextBlock { Text = Tr.Text(f.Title), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            card.Children.Add(Text(string.Join("\n", Tr.Text(f.Lines))));
            card.Children.Add(Text(Tr.T("Посчитано программой по данным проекта."), true));
        }
        if (a.Note is { } note)
        {
            if (a.Facts is not null) card.Children.Add(new TextBlock { Text = Tr.T("Пояснение модели"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            card.Children.Add(Text(note));
            card.Children.Add(a.Unsupported.Count > 0
                ? new TextBlock { Text = Tr.F($"Этих чисел нет в расчёте, не используйте их: {string.Join(", ", a.Unsupported)}"), TextWrapping = TextWrapping.Wrap }.Use(TextBlock.ForegroundProperty, "Error")
                : Text(Tr.T("Написано локальной моделью. Числа берите из расчёта."), true));
            if (Here(editor)) { _history.Add(new(true, text)); _history.Add(new(false, note)); }
        }
    }

    private void Clarify(Command.Clarify c)
    {
        var card = Card();
        card.Children.Add(Text(Tr.Text(c.Text)));
        var options = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var o in c.Options.Take(12))
        {
            var b = Make(o, () => { }, Tr.T("Выполнить эту команду"));
            b.Click += (_, _) => { if (_stop is not null) return; options.IsEnabled = false; Ask(o); };
            options.Children.Add(b);
        }
        if (c.Options.Count > 0) card.Children.Add(options);
    }

    private void History(Command.History h)
    {
        var editor = _vm.Editor;
        if ((h.Undo ? editor.UndoTitle : editor.RedoTitle) is not { } title) { Say(h.Undo ? Tr.T("Отменять нечего.") : Tr.T("Повторять нечего.")); return; }
        Decision($"{(h.Undo ? Tr.T("Отменить") : Tr.T("Повторить"))}: {Tr.Text(title)}", null, Tr.T("Выполнить"), () =>
        {
            // Пока вопрос ждал ответа, могла появиться другая правка.
            if (!Here(editor)) { Say(Elsewhere(editor)); return null; }
            if ((h.Undo ? editor.UndoTitle : editor.RedoTitle) != title) return Tr.T("Проект с тех пор изменился. Повторите команду.");
            if (h.Undo) editor.Undo(); else editor.Redo();
            return h.Undo ? Tr.T("Отменено.") : Tr.T("Повторено.");
        });
    }

    /// <summary>Карточка с решением. Кнопки срабатывают один раз.</summary>
    private void Decision(string title, string? why, string accept, Func<string?> run, params (string Text, Func<string?> Do)[] more)
    {
        var card = Card();
        card.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(why)) card.Children.Add(Text(why, true));
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Add(string text, Func<string?> action)
        {
            var b = Make(text, () => { }, text);
            b.Click += (_, _) =>
            {
                // null — решение отложено, карточка остаётся.
                if (action() is not { } result) return;
                card.Children.Remove(buttons);
                card.Children.Add(Text(result, true));
            };
            buttons.Children.Add(b);
        }
        Add(accept, run);
        foreach (var (text, action) in more) Add(text, action);
        Add(Tr.T("Отклонить"), () => Tr.T("Отклонено. Проект не изменён."));
        card.Children.Add(buttons);
    }

    /// <param name="look">Набор нужно просмотреть: принять его целиком, не глядя, нельзя.</param>
    private void Propose(ProjectEditor editor, SuggestionSet set, bool look = false)
    {
        var lines = set.Items.Length == 1 ? [Tr.Text(set.Items[0].Why)] : set.Items.Length <= 8 ? set.Items.Select(i => $"• {Shown.Title(i)}")
            : set.Items.GroupBy(i => i is ObjectSuggestion o ? Tr.Text(PlanObject.KindName(o.Kind)) : i is DeviceSuggestion d ? Tr.Text(EquipmentEditor.TypeName(d.Type)) : i is ScaleSuggestion or CheckSuggestion ? Tr.T("Размер") : Shown.Title(i)).Select(g => $"• {g.Key}: {g.Count()}");
        string why = string.Join("\n", lines.Concat(Tr.Text(set.Notes)).Append(set.Items.Any(i => i.Origin == Origin.Model) ? Tr.T("Прочитано моделью: проверьте.") : "").Where(x => x.Length > 0));
        string title = set.Items.Length == 1 ? Shown.Title(set.Items[0]) : Tr.F($"{Tr.Text(set.Title)}: предложений {set.Items.Length}");
        (string, Func<string?>) review = (Tr.T("Проверить на черновике…"), () => Review(editor, set));
        if (look) Decision(title, why, review.Item1, review.Item2);
        else Decision(title, why, set.Items.Length == 1 ? Tr.T("Принять") : Tr.T("Принять все"), () => Commit(editor, set with { Items = [.. set.Items.Select(i => i with { Verdict = Verdict.Accepted })] }), review);
    }

    private string? Review(ProjectEditor editor, SuggestionSet set)
    {
        if (!Here(editor)) { Say(Elsewhere(editor)); return null; }
        return ReviewWindow.Ask(this, _vm, set) is { } done ? Commit(editor, done) : null;
    }

    private string? Commit(ProjectEditor editor, SuggestionSet set)
    {
        if (!Here(editor)) { Say(Elsewhere(editor)); return null; }
        try { set.Commit(editor); }
        catch (PinConflictException) { Say(Tr.T("Правка затрагивает закреплённые участки трасс. Проект не изменён: открепите их или выполните правку на плане.")); return null; }
        catch (DomainException e) { Say(Tr.F($"Не записано: {Tr.Text(e.Message)} Проект не изменён.")); return null; }
        int n = set.Accepted.Count, no = set.Items.Length - n;
        return Tr.F($"Записано одной правкой: {n}{(no > 0 ? Tr.F($", не записано: {no}") : "")}. Отменить — Ctrl+Z.");
    }

    // ---------- Задачи ----------

    public async void RecognizePlan() => await Run(Tr.T("Читаю план…"), async (progress, stop) =>
    {
        var (s, floor, editor, assistant) = (_vm.State, _vm.FloorId, _vm.Editor, _host.Assistant);
        if (s.PlanOf(floor) is not { } plan) throw new DomainException(Tr.T("У этажа нет плана. Загрузите PDF, чертёж или изображение."));
        if (s.Attachments[plan.AttachmentId].Data is not { } data) throw new DomainException(Tr.T("Файл плана недоступен."));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (set, trouble) = await Task.Run(async () =>
        {
            var (image, texts) = PlanSource.Load(data, plan.Kind, plan.PageIndex);
            double units = plan.Width / image.Width;
            // Подтверждённый масштаб важнее прочитанных размеров.
            double? known = plan.ScaleConfirmed ? plan.MetersPerUnit * units : null;
            progress.Report(Tr.T("Ищу стены, проёмы и помещения…"));
            var draft = PlanReader.Read(image, texts, known, stop);
            var (read, bad) = await assistant.ReadLabels(image, draft, progress, stop);
            if (read.Count > 0) draft = PlanReader.Read(image, [.. texts, .. read], known, stop);
            return (PlanReader.Suggest(s, floor, draft, units, read.Count > 0 ? Origin.Model : Origin.Rules), bad);
        }, stop);
        if (trouble is not null) Trouble(Tr.Text(trouble));
        if (editor.State.PlanOf(floor)?.AttachmentId != plan.AttachmentId) { Say(Tr.T("План с тех пор изменился. Распознайте его ещё раз.")); return; }
        if (set.Items.Length == 0) { Say(Tr.F($"Предложений нет. {string.Join(" ", Tr.Text(set.Notes))}")); return; }
        Say(Tr.F($"План прочитан за {watch.Elapsed.TotalSeconds:0.#} с. Проверьте предложения: распознавание может ошибаться."));
        Propose(editor, set, look: true);
    });

    public async void ReadBrief()
    {
        if (_stop is not null || BriefDialog.Ask(this) is not { } text) return;
        await Run(Tr.T("Разбираю задание…"), async (_, stop) =>
        {
            var (s, floor, editor) = (_vm.State, _vm.FloorId, _vm.Editor);
            var models = _vm.AllModels;
            var (brief, origin, trouble) = await _host.Assistant.ReadBrief(text, stop);
            if (trouble is not null) Trouble(Tr.Text(trouble));
            var set = await Task.Run(() => BriefParser.Suggest(s, floor, brief, models, origin: origin), stop);
            if (set.Items.Length == 0) Say(Tr.F($"Предложений нет.\n{string.Join("\n", Tr.Text(set.Notes))}"));
            else Propose(editor, set);
        });
    }

    public async void Equipment() => await Run(Tr.T("Подбираю…"), async (_, stop) =>
    {
        var (s, models, editor) = (_vm.State, _vm.AllModels, _vm.Editor);
        var set = await Task.Run(() => Advisor.Suggest(s, models), stop);
        if (set.Items.Length == 0) Say(set.Notes.Length > 0 ? string.Join("\n", Tr.Text(set.Notes)) : Tr.T("Портов, мощности PoE и каналов записи хватает."));
        else Propose(editor, set);
    });

    // ---------- Голос ----------

    private void Voice()
    {
        if (_microphone is { } m) { Recognize(m); return; }
        if (_stop is not null || _host.Speech is null) return;
        var mic = new Microphone();
        try
        {
            mic.Level += (level, time) => _busyText.Text = Tr.F($"Запись {time.TotalSeconds:0} с  {new string('▮', (int)Math.Round(Math.Sqrt(level) * 12))}");
            mic.Full += () => { if (_microphone == mic) Recognize(mic); };
            mic.Start();
            _microphone = mic;
            _voice.Content = Tr.T("Закончить запись");
            _busy.Visibility = Visibility.Visible;
            _busyText.Text = Tr.T("Говорите…");
            _send.IsEnabled = _file.IsEnabled = _tasks.IsEnabled = false;
        }
        catch (ModelException e) { mic.Dispose(); Trouble(Tr.Text(e.Message)); }
    }

    private void Recognize(Microphone m)
    {
        _microphone = null;
        _voice.Content = Tr.T("Голос");
        Transcribe(m.Stop());
    }

    private void VoiceFile()
    {
        if (_stop is not null || _microphone is not null) return;
        if (_host.Speech is null) { Say(Tr.T("Голос не установлен. Откройте «Модели…» и установите набор распознавания речи из файлов.")); return; }
        var d = new OpenFileDialog { Filter = Tr.T("Запись WAV|*.wav"), Title = Tr.T("Запись команды") };
        if (d.ShowDialog(this) != true) return;
        try { Transcribe(Wav.Read(File.ReadAllBytes(d.FileName))); }
        catch (Exception e) when (e is DomainException or IOException or UnauthorizedAccessException) { Trouble(Tr.Text(e.Message)); }
    }

    private async void Transcribe(short[] sound) => await Run(Tr.T("Распознаю речь…"), async (_, stop) =>
    {
        var text = await _host.Speech!.Recognize(sound, stop);
        // Текст не отправляется сам: инженер видит и правит распознанное.
        if (text.Length == 0) { Say(Tr.T("Речь не расслышана. Повторите ближе к микрофону.")); return; }
        _input.Text = text;
        _input.CaretIndex = text.Length;
        Say(Tr.T("Проверьте распознанный текст в поле ввода и нажмите «Отправить»."));
        _input.Focus();
    });
}
