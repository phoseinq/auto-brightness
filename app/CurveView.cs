using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AutoBrightness.App;

/// The learned curves on a log-lux axis: brightness (orange, filled), contrast (purple, dashed), the user's points,
/// and a ring at the current room light. Always drawn left-to-right (it is a chart, not text).
public sealed class CurveView : Control
{
    public static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#F0922F"));
    public static readonly IBrush Yellow = new SolidColorBrush(Color.Parse("#EFB627"));
    public static readonly IBrush Purple = new SolidColorBrush(Color.Parse("#9B74F7"));
    private const double LogMin = 0, LogMax = 4.7;   // 1 lux .. 50 k lux: a room never goes darker or brighter than that

    public List<(double lux, int bri, int con)> Curve = new();
    public List<(double lux, int pct)> Points = new(), PointsC = new();
    public double Lux;
    public bool ShowContrast = true;

    public CurveView() { FlowDirection = FlowDirection.LeftToRight; ClipToBounds = true; }

    public void Update(Status s, bool showContrast)
    {
        Curve = s.Curve; Points = s.Samples; PointsC = s.SamplesC; Lux = s.Smooth; ShowContrast = showContrast;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height, top = 8, bottom = h - 18;
        double X(double lux) => (Math.Clamp(Math.Log10(Math.Max(lux, 1e-3)), LogMin, LogMax) - LogMin) / (LogMax - LogMin) * w;
        double Y(double pct) => bottom - pct / 100.0 * (bottom - top);
        var muted = new SolidColorBrush(Colors.White, 0.6);   // FindResource gave the light-theme (near black) text color here
        var card = new SolidColorBrush(Color.Parse("#2B2B2B"));   // the card color under the dots (same theme-lookup issue)
        var faint = new Pen(new SolidColorBrush(Colors.White, 0.07), 1);

        // grid: faint lines at 0/50/100 % and at every decade, labels under the decades
        foreach (var pct in new[] { 0, 50, 100 }) dc.DrawLine(faint, new Point(0, Y(pct)), new Point(w, Y(pct)));
        foreach (var (lx, label) in new[] { (1.0, "1"), (10.0, "10"), (100.0, "100"), (1000.0, "1k"), (10000.0, "10k") })
        {
            double x = X(lx);
            if (x > 0.5) dc.DrawLine(faint, new Point(x, top), new Point(x, bottom));
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10.5, muted);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, 0, w - ft.Width), bottom + 4));
        }
        if (Curve.Count < 2) return;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open())
        using (var a = area.Open())
        {
            a.BeginFigure(new Point(0, bottom), true);
            for (int i = 0; i < Curve.Count; i++)
            {
                var p = new Point(X(Curve[i].lux), Y(Curve[i].bri));
                if (i == 0) g.BeginFigure(p, false); else g.LineTo(p);
                a.LineTo(p);
            }
            a.LineTo(new Point(w, bottom));
            a.EndFigure(true);
            g.EndFigure(false);
        }
        // orange fading to nothing, not a flat brown slab
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(70, 0xF0, 0x92, 0x2F), 0), new GradientStop(Color.FromArgb(0, 0xF0, 0x92, 0x2F), 1) },
        };
        dc.DrawGeometry(fill, null, area);

        if (ShowContrast)
        {
            var con = new StreamGeometry();
            using (var g = con.Open())
            {
                g.BeginFigure(new Point(X(Curve[0].lux), Y(Curve[0].con)), false);
                foreach (var c in Curve.Skip(1)) g.LineTo(new Point(X(c.lux), Y(c.con)));
                g.EndFigure(false);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#9B74F7"), 0.75), 1.4, new DashStyle(new double[] { 4, 3 }, 0)), con);
        }
        dc.DrawGeometry(null, new Pen(Orange, 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);

        // the user's points: small dots with a card-colored ring so they read on top of the line
        var ring = new Pen(card, 1.5);
        if (ShowContrast) foreach (var (lx, pct) in PointsC) dc.DrawEllipse(Purple, ring, new Point(X(lx), Y(pct)), 2.6, 2.6);
        foreach (var (lx, pct) in Points) dc.DrawEllipse(new SolidColorBrush(Colors.White, 0.85), ring, new Point(X(lx), Y(pct)), 2.6, 2.6);

        if (Lux > 0)   // where the room is now: on the line, with a soft halo
        {
            var at = new Point(X(Lux), Y(BriAt(Lux)));
            dc.DrawLine(new Pen(new SolidColorBrush(Colors.White, 0.25), 1), new Point(at.X, top), new Point(at.X, bottom));
            dc.DrawEllipse(new SolidColorBrush(Color.Parse("#F0922F"), 0.25), null, at, 10, 10);
            dc.DrawEllipse(Orange, new Pen(Brushes.White, 2), at, 5.5, 5.5);
        }
    }

    /// The curve's brightness at a lux value: linear in log-lux between the engine's sample points.
    private double BriAt(double lux)
    {
        double l = Math.Log10(Math.Max(lux, 1e-3));
        for (int i = 1; i < Curve.Count; i++)
        {
            double a = Math.Log10(Curve[i - 1].lux), b = Math.Log10(Curve[i].lux);
            if (l <= b) return Curve[i - 1].bri + (Curve[i].bri - Curve[i - 1].bri) * Math.Clamp((l - a) / (b - a), 0, 1);
        }
        return Curve[^1].bri;
    }
}
