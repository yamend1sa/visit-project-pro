namespace Visit.Application;

/// <summary>Шаг сетки и линеек: 1, 2 или 5 единиц нужного порядка.</summary>
public static class Ticks
{
    /// <summary>Шаг подписей линейки и жирных линий сетки, м: не меньше <paramref name="least"/> точек экрана.</summary>
    public static (double Bold, double Fine) Step(double scale, double least = 64)
    {
        double raw = least / scale, power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var (k, parts) in new[] { (1, 5), (2, 4), (5, 5), (10, 5) }) if (k * power >= raw - 1e-12) return (k * power, k * power / parts);
        return (10 * power, 2 * power);
    }
}
