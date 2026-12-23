using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Условные обозначения устройств — одни и те же в каталоге и на плане.</summary>
public static class Glyphs
{
    private static readonly Dictionary<string, Brush> Cache = [];

    /// <summary>Рисунок лежит на белом листе: подложка плана или снимок в файл. Тогда цвета светлые при любой теме.</summary>
    public static bool Paper { get; set; }
    private static bool Dark => Theme.IsDark && !Paper;

    public static Brush Tone(string key) => Named(Palette.Get(key, Dark));
    public static Brush Canvas => Tone("Canvas");
    public static Brush Accent => Tone("Link");
    public static Brush Tray => Tone("TrayInk");
    public static Brush Cable => Tone("CableInk");
    public static Brush Selected => Tone("Selected");
    public static Brush Ink => Tone("Ink");
    public static Brush Muted => Tone("Muted");
    public static Brush Error => Tone("Error");
    /// <summary>Подложка подписи на плане.</summary>
    public static Brush Halo => Named(Palette.Get("Canvas", Dark).Replace("#", "#D9"));

    public static Brush Named(string color) => Cache.TryGetValue(color, out var b) ? b : Cache[color] = Theme.Frozen(color);
    /// <summary>Цвет линии или подписи, при необходимости осветлённый или затемнённый до читаемого на фоне рисунка.</summary>
    public static Brush Tint(string color) => Named(Palette.Readable(color, Palette.Get("Canvas", Dark)));
    /// <summary>Заливка под белую подпись.</summary>
    public static Brush Fill(string color) => Named(Palette.Fill(color));
    /// <summary>Цвет подписи в таблице: читается и в выделенной строке.</summary>
    public static Brush Row(string color) => Named(Palette.Readable(color, Palette.Get("Selection", Dark)));
    public static Brush Of(SystemKind k) => Named(Systems.Color(k));

    // Цвет типа кабеля всегда дублируется подписью.
    public static Brush Of(CableType c) => Tint(c.Color);

    /// <summary>Условное обозначение на плане: линии цвета системы на поле цвета чертежа, чтобы кабель и стены под ним не мешали.</summary>
    /// <remarks>Камера повёрнута по направлению взгляда, залитый объектив смотрит вперёд. Остальные обозначения — те же значки, что в ленте и списках.</remarks>
    public static void Draw(DrawingContext dc, DeviceType type, Point c, double rotationDeg, bool selected, SystemKind? system = null)
    {
        var ink = selected ? Selected : Tint(Systems.Color(system ?? Systems.Default(type)));
        if (type == DeviceType.Camera)
        {
            var pen = new Pen(ink, 1.5) { LineJoin = PenLineJoin.Miter };
            dc.PushTransform(new RotateTransform(rotationDeg, c.X, c.Y));
            dc.DrawRectangle(Canvas, null, new Rect(c.X - 14, c.Y - 9, 29, 18));
            dc.DrawLine(pen, new(c.X - 13, c.Y - 6), new(c.X - 13, c.Y + 6));
            dc.DrawLine(pen, new(c.X - 13, c.Y), new(c.X - 9, c.Y));
            dc.PushOpacity(0.35);
            dc.DrawRectangle(ink, null, new Rect(c.X - 9, c.Y - 5.5, 14, 11));
            dc.Pop();
            dc.DrawRectangle(null, pen, new Rect(c.X - 9, c.Y - 5.5, 14, 11));
            dc.DrawGeometry(ink, null, Polygon(c, new(5, -2.5), new(12, -7.5), new(12, 7.5), new(5, 2.5)));
            dc.Pop();
            return;
        }
        double size = type == DeviceType.Cabinet ? 26 : 22;
        dc.DrawRectangle(Canvas, null, new Rect(c.X - size / 2, c.Y - size / 2, size, size));
        Icon.Draw(dc, Tools.Icon(type), c, size, ink, ink, 1.5);
    }

    private static StreamGeometry Polygon(Point c, params Point[] p)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new(c.X + p[0].X, c.Y + p[0].Y), true, true);
            foreach (var q in p.Skip(1)) x.LineTo(new(c.X + q.X, c.Y + q.Y), true, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>Значок устройства в списках: цвета его системы; крупный — в два тона, как в ленте.</summary>
public sealed class DeviceIcon : FrameworkElement
{
    public static readonly DependencyProperty TypeProperty = DependencyProperty.Register(nameof(Type), typeof(DeviceType), typeof(DeviceIcon), new FrameworkPropertyMetadata(DeviceType.Camera, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(DeviceIcon), new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    // Со сменой темы меняется цвет текста: по нему значок и перерисовывается.
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(DeviceIcon), new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public DeviceType Type { get => (DeviceType)GetValue(TypeProperty); set => SetValue(TypeProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    protected override Size MeasureOverride(Size s) => new(Size, Size);
    protected override void OnRender(DrawingContext dc)
    {
        var color = Glyphs.Row(Systems.Color(Systems.Default(Type)));
        Icon.Draw(dc, Tools.Icon(Type), new(RenderSize.Width / 2, RenderSize.Height / 2), Size, Size >= 24 ? (Brush)GetValue(ForegroundProperty) : color, color);
    }
}
