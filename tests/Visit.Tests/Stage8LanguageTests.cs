using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Application.Language;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Язык интерфейса: проверка Д41. Словари создаются в самом тесте, общий язык программы не меняется.</summary>
public sealed partial class Stage8LanguageTests
{
    private static readonly ProjectState S = SceneSamples.Stage6(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf")));
    private static readonly Phrases Ru = Phrases.Load("ru"), Kk = Phrases.Load("kk"), En = Phrases.Load("en");
    private static readonly string[] Names = [.. new[] { S.Name }.Concat(S.PlanObjects.Values.Select(x => x.Name)).Concat(S.Devices.Values.Select(x => x.Name)).Concat(S.Floors.Values.Select(x => x.Name))
        .Concat(S.Lines.Values.Select(x => x.Name)).Concat(S.TrayTypes.Values.Select(x => x.Name)).Concat(S.CableTypes.Values.Select(x => x.Name)).Where(n => n.Length > 0).OrderByDescending(n => n.Length)];

    [GeneratedRegex(@"\d+(?:[ \u00A0]\d{3})*(?:,\d+)?")] private static partial Regex Digits();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "VisitProjectPro.slnx"))) dir = dir.Parent;
        return dir.FullName;
    }

    // ---------- Словари ----------

    [Fact]
    public void D41_every_program_text_is_translated_and_dictionaries_have_no_extra_or_broken_entries()
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", "run --project tools/Visit.Lang -c Release -- check") { WorkingDirectory = Root(), RedirectStandardOutput = true })!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, output);
    }

    [Theory]
    [InlineData("План {0} из {1}", "Plan {0}")]
    [InlineData("План {0}", "Plan {0} {1}")]
    [InlineData("План {0}", "Plan {0")]
    [InlineData("План", " ")]
    [InlineData("План\nдома", "Plan of the house")]
    [InlineData("О программе VISIT Project Pro", "About Visit project pro")]
    public void D41_broken_dictionary_entry_is_reported(string russian, string text) => Assert.NotEqual("", Phrases.Fault(russian, text));

    [Fact]
    public void D41_both_languages_have_the_same_texts_and_keep_the_program_name()
    {
        var kk = Read("kk");
        var en = Read("en");
        Assert.Equal(kk.Keys.Order(StringComparer.Ordinal), en.Keys.Order(StringComparer.Ordinal));
        Assert.All(kk.Concat(en), t => Assert.Equal("", Phrases.Fault(t.Key, t.Value)));
        // Обозначения не переводятся.
        foreach (var word in new[] { "PoE", "DXF", "PDF", "DWG", "AWG", "GGUF", "U)" })
            Assert.All(kk.Concat(en).Where(t => Regex.IsMatch(t.Key, $@"(?<!\w){Regex.Escape(word)}(?!\w)")), t => Assert.Contains(word, t.Value));

        static Dictionary<string, string> Read(string code) => Phrases.Read(File.ReadAllText(Path.Combine(Root(), $"src/Visit.Application/Language/{code}.tsv"))).ToDictionary(t => t.Key, t => t.Value);
    }

    // Название в списке выбора обратно превращается в значение, поэтому переводы внутри списка различаются.
    [Fact]
    public void D41_choices_in_lists_stay_different_after_translation()
    {
        foreach (var words in new[] { Kk, En })
            foreach (var list in new string[][]
            {
                [.. Enum.GetValues<DeviceType>().Select(EquipmentEditor.TypeName)],
                [.. Systems.All.Select(Systems.Name), Materials.Shared],
                ["кабель", "лоток", "монтаж", "перенос", "настройка", "демонтаж", "проход стены", "проход перекрытия", "штробление", "вручную"],
                ["да", "нет"], ["отдельно", "в цене работ"], ["₸ за валюту", "валюта за ₸"],
            })
                Assert.Equal(list.Length, list.Select(words.T).Distinct().Count());
    }

    // ---------- Русский режим ----------

    [Fact]
    public void D41_russian_mode_returns_every_text_unchanged()
    {
        Assert.Equal("Камера 1: порт {0}", Ru.T("Камера 1: порт {0}"));
        double length = 1234.5;
        Assert.Equal($"Линия {length:#,0.00} м, {new DateTime(2026, 7, 5):dd.MM.yyyy}", Ru.F($"Линия {length:#,0.00} м, {new DateTime(2026, 7, 5):dd.MM.yyyy}"));
        foreach (var i in CheckReport.Create(S).Issues) Assert.Equal(i.Reason, Ru.Text(i.Reason));
        Assert.Null(Ru.Text(null));
        Assert.Equal("ru", Phrases.Load("неизвестный").Code);
    }

    // ---------- Сообщения ядра ----------

    [Fact]
    public void D41_core_messages_with_numbers_and_names_are_translated()
    {
        Assert.Equal("The project could not be opened: The project file is damaged: there is no project database. Open a backup.",
            En.Text("Не удалось открыть проект: Файл проекта повреждён: нет базы проекта. Откройте резервную копию."));
        Assert.Equal("Камера 4: rotation 0° → 90°", En.Text("Камера 4: поворот 0° → 90°"));
        Assert.Equal("Tray 1, Этаж 1: 22 m, 2 cables, fill 0,8%, limit 40%", En.Text("Лоток 1, Этаж 1: 22 м, кабелей 2, заполнение 0,8 % при пределе 40 %"));
        Assert.Equal("Холл: The device is not connected to any line. Actual: 0 lines", En.Text("Холл: Устройство не подключено ни к одной линии. Факт: 0 линий"));
        Assert.Equal("Парақта 10000 жолдан көп. Файлды бөліңіз.", Kk.Text("На листе больше 10000 строк. Разделите файл."));
    }

    /// <summary>Все замечания, ответы и предложения примера этапа 6: русскими остаются только названия из проекта и примеры команд в кавычках.</summary>
    [Fact]
    public void D41_real_messages_of_the_sample_leave_no_russian_words()
    {
        var left = new List<string>();
        foreach (var t in Messages().Where(t => t.Length > 0).Distinct())
        {
            string shown = Regex.Replace(En.Text(t), "[«“][^»”]*[»”]", "");
            if (Names.Aggregate(shown, (x, n) => x.Replace(n, "")).Any(c => c is >= 'А' and <= 'я')) left.Add($"{t}  =>  {shown}");
        }
        Assert.True(left.Count == 0, string.Join("\n", left));
    }

    [Fact]
    public void D41_numbers_and_sums_are_the_same_in_all_languages()
    {
        foreach (var t in Messages().Where(t => t.Length > 0).Distinct())
        {
            string[] ru = Numbers(t);
            Assert.Equal(ru, Numbers(Kk.Text(t)));
            Assert.Equal(ru, Numbers(En.Text(t)));
        }
        decimal sum = 1234567.5m;
        foreach (var words in new[] { Ru, Kk, En }) Assert.Contains(Money.Show(sum), words.F($"Всего без налога {Money.Show(sum)}, налог {Money.Show(0)}."));

        static string[] Numbers(string text) => [.. Digits().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> Messages()
    {
        var r = Calculator.Calculate(S);
        foreach (var i in CheckReport.Create(S).Issues) foreach (var t in new[] { i.Reason, i.Fact, i.Limit }) yield return t;
        foreach (var topic in Enum.GetValues<Topic>())
        {
            var e = Explainer.Explain(S, r, topic, topic == Topic.Line ? S.Lines.Keys.First() : default);
            yield return e.Title;
            foreach (var l in e.Lines) yield return l;
        }
        foreach (var row in S.Estimates.Values.SelectMany(v => Estimator.Calculate(S, v).Rows)) foreach (var t in new[] { row.Basis, row.Problem ?? "", row.Reasons }) yield return t;
        foreach (var text in new[] { "перенеси камеру 4 на 2 метра вправо", "поверни камеру 1 на 90 градусов", "высота камеры 4 — 3 метра", "архив 30 дней", "удали камеру 1", "удали всё", "камера", "запас 200 %", "покажи второй этаж", "добавь", "поставь камеру в подвале" })
        {
            var c = CommandParser.Parse(text, S, S.Floors.Values.OrderBy(f => f.Order).First().Id, null, CatalogSeed.TestModels);
            yield return c.Text;
            if (c is not Command.Propose p) continue;
            foreach (var t in p.Set.Notes.Concat(p.Set.Items.SelectMany(i => new[] { i.Title, i.Why }))) yield return t;
        }
    }

    // ---------- Данные пользователя ----------

    [Fact]
    public void D41_user_data_is_not_translated_even_when_it_equals_a_program_word()
    {
        // Помещение названо словом, которое есть в словаре.
        Assert.NotEqual("Материалы", En.T("Материалы"));
        Assert.Equal("Материалы: rotation 0° → 90°", En.Text("Материалы: поворот 0° → 90°"));
        Assert.Equal("There is no room “Материалы” on the plan.", En.Text("Помещения «Материалы» на плане нет."));
        string room = "Материалы";
        Assert.Equal("There is no room “Материалы” on the plan.", En.F($"Помещения «{room}» на плане нет."));
        // Незнакомый текст остаётся как есть.
        Assert.Equal("Кабинет Иванова, 2-й этаж", En.Text("Кабинет Иванова, 2-й этаж"));
        // Своё значение в списке с подсказками сохраняется, а выбранное из списка возвращается русским.
        string[] kinds = ["Заявка", "Звонок"];
        Assert.Equal("Выставка", Tr.Stored("Выставка", kinds));
        Assert.Equal("Звонок", Tr.Stored(Tr.Text("Звонок"), kinds));
    }

    /// <summary>Файл .visit и документ не зависят от языка окна: ядро хранит и печатает русские тексты.</summary>
    [Fact]
    public void D41_project_tables_and_messages_of_the_core_stay_russian()
    {
        string code = string.Join('\n', new[] { "Visit.Core", "Visit.Infrastructure", "Visit.Application" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(Root(), "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains("Language") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(File.ReadAllText));
        Assert.DoesNotContain("Tr.", Regex.Replace(code, @"\w+Tr\.", ""));
    }

    // ---------- Ввод чисел ----------

    [Theory]
    [InlineData("2,5", 2.5)]
    [InlineData("2.5", 2.5)]
    [InlineData(" 1 234,5 ", 1234.5)]
    [InlineData("1\u00A0234.5", 1234.5)]
    [InlineData("1\u202F234", 1234)]
    [InlineData("-0,75", -0.75)]
    public void D41_fraction_is_typed_with_a_comma_or_a_point(string text, double value)
    {
        Assert.True(Visit.Core.Numbers.TryParse(text, out var number));
        Assert.Equal(value, number, 9);
        Assert.True(Pricing.TryNumber(text, out var price));
        Assert.Equal((decimal)value, price);
    }

    [Theory]
    [InlineData("250 см", 2.5)]
    [InlineData("250 cm", 2.5)]
    [InlineData("2,5 м", 2.5)]
    [InlineData("2.5m", 2.5)]
    [InlineData("80 мм", 0.08)]
    public void D41_length_accepts_units_in_any_language(string text, double value)
    {
        Assert.True(Visit.Core.Numbers.TryParseLength(text, out var meters));
        Assert.Equal(value, meters, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("два")]
    [InlineData("1,2,3")]
    [InlineData("∞")]
    public void D41_wrong_number_is_rejected(string text) => Assert.False(Visit.Core.Numbers.TryParse(text, out _));
}
