using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace AutoBrightness.App;

/// The brightness bar: a small pill bottom-center above the taskbar, like Windows 11's own volume/brightness
/// flyout. Shows while brightness changes (or a manual value is waiting to be learned) and fades out after 2 s.
/// Never takes focus and never shows in the taskbar.
public sealed class HudWindow : Window
{
    private readonly Border fill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = CurveView.Orange, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock pct = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, MinWidth = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock caption = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer hide;
    private int? last;

    public HudWindow()
    {
        WindowDecorations = WindowDecorations.None;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; CanResize = false;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);   // grayscale: ClearType fringes on a transparent window
        SizeToContent = SizeToContent.WidthAndHeight;
        var track = new Border { Width = 150, Height = 6, CornerRadius = new CornerRadius(3), Child = fill, FlowDirection = FlowDirection.LeftToRight };
        track.Bind(Border.BackgroundProperty, this.GetResourceObservable("ControlStrongFillColorDisabledBrush"));
        var pill = new Border
        {
            CornerRadius = new CornerRadius(22), Padding = new Thickness(14, 10), BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12,
                Children =
                {
                    new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.Parse("#33F08A24")),
                                 Child = new SymbolIcon { Symbol = Symbol.BrightnessHigh, FontSize = 17, Foreground = CurveView.Orange, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
                    new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { caption, track } },
                    pct,
                },
            },
        };
        pill.Bind(Border.BackgroundProperty, this.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        pill.Bind(Border.BorderBrushProperty, this.GetResourceObservable("CardStrokeColorDefaultBrush"));
        caption.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextFillColorSecondaryBrush"));
        Content = pill;
        hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        hide.Tick += (_, _) => { hide.Stop(); Hide(); };
    }

    /// Called on every engine status: shows itself when brightness moved, while a manual value waits.
    public void Update(Status s, bool enabled)
    {
        bool changed = last != null && s.Now != last;
        last = s.Now;
        if (!enabled || !s.Fresh) { if (IsVisible) Hide(); return; }
        if (!changed && !(s.LearnIn is int && IsVisible)) return;
        pct.Text = $"{s.Now}%";
        fill.Width = 150 * Math.Clamp(s.Now, 0, 100) / 100.0;
        caption.Text = s.LearnIn is int li ? Tx.Tr("Manual · {0} s", li)
                     : s.Mode == "manual" ? Tx.Tr("Manual")
                     : $"{Tx.Tr("Automatic")} · {s.Smooth:0} {Tx.Tr("lux")}";
        FlowDirection = Tx.Lang == "fa" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Place();   // before Show: the first frame is already in the right spot
        if (!IsVisible) Show();
        hide.Stop(); hide.Start();
    }

    private void Place()
    {
        var scr = Screens.Primary;
        if (scr == null || Content is not Control c) return;
        c.Measure(Size.Infinity);   // the window's own size is a 1904 px default until the first layout pass
        var size = c.DesiredSize;
        double k = scr.Scaling;
        var wa = Desk.WorkArea(scr);
        Position = new PixelPoint(wa.X + (wa.Width - (int)(size.Width * k)) / 2, wa.Bottom - (int)(size.Height * k) - 24);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible) Place();
    }
}
