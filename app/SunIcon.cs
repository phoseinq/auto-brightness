using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AutoBrightness.App;

/// Tray and window icon, drawn at runtime (no .ico to ship): an orange disc with a sun, like the header icon.
/// The fill of the sun's core shows the current brightness, so the tray itself reads as a gauge.
public static class SunIcon
{
    public static Bitmap Draw(double level = 0.6, bool movie = false)
    {
        const int n = 64;
        var bmp = new RenderTargetBitmap(new PixelSize(n, n));
        var orange = new SolidColorBrush(Color.Parse("#F0922F"));
        var dark = new SolidColorBrush(Color.Parse("#2A1600"));
        using (var dc = bmp.CreateDrawingContext())
        {
            var c = new Point(n / 2.0, n / 2.0);
            dc.DrawEllipse(orange, null, c, n / 2.0 - 1, n / 2.0 - 1);
            var ray = new Pen(dark, n * 0.07, lineCap: PenLineCap.Round);
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4, r1 = n * 0.27, r2 = n * 0.38;
                dc.DrawLine(ray, new Point(c.X + r1 * Math.Cos(a), c.Y + r1 * Math.Sin(a)), new Point(c.X + r2 * Math.Cos(a), c.Y + r2 * Math.Sin(a)));
            }
            double rc = n * 0.17;
            dc.DrawEllipse(null, new Pen(dark, n * 0.06), c, rc, rc);
            using (dc.PushClip(new Rect(c.X - rc, c.Y + rc - 2 * rc * Math.Clamp(level, 0, 1), 2 * rc, 2 * rc)))
                dc.DrawEllipse(dark, null, c, rc, rc);
            if (movie)   // teal play badge, bottom right, dark ring to stand apart at 16 px (BS1 Cooler's quiet badge)
            {
                double r = n * 0.27, b = n - r - 1;
                dc.DrawEllipse(new SolidColorBrush(Color.Parse("#14B8A6")), new Pen(new SolidColorBrush(Color.Parse("#202020")), n * 0.05), new Point(b, b), r, r);
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(new Point(b - r * 0.32, b - r * 0.45), true);
                    g.LineTo(new Point(b + r * 0.5, b));
                    g.LineTo(new Point(b - r * 0.32, b + r * 0.45));
                    g.EndFigure(true);
                }
                dc.DrawGeometry(Brushes.White, null, tri);
            }
        }
        return bmp;
    }
}
