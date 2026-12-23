using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Visit.Application;

namespace Visit.Desktop;

/// <summary>Линейка у края чертежа: метры плана и положение курсора.</summary>
public sealed class PlanRuler : FrameworkElement
{
    public const double Thickness = 20;
    private PlanView _plan = null!;
    private double? _at;

    public Orientation Orientation { get; set; }

    public void Bind(PlanView plan)
    {
        _plan = plan;
        plan.PlaceChanged += InvalidateVisual;
        plan.MouseMove += (_, e) => { var p = e.GetPosition(plan); _at = Orientation == Orientation.Horizontal ? p.X : p.Y; if (IsVisible) InvalidateVisual(); };
        plan.MouseLeave += (_, _) => { _at = null; InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        var back = Theme.Get("Panel");
        dc.DrawRectangle(back, null, new Rect(RenderSize));
        if (_plan is null) return;
        bool flat = Orientation == Orientation.Horizontal;
        double length = flat ? ActualWidth : ActualHeight, scale = _plan.Place.Scale, shift = flat ? _plan.Place.Offset.X : _plan.Place.Offset.Y;
        var line = new Pen(Theme.Get("Border"), 1);
        var tick = new Pen(Theme.Get("Thumb"), 1);
        if (flat) dc.DrawLine(line, new(0, Thickness - .5), new(length, Thickness - .5)); else dc.DrawLine(line, new(Thickness - .5, 0), new(Thickness - .5, length));
        var (bold, fine) = Ticks.Step(scale);
        int every = (int)Math.Round(bold / fine);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (long i = (long)Math.Ceiling(-shift / scale / fine); i * fine * scale + shift < length; i++)
        {
            double at = Math.Round(i * fine * scale + shift) + .5;
            bool main = i % every == 0;
            double size = main ? 9 : 4;
            if (flat) dc.DrawLine(tick, new(at, Thickness - size), new(at, Thickness)); else dc.DrawLine(tick, new(Thickness - size, at), new(Thickness, at));
            if (!main) continue;
            var text = new FormattedText((i * fine).ToString("0.###", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 9.5, Theme.Get("Muted"), dpi);
            if (flat) dc.DrawText(text, new(at + 3, 1));
            else
            {
                dc.PushTransform(new RotateTransform(-90, 1, at - 3));
                dc.DrawText(text, new(1, at - 3));
                dc.Pop();
            }
        }
        if (_at is not { } here) return;
        var mark = new Pen(Theme.Get("Link"), 1.5);
        if (flat) dc.DrawLine(mark, new(here, 0), new(here, Thickness)); else dc.DrawLine(mark, new(0, here), new(Thickness, here));
    }
}

/// <summary>Перекрестие во всё поле чертежа. Отдельный слой: за курсором план заново не рисуется.</summary>
public sealed class PlanCross : FrameworkElement
{
    private Point? _at;
    private PlanView _plan = null!;

    public PlanCross() => IsHitTestVisible = false;

    public void Bind(PlanView plan)
    {
        _plan = plan;
        plan.MouseMove += (_, e) => { _at = e.GetPosition(plan); if (IsVisible) InvalidateVisual(); };
        plan.MouseLeave += (_, _) => { _at = null; InvalidateVisual(); };
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_at is not { } p || _plan is null) return;
        // На белом листе фотоподложки линии тёмные, на тёмном поле — светлые.
        var pen = new Pen(_plan.OnPaper ? Glyphs.Named("#80303840") : Glyphs.Named(Theme.IsDark ? "#70C8D2DC" : "#70404A54"), 1);
        double x = Math.Round(p.X) + .5, y = Math.Round(p.Y) + .5, gap = 6;
        dc.DrawLine(pen, new(x, 0), new(x, Math.Max(0, y - gap)));
        dc.DrawLine(pen, new(x, y + gap), new(x, Math.Max(ActualHeight, y + gap)));
        dc.DrawLine(pen, new(0, y), new(Math.Max(0, x - gap), y));
        dc.DrawLine(pen, new(x + gap, y), new(Math.Max(ActualWidth, x + gap), y));
    }
}
