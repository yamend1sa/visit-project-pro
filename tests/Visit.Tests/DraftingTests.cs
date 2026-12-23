using System.Text.RegularExpressions;
using Visit.Application;
using Visit.Core;
using Xunit;

namespace Visit.Tests;

/// <summary>Поле чертежа: сетка, линейки, тёмный чертёж и полоса инструментов.</summary>
public class DraftingTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "VisitProjectPro.slnx"))) d = d.Parent;
        return d.FullName;
    }

    [Theory]
    [InlineData(20, 5, 1)]      // 64 точки — 3,2 м: ближайший шаг 5 м, мелкий 1 м
    [InlineData(64, 1, 0.2)]
    [InlineData(40, 2, 0.5)]
    [InlineData(2000, 0.05, 0.01)]
    [InlineData(0.5, 200, 50)]
    public void GridStepIsRoundAndWideEnough(double scale, double bold, double fine)
    {
        var step = Ticks.Step(scale);
        Assert.Equal(bold, step.Bold, 9);
        Assert.Equal(fine, step.Fine, 9);
        for (double k = 0.5; k <= 2000; k *= 1.07)
        {
            var (b, f) = Ticks.Step(k);
            Assert.InRange(b * k, 64 - 1e-6, 64 * 2.5 + 1e-6);
            Assert.True(f * k >= 12, $"{k}: мелкая сетка через {f * k:0.#} точки");
            Assert.Equal(Math.Round(b / f), b / f, 6);
        }
    }

    [Fact]
    public void DarkSheetInvertsLightnessAndKeepsHue()
    {
        uint[] p = [0xFFFFFFFF, 0xFF000000, 0xFFFF0000, 0xFFF5F5F5, 0xFF808080, 0xFF000080];
        DrawingTone.Darken(p);
        Assert.Equal(0u, p[0]);             // белая бумага прозрачна
        Assert.Equal(0xFFFFFFFF, p[1]);     // чёрная линия стала белой
        Assert.Equal(0xFFFF0000, p[2]);     // чистый красный не изменился
        Assert.Equal(0u, p[3]);             // шум скана убран
        Assert.Equal(0x7F7F7F7Fu, p[4]);    // серая линия — полупрозрачная белая
        Assert.Equal(0xFF7F7FFF, p[5]);     // тёмно-синий посветлел
        foreach (uint v in p) foreach (int shift in new[] { 0, 8, 16 }) Assert.True((v >> shift & 255) <= v >> 24, "цвет уже умножен на прозрачность");
        for (uint r = 0; r < 256; r += 15) for (uint g = 0; g < 256; g += 15) for (uint b = 0; b < 256; b += 15)
        {
            uint[] one = [0xFF000000 | r << 16 | g << 8 | b];
            DrawingTone.Darken(one);
            foreach (int shift in new[] { 0, 8, 16 }) Assert.True((one[0] >> shift & 255) <= one[0] >> 24);
        }
    }

    [Fact]
    public void ScanIsDrawingAndPhotoIsNot()
    {
        uint[] scan = [.. Enumerable.Repeat(0xFFF4F4F2u, 80), .. Enumerable.Repeat(0xFF202020u, 20)], photo = [.. Enumerable.Range(0, 100).Select(i => 0xFF000000u | (uint)i * 0x020202u)];
        Assert.True(DrawingTone.IsDrawing(scan));
        Assert.False(DrawingTone.IsDrawing(photo));
        Assert.False(DrawingTone.IsDrawing([]));
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(Root(), "src", "Visit.Desktop", name));

    /// <summary>Каждый инструмент остаётся доступен мышью на ленте, а клавиша указана только у существующего инструмента.</summary>
    [Fact]
    public void RibbonHoldsEveryTool()
    {
        var tools = Regex.Match(Read("MainViewModel.cs"), @"enum Tool\s*\{([^}]*)\}").Groups[1].Value.Split([',', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var build = Regex.Match(Read("MainRibbon.cs"), @"private void BuildRibbon\(\).*?\n    \}", RegexOptions.Singleline).Value;
        var shown = Regex.Matches(build, @"Tool\.(\w+)").Select(m => m.Groups[1].Value).Where(tools.Contains).Distinct();
        // Перспектива нужна только фотографии и включается командой «Исправить перспективу фото».
        Assert.Equal([.. tools.Where(t => t != "Perspective").Order()], shown.Order());
        Assert.All(HotKeys.All.Where(k => k.Id.StartsWith("tool.")), k => Assert.Contains(k.Id[5..], tools));
        Assert.All(Enum.GetNames<DeviceType>().Where(d => d is not ("Disk" or "Battery" or "Sfp")), d => Assert.Contains(d, tools));
    }

    /// <summary>Значок из разметки и кода есть в наборе, иначе окно упало бы при показе, а лишних значков в наборе нет.</summary>
    [Fact]
    public void EveryIconExists()
    {
        string dir = Path.Combine(Root(), "src", "Visit.Desktop");
        var known = Regex.Matches(Read("Icons.cs"), @"\[""(\w+)""\] = \[").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(known.Count > 100);
        var used = new HashSet<string>();
        void Find(string text, string pattern) { foreach (Match m in Regex.Matches(text, pattern)) foreach (var g in m.Groups.Values.Skip(1)) if (g.Success) used.Add(g.Value); }
        foreach (var f in Directory.GetFiles(dir, "*.xaml")) Find(File.ReadAllText(f), @"(?:Kind|WideIcon)(?:""\s+Value)?=""(\w+)""");
        foreach (var f in Directory.GetFiles(dir, "*.cs").Where(f => Path.GetFileName(f) != "Icons.cs"))
        {
            string code = File.ReadAllText(f);
            Find(code, @"\bKind = (?:[\w. ]+ \? )?""(\w+)""(?: : ""(\w+)"")?");
            Find(code, @"Icon\.Draw\(\w+, ""(\w+)""");
            if (Path.GetFileName(f) is "Tools.cs") Find(code, @"=> ""(\w+)""");
            if (Path.GetFileName(f) is "GoodsRow.cs") Find(code, @"\(""[^""]+"", ""(\w+)""\)|\? ""(\w+)"" : ""(\w+)""");
            if (Path.GetFileName(f) is "MainRibbon.cs") Find(code, @"Tr\.T\(""[^""]*""\), ""(\w+)""");
        }
        Assert.Contains("eyeOff", used);
        Assert.Empty(used.Except(known));
        Assert.Empty(known.Except(used));
    }
}
