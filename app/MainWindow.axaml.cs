using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FluentIcons.Common;
using Microsoft.Win32;

namespace AutoBrightness.App;

public partial class MainWindow : Window
{
    public const string TaskName = "Auto brightness (VEML7700)";
    private readonly Engine eng;
    private bool loading, dragging;
    private string? appliedLang;   // null until the first pass: XAML is written in English
    private DateTime resetArmed = DateTime.MinValue;
    public bool Pinned = true;
    public event Action? LanguageChanged;

    public MainWindow() : this(null!) { }   // previewer

    public MainWindow(Engine eng)
    {
        this.eng = eng;
        InitializeComponent();
        if (eng == null) return;
        Opened += (_, _) => Desk.RoundCorners(this);
        Closing += (_, e) => { e.Cancel = true; Hide(); };      // close = back to tray
        Deactivated += (_, _) => Hide();                         // a tray flyout: click elsewhere closes it
        Wire();
        eng.Changed += Refresh;
    }

    private Status S => eng.S;
    private string Set(string k, string d) => S.Set(k, d);

    // ---- window placement (BS1 Cooler: bottom-right above the tray, grows upward) -------------------
    public void ShowNearTray() { Show(); Anchor(); Activate(); }

    private void Anchor()
    {
        var scr = Screens.ScreenFromWindow(this) ?? Screens.Primary!;
        double scale = scr.Scaling;
        var wa = Desk.WorkArea(scr);
        Position = new PixelPoint(wa.Right - (int)(ClientSize.Width * scale) - 12,
                                  wa.Bottom - (int)(ClientSize.Height * scale) - 12);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible && Pinned) Anchor();
        if (change.Property == IsVisibleProperty && IsVisible) FitHeight();
    }

    private void FitHeight()
    {
        if (!Home.IsVisible) { Height = MaxHeight; return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (!Home.IsVisible) return;
            Home.Measure(new Size(Width, double.PositiveInfinity));
            Height = Math.Min(MaxHeight, Math.Ceiling(Home.DesiredSize.Height));
        }, DispatcherPriority.Background);
    }

    private void ShowPage(Control page)
    {
        Home.IsVisible = page == Home;
        SettingsPage.IsVisible = page == SettingsPage;
        FitHeight();
    }

    // ---- input -> engine commands ---------------------------------------------------------------------
    private void Wire()
    {
        SmartSwitch.IsCheckedChanged += (_, _) => { if (!loading) eng.Send("set mode " + (SmartSwitch.IsChecked == true ? "smart" : "manual")); };
        Slider(BriSlider, v => eng.Send($"bri {v}"), v => BriText.Text = $"{v}%");
        Slider(ConSlider, v => eng.Send($"con {v}"), v => ConText.Text = $"{v}%");
        ConLearnSwitch.IsCheckedChanged += (_, _) => { if (!loading) eng.Send("set contrast_learn " + (ConLearnSwitch.IsChecked == true ? 1 : 0)); };
        AutoBtn.Click += (_, _) => eng.Send("auto");
        TeachBtn.Click += (_, _) => eng.Send(S.Teach ? "teach off" : "teach on");
        TeachDoneBtn.Click += (_, _) => eng.Send("teach off");
        SavePointBtn.Click += (_, _) => eng.Send("save");
        SettingsBtn.Click += (_, _) => { ShowPage(SettingsPage); RefreshStartup(); };
        BackBtn.Click += (_, _) => ShowPage(Home);

        Seg(new[] { SpeedCalm, SpeedBalanced, SpeedFast }, new[] { "calm", "balanced", "fast" }, v => eng.Send("set speed " + v));
        Seg(new[] { RateSaver, RateNormal, RateFast }, new[] { "saver", "normal", "fast" }, v => eng.Send("set sensor_rate " + v));
        Slider(MinChangeSlider, v => eng.Send($"set min_change {v}"), v => MinChangeText.Text = $"{v}%");
        Slider(KeyStepSlider, v => eng.Send($"set key_step {v}"), v => KeyStepText.Text = $"{v}%");
        Slider(BriMinSlider, v => eng.Send($"set bri_min {v}"), _ => RangeLabel());
        Slider(BriMaxSlider, v => eng.Send($"set bri_max {v}"), _ => RangeLabel());
        LuxScaleSlider.ValueChanged += (_, _) => LuxScaleText.Text = $"{LuxScaleSlider.Value * 100:0}%";   // "×1.00" turned into "1.00×" in RTL
        Commit(LuxScaleSlider, () => eng.Send("set lux_scale " + LuxScaleSlider.Value.ToString("0.00", CultureInfo.InvariantCulture)));
        FsSlowSwitch.IsCheckedChanged += (_, _) => { if (!loading) eng.Send("set fs_slow " + (FsSlowSwitch.IsChecked == true ? 1 : 0)); };
        Slider(NightKSlider, v => eng.Send($"set night_k {6500 - v * 100}"), v => NightKText.Text = $"{6500 - v * 100} K");
        Slider(FsBoostSlider, v => eng.Send($"set fs_boost {v}"), v => FsBoostText.Text = $"+{v}%");
        Slider(LiftSlider, v => eng.Send($"set movie_lift {v}"), v => LiftText.Text = $"{v}%");
        Slider(PunchSlider, v => eng.Send($"set movie_punch {v}"), v => PunchText.Text = $"{v}%");
        Slider(VibSlider, v => eng.Send($"set movie_vib {v}"), v => VibText.Text = $"+{v}");        ColorSwitch.IsCheckedChanged += (_, _) => { if (!loading) eng.Send("set color " + (ColorSwitch.IsChecked == true ? 1 : 0)); };
        HudSwitch.IsCheckedChanged += (_, _) => { if (!loading) eng.Send("set hud " + (HudSwitch.IsChecked == true ? 1 : 0)); };
        AppStartSwitch.IsCheckedChanged += (_, _) => { if (!loading) SetLogonTask(AppStartSwitch.IsChecked == true); };
        LanguageBox.SelectionChanged += (_, _) => { if (!loading) eng.Send("set lang " + (LanguageBox.SelectedIndex == 1 ? "fa" : "en")); };
        ResetBtn.Click += (_, _) =>   // two presses within 4 s
        {
            if ((DateTime.Now - resetArmed).TotalSeconds < 4) { eng.Send("reset_learning"); resetArmed = DateTime.MinValue; ResetBtn.Content = Tx.Tr("Reset"); }
            else { resetArmed = DateTime.Now; ResetBtn.Content = Tx.Tr("Sure?"); }
        };
        AboutText.Text = $"Auto Brightness {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
    }

    // What the user just set on a slider: shown (thumb and %) until the engine's value gets there, or 3 s. The
    // status poll (150 ms) and the engine's fade after release otherwise pulled the number back and forth.
    private readonly Dictionary<Slider, (int v, DateTime until)> userSet = new();

    private int Shown(Slider s, int engine)
    {
        if (userSet.TryGetValue(s, out var u))
        {
            if (dragging || (u.v != engine && DateTime.Now < u.until)) return u.v;
            userSet.Remove(s);
        }
        return engine;
    }

    // one command when the drag ends, not one per pixel (BS1 Cooler)
    private void Slider(Slider s, Action<int> send, Action<int>? show = null)
    {
        s.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(s.Value);
            if (!loading) userSet[s] = (v, DateTime.Now.AddSeconds(3));
            show?.Invoke(v);
        };
        s.AddHandler(PointerPressedEvent, (_, _) => dragging = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        Commit(s, () => send((int)Math.Round(s.Value)));
    }

    private void Commit(Slider s, Action send)
    {
        s.AddHandler(PointerReleasedEvent, (_, _) => { dragging = false; if (!loading) send(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
        s.KeyUp += (_, _) => { if (!loading) send(); };
    }

    private void Seg(ToggleButton[] bs, string[] values, Action<string> send)
    {
        for (int i = 0; i < bs.Length; i++)
        {
            int k = i;
            bs[i].Click += (_, _) => { foreach (var b in bs) b.IsChecked = b == bs[k]; if (!loading) send(values[k]); };
        }
    }

    private static void Pick(ToggleButton[] bs, string[] values, string v)
    {
        for (int i = 0; i < bs.Length; i++) bs[i].IsChecked = values[i] == v;
    }

    private void RangeLabel() => RangeText.Text = Tx.Tr("{0} to {1}%", (int)BriMinSlider.Value, (int)BriMaxSlider.Value);

    // ---- engine status -> controls ----------------------------------------------------------------------
    public void Refresh()
    {
        if (appliedLang != Set("lang", "en")) ApplyLanguage(Set("lang", "en"));
        loading = true;
        bool live = S.Fresh, smart = S.Mode == "smart", ok = live && S.Sensor;
        // header: the room light when all is well, otherwise what's wrong
        string lux = S.Smooth >= 1000 ? (S.Smooth / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k" : S.Smooth.ToString(S.Smooth < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);
        StatusText.Text = ok ? $"{lux} {Tx.Tr("lux")}" : Tx.Tr(!live ? "Service not running" : S.Released ? "Sensor paused for an upload" : S.SensorPill == "Busy" ? "Sensor busy" : "Sensor not found");
        LinkIcon.Symbol = ok ? Symbol.Lightbulb : Symbol.PlugDisconnected;
        LinkIcon.Foreground = ok ? CurveView.Yellow : CurveView.Orange;
        HeldPill.IsVisible = live && (!smart || S.Manual || S.ConManual);
        FsPill.IsVisible = MovieBadge.IsVisible = live && S.Fullscreen;
        SmartSwitch.IsChecked = smart;

        int bri = Shown(BriSlider, S.Now), con = Shown(ConSlider, S.ConNow);
        BriText.Text = live ? $"{bri}%" : "–";
        ConText.Text = live && S.ContrastOk ? $"{con}%" : "–";
        if (!dragging)
        {
            BriSlider.Value = bri;
            ConSlider.Value = con;
        }
        bool conLearn = Set("contrast_learn", "1") == "1";
        ConLearnSwitch.IsChecked = conLearn;
        ConLearnSwitch.IsEnabled = ConSlider.IsEnabled = S.ContrastOk;
        ConHint.IsVisible = live && !S.ContrastOk;
        AutoBtn.IsVisible = smart && (S.Manual || S.ConManual);
        HeldText.Text = smart && S.LearnIn is int li ? Tx.Tr("Manual · {0} s", li) : Tx.Tr("Manual");
        TeachCard.IsVisible = S.Teach;
        Curve.Update(S, conLearn && S.ContrastOk);
        CurveInfo.Text = S.Samples.Count == 0 ? Tx.Tr("No points yet")
            : Tx.Tr("{0} points · ±{1}%", S.Samples.Count, (S.Loo ?? 0).ToString("0.#", CultureInfo.InvariantCulture));

        // settings page
        Pick(new[] { SpeedCalm, SpeedBalanced, SpeedFast }, new[] { "calm", "balanced", "fast" }, Set("speed", "balanced"));
        Pick(new[] { RateSaver, RateNormal, RateFast }, new[] { "saver", "normal", "fast" }, Set("sensor_rate", "normal"));
        if (!dragging)
        {
            MinChangeSlider.Value = int.Parse(Set("min_change", "2"));
            KeyStepSlider.Value = int.Parse(Set("key_step", "2"));
            BriMinSlider.Value = int.Parse(Set("bri_min", "5"));
            BriMaxSlider.Value = int.Parse(Set("bri_max", "100"));
            LuxScaleSlider.Value = double.Parse(Set("lux_scale", "1.0"), CultureInfo.InvariantCulture);
        }
        MinChangeText.Text = $"{(int)MinChangeSlider.Value}%";
        KeyStepText.Text = $"{(int)KeyStepSlider.Value}%";
        RangeLabel();
        FsSlowSwitch.IsChecked = Set("fs_slow", "1") == "1";
        HudSwitch.IsChecked = Set("hud", "0") == "1";
        ColorSwitch.IsChecked = Set("color", "1") == "1";
        if (!dragging)
        {
            NightKSlider.Value = (6500 - int.Parse(Set("night_k", "4500"))) / 100;
            FsBoostSlider.Value = int.Parse(Set("fs_boost", "10"));
            LiftSlider.Value = int.Parse(Set("movie_lift", "20"));
            PunchSlider.Value = int.Parse(Set("movie_punch", "30"));
            VibSlider.Value = int.Parse(Set("movie_vib", "15"));
        }
        NightKText.Text = $"{6500 - (int)NightKSlider.Value * 100} K";
        FsBoostText.Text = $"+{(int)FsBoostSlider.Value}%";
        LiftText.Text = $"{(int)LiftSlider.Value}%";
        PunchText.Text = $"{(int)PunchSlider.Value}%";
        VibText.Text = $"+{(int)VibSlider.Value}";
        Day1Row.IsVisible = Day1Sep.IsVisible = S.Day1LeftH > 0;   // gone once the first week is over
        Day1Text.Text = S.Day1LeftH > 24 ? Tx.Tr("{0} d left", Math.Ceiling(S.Day1LeftH / 24)) : Tx.Tr("{0} h left", Math.Ceiling(S.Day1LeftH));
        ToolTip.SetTip(SensorPill, S.SensorPill == "Busy" ? S.SensorError : S.Range);   // why it is busy / gain + integration time
        SensorPillText.Text = Tx.Tr(S.SensorPill);
        SensorPill.Background = SensorPill.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(ok ? "#2DB467" : "#F0922F"));
        LanguageBox.SelectedIndex = Set("lang", "en") == "fa" ? 1 : 0;
        loading = false;
    }

    private void RefreshStartup()
    {
        loading = true;
        bool svc = (Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\AutoBrightness")?.GetValue("Start") as int?) == 2;
        ServiceText.Text = Tx.Tr(svc && S.Fresh ? "Active" : "Off");
        ServicePill.Background = ServicePill.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(svc && S.Fresh ? "#2DB467" : "#F0922F"));
        AppStartSwitch.IsChecked = LogonTaskEnabled();
        loading = false;
    }

    // the user's own logon task: enabling it needs no admin
    private static dynamic? Task()
    {
        try { dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!; svc.Connect(); return svc.GetFolder("\\").GetTask(TaskName); }
        catch { return null; }
    }
    private static bool LogonTaskEnabled() { try { return Task()?.Enabled == true; } catch { return false; } }
    private static void SetLogonTask(bool on) { try { var t = Task(); if (t != null) t.Enabled = on; } catch { } }

    // ---- language -----------------------------------------------------------------------------------------
    public void ApplyLanguage(string lang)
    {
        Tx.Lang = appliedLang = lang;
        FlowDirection = lang == "fa" ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        BackIcon.Symbol = lang == "fa" ? Symbol.ArrowRight : Symbol.ArrowLeft;
        // Vazirmatn's line box keeps room for Persian descenders, so Latin text sat ~2 px high in every button.
        // English gets the Windows font; Persian keeps Vazirmatn. (Resource is app-wide: the HUD follows too.)
        Application.Current!.Resources["ContentControlThemeFontFamily"] = new Avalonia.Media.FontFamily(
            lang == "fa" ? "avares://AutoBrightness/Assets/Fonts#Vazirmatn" : "Segoe UI Variable Text, Segoe UI");
        Classes.Set("fa", lang == "fa");
        foreach (var o in this.GetLogicalDescendants())
        {
            switch (o)
            {
                case TextBlock t when t.Text != null: t.Text = Tx.Retranslate(t.Text); break;
                case ContentControl c when c.Content is string cs: c.Content = Tx.Retranslate(cs); break;
            }
        }
        LanguageChanged?.Invoke();
    }

    // ---- dev: draw the window to a PNG (the real window, minus the OS frame) ---------------------------------
    public void Snapshot(string path, string page)
    {
        ShowPage(page == "settings" ? SettingsPage : Home);
        double h = page == "settings" ? 1500 : Height;
        if (page == "settings") { SettingsPage.Measure(new Size(Width, double.PositiveInfinity)); h = SettingsPage.DesiredSize.Height + 40; MaxHeight = Height = h; }
        Measure(new Size(Width, h)); Arrange(new Rect(0, 0, Width, h));
        using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Width * 2, (int)h * 2), new Vector(192, 192));
        bmp.Render(this);
        bmp.Save(path);
    }
}
