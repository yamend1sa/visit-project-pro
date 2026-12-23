using System.Windows;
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

    public static void Draw(DrawingContext dc, DeviceType type, Point c, double rotationDeg, bool selected, SystemKind? system = null)
    {
        var brush = selected ? Selected : Of(system ?? Systems.Default(type));
        var edge = new Pen(Brushes.White, 1.5);
        switch (type)
        {
            case DeviceType.Camera:
                dc.PushTransform(new RotateTransform(rotationDeg, c.X, c.Y));
                dc.DrawGeometry(Named("#331F7A9C"), null, Polygon(c, new(4, 0), new(30, -14), new(30, 14)));
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 9, c.Y - 6, 14, 12), 2, 2);
                dc.DrawGeometry(brush, edge, Polygon(c, new(5, -2), new(11, -6), new(11, 6), new(5, 2)));
                dc.Pop();
                break;
            case DeviceType.Cabinet:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 11, c.Y - 11, 22, 22), 2, 2);
                for (int i = -1; i <= 1; i++) dc.DrawLine(edge, new(c.X - 7, c.Y + i * 5), new(c.X + 7, c.Y + i * 5));
                break;
            case DeviceType.Switch:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 12, c.Y - 7, 24, 14), 2, 2);
                for (int i = 0; i < 4; i++) dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 8.5 + i * 4.6, c.Y - 1.5, 3, 3));
                break;
            case DeviceType.Socket:
                dc.DrawEllipse(brush, edge, c, 8, 8);
                dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 3.5, c.Y - 2.5, 7, 5));
                break;
            case DeviceType.AccessPoint:
                dc.DrawEllipse(brush, edge, c, 9, 9);
                dc.DrawEllipse(null, edge, c, 5, 5);
                dc.DrawEllipse(Brushes.White, null, c, 1.7, 1.7);
                break;
            case DeviceType.Reader:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 7, c.Y - 10, 14, 20), 2, 2);
                dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 4, c.Y - 1.5, 8, 3));
                break;
            case DeviceType.DoorPhone:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 8, c.Y - 11, 16, 22), 2, 2);
                dc.DrawEllipse(Brushes.White, null, new(c.X, c.Y - 4), 3, 3);
                dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 3, c.Y + 3, 6, 3));
                break;
            case DeviceType.FireDetector:
                dc.DrawEllipse(brush, edge, c, 9, 9);
                dc.DrawGeometry(Brushes.White, null, Polygon(c, new(0, -5), new(4, 4), new(-4, 4)));
                break;
            case DeviceType.MotionDetector:
                dc.DrawGeometry(brush, edge, Polygon(c, new(0, -10), new(10, 8), new(-10, 8)));
                dc.DrawEllipse(Brushes.White, null, new(c.X, c.Y + 2), 2.5, 2.5);
                break;
            case DeviceType.Speaker:
                dc.DrawGeometry(brush, edge, Polygon(c, new(-9, -4), new(-2, -4), new(7, -10), new(7, 10), new(-2, 4), new(-9, 4)));
                break;
            case DeviceType.Phone:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 9, c.Y - 9, 18, 18), 3, 3);
                for (int i = 0; i < 9; i++) dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 5 + i % 3 * 4, c.Y - 5 + i / 3 * 4, 2, 2));
                break;
            case DeviceType.Recorder or DeviceType.Server:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 12, c.Y - (type == DeviceType.Server ? 10 : 7), 24, type == DeviceType.Server ? 20 : 14), 2, 2);
                for (int i = type == DeviceType.Server ? -1 : 0; i <= 0; i++) { dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 8.5, c.Y + 1 + i * 8, 11, 2.5)); dc.DrawEllipse(Brushes.White, null, new(c.X + 7, c.Y + 2.2 + i * 8), 2, 2); }
                break;
            case DeviceType.Ups or DeviceType.Battery:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 9, c.Y - 9, 18, 19), 2, 2);
                dc.DrawGeometry(Brushes.White, null, Polygon(c, new(1, -6), new(-4, 1), new(0, 1), new(-1, 7), new(4, -1), new(0, -1)));
                break;
            case DeviceType.PatchPanel or DeviceType.OpticalCross:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 13, c.Y - 6, 26, 12), 1, 1);
                for (int i = 0; i < 5; i++) if (type == DeviceType.PatchPanel) dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 10.5 + i * 4.5, c.Y - 1.5, 3, 3)); else dc.DrawEllipse(Brushes.White, null, new(c.X - 9 + i * 4.5, c.Y), 1.6, 1.6);
                break;
            case DeviceType.Organizer or DeviceType.Shelf or DeviceType.Pdu or DeviceType.Fan:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 13, c.Y - 6, 26, 12), 1, 1);
                if (type == DeviceType.Shelf) dc.DrawRectangle(Brushes.White, null, new Rect(c.X - 10, c.Y + 1, 20, 2));
                else for (int i = -1; i <= 1; i++) if (type == DeviceType.Organizer) dc.DrawRectangle(null, new Pen(Brushes.White, 1.3), new Rect(c.X - 2.5 + i * 7.5, c.Y - 2.5, 5, 5)); else dc.DrawEllipse(type == DeviceType.Pdu ? Brushes.White : null, new Pen(Brushes.White, 1.3), new(c.X + i * 7.5, c.Y), 2.6, 2.6);
                break;
            case DeviceType.RadioBridge:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 9, c.Y - 9, 12, 18), 2, 2);
                foreach (double r in new[] { 4.5, 8.5 }) dc.DrawGeometry(null, new Pen(brush, 2), Geometry.Parse(FormattableString.Invariant($"M {c.X + 3 + r / 2},{c.Y - r} A {r},{r} 0 0 1 {c.X + 3 + r / 2},{c.Y + r}")));
                break;
            case DeviceType.PoeExtender or DeviceType.Sfp:
                dc.DrawRoundedRectangle(brush, edge, new Rect(c.X - 10, c.Y - 6, 20, 12), 2, 2);
                dc.DrawGeometry(Brushes.White, null, Polygon(c, new(-6, -1), new(1, -1), new(1, -4), new(6, 0), new(1, 4), new(1, 1), new(-6, 1)));
                break;
            case DeviceType.PowerPoint:
                dc.DrawEllipse(brush, edge, c, 9, 9);
                dc.DrawGeometry(Brushes.White, null, Polygon(c, new(1, -6), new(-4, 1), new(0, 1), new(-1, 6), new(4, -1), new(0, -1)));
                break;
        }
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

public sealed class DeviceIcon : FrameworkElement
{
    public static readonly DependencyProperty TypeProperty = DependencyProperty.Register(nameof(Type), typeof(DeviceType), typeof(DeviceIcon), new FrameworkPropertyMetadata(DeviceType.Camera, FrameworkPropertyMetadataOptions.AffectsRender));
    public DeviceType Type { get => (DeviceType)GetValue(TypeProperty); set => SetValue(TypeProperty, value); }
    protected override Size MeasureOverride(Size s) => new(28, 24);
    protected override void OnRender(DrawingContext dc)
    {
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        Glyphs.Draw(dc, Type, new(RenderSize.Width / 2, RenderSize.Height / 2), 0, false);
    }
}
