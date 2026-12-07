using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AutoBrightness.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--reset-color"]) { GpuColor.Reset(); return 0; }   // installer: the app was killed, colors back to normal
        if (args.Length == 3 && args[0] == "--place")   // --place <lat> <lon>: stored rounded and encrypted, for sun times
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (!double.TryParse(args[1], System.Globalization.NumberStyles.Float, inv, out double lat) || Math.Abs(lat) > 90
                || !double.TryParse(args[2], System.Globalization.NumberStyles.Float, inv, out double lon) || Math.Abs(lon) > 180) return 1;
            Sun.SavePlace(lat, lon);
            return 0;
        }
        bool smoke = args.Contains("--smoke");   // dev: render pages to PNG from a sample status, no engine needed
        using var single = new Mutex(true, smoke ? @"Local\AutoBrightnessSmoke" : @"Local\AutoBrightnessApp", out bool first);
        if (!first) return 0;   // ponytail: second launch just exits; the tray icon is the way back in
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "avares://AutoBrightness/Assets/Fonts#Vazirmatn" })
            .AfterSetup(b => Setup((IClassicDesktopStyleApplicationLifetime)b.Instance!.ApplicationLifetime!, args))
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    private static void Setup(IClassicDesktopStyleApplicationLifetime life, string[] args)
    {
        var eng = new Engine();
        var win = new MainWindow(eng);
        var hud = new HudWindow();
        win.Icon = new WindowIcon(SunIcon.Draw());

        if (args.Contains("--smoke"))
        {
            string png = args.SkipWhile(a => a != "--png").Skip(1).FirstOrDefault() ?? "shot";
            string lang = args.SkipWhile(a => a != "--lang").Skip(1).FirstOrDefault() ?? "en";
            var fake = Engine.Parse(JsonDocument.Parse(SampleStatus(lang)).RootElement);
            typeof(Engine).GetProperty("S")!.SetValue(eng, fake);
            win.Pinned = false;
            win.ShowInTaskbar = false; win.ShowActivated = false;
            win.Position = new PixelPoint(-32000, -32000);
            win.Show();
            win.Refresh();
            DispatcherTimer.RunOnce(() =>
            {
                win.Snapshot(png + "-home.png", "home");
                win.Snapshot(png + "-settings.png", "settings");

                SunIcon.Draw(fake.Now / 100.0, fake.Fullscreen).Save(png + "-icon.png");
                foreach (var c in Tx.Collisions()) Console.WriteLine("translation collision: " + c);
                // sun: London 2026-06-21 is 03:43 / 20:21 UTC (timeanddate); white point 6500 K = no change
                var (rise, set) = Sun.Times(new DateTime(2026, 6, 21, 0, 0, 0, DateTimeKind.Utc), 51.51, -0.13)!.Value;
                if (Math.Abs((rise - new DateTime(2026, 6, 21, 3, 43, 0)).TotalMinutes) > 3 || Math.Abs((set - new DateTime(2026, 6, 21, 20, 21, 0)).TotalMinutes) > 3)
                    Console.WriteLine($"sun times wrong: {rise:HH:mm} {set:HH:mm}");
                // London 21 June: noon 0; 23:00 is 2.7 h after the 20:21 sunset (exponential evening: ~0.15); 02:00 before sunrise: 1
                if (Sun.Night(new DateTime(2026, 6, 21, 12, 0, 0, DateTimeKind.Utc), 51.51, -0.13) != 0 || Sun.Night(new DateTime(2026, 6, 21, 23, 0, 0, DateTimeKind.Utc), 51.51, -0.13) is < 0.1 or > 0.2
                    || Sun.Night(new DateTime(2026, 6, 21, 2, 0, 0, DateTimeKind.Utc), 51.51, -0.13) != 1)
                    Console.WriteLine("night wrong");
                // sensor pill: a port another program holds is "Busy", not "Not found" (2026-12-07)
                Status St(string j) => Engine.Parse(JsonDocument.Parse(j.Replace("NOW", (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture))).RootElement);
                if (St("""{"sensor": false, "sensor_error": "COM3: Access is denied.", "t": NOW}""").SensorPill != "Busy"
                    || St("""{"sensor": false, "sensor_error": null, "t": NOW}""").SensorPill != "Not found"
                    || St("""{"sensor": true, "sensor_error": null, "t": NOW}""").SensorPill != "Connected"
                    || St("""{"sensor": false, "sensor_error": "COM3: x", "t": 1}""").SensorPill != "Not found")   // stale status: engine gone
                    Console.WriteLine("sensor pill wrong");
                if (Sun.DefaultPlace() is not { lat: >= -90 and <= 90, lon: >= -180 and <= 180 }) Console.WriteLine("default place wrong");
                if (GpuColor.Gains(6500) != (1, 1, 1) || GpuColor.Gains(4500) is not { r: 1, g: < 0.9, b: < 0.8 })
                    Console.WriteLine("white point wrong: " + GpuColor.Gains(4500));
                // movie curve: black stays black, shadows lifted, highlights up, ends fixed (values from the frame test)
                if (GpuColor.Curve(0, 0.13, 0.3) != 0 || GpuColor.Curve(1, 0.13, 0.3) != 1 || GpuColor.Curve(0.01, 0.132, 0.3) > 0.012
                    || GpuColor.Curve(0.1, 0.132, 0.3) < 0.13 || GpuColor.Curve(0.75, 0.132, 0.3) < 0.81 || GpuColor.Curve(0.5, 0, 0) != 0.5)
                    Console.WriteLine("movie curve wrong");
                foreach (var o in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(win))   // every XAML text translated?
                    if (o is TextBlock { Text: { } t } && System.Text.RegularExpressions.Regex.IsMatch(t, "[a-z]{3}") && !Tx.Known(t)
                        && t is not ("VEML7700" or "lux") && !t.StartsWith("Auto Brightness ") && !t.Contains('·') && !t.Any(char.IsDigit))   // numbers = live values
                        Console.WriteLine("untranslated: " + t);
                win.FindControl<Avalonia.Controls.Primitives.ToggleButton>("SecMovies")!.IsChecked = true;   // one section open, after a layout pass
                DispatcherTimer.RunOnce(() =>
                {
                    win.Snapshot(png + "-settings-open.png", "settings");
                    Console.WriteLine("smoke ok");
                    life.Shutdown();
                }, TimeSpan.FromSeconds(0.5));
            }, TimeSpan.FromSeconds(1.5));
            return;
        }

        var menu = new NativeMenu();
        void Add(string text, Action a) { var i = new NativeMenuItem(Tx.Tr(text)); i.Click += (_, _) => a(); menu.Add(i); }
        Add("Open", win.ShowNearTray);
        Add("Back to automatic", () => eng.Send("auto"));
        menu.Add(new NativeMenuItemSeparator());
        Add("Exit", () => life.Shutdown());
        win.LanguageChanged += () => { foreach (var i in menu.Items) if (i is NativeMenuItem m && m.Header != null) m.Header = Tx.Retranslate(m.Header); };
        var tray = new TrayIcon { Icon = new WindowIcon(SunIcon.Draw()), ToolTipText = "Auto Brightness", Menu = menu };
        tray.Clicked += (_, _) => { if (win.IsVisible) win.Hide(); else win.ShowNearTray(); };
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });

        int shownLevel = -1;
        eng.Changed += () =>
        {
            var s = eng.S;
            hud.Update(s, s.Set("hud", "0") == "1");
            int level = s.Fresh ? s.Now / 10 : -1;   // redraw the tray gauge in 10 % steps only
            if (s.Fresh && s.Fullscreen) level += 100;  // + movie badge
            if (level != shownLevel) { shownLevel = level; tray.Icon = new WindowIcon(SunIcon.Draw(Math.Max(0, level % 100) / 10.0, level >= 100)); }
            string tip = !s.Fresh ? Tx.Tr("Service not running") : $"{Tx.Tr("Auto Brightness")} {s.Now}% · {s.Smooth:0} lux";
            tray.ToolTipText = tip.Length > 63 ? tip[..63] : tip;
        };
        eng.Start();
        var color = new GpuColor(() => eng.S);   // runs here, not in the engine: the GPU ramp belongs to the desktop session
        color.Start();
        life.Exit += (_, _) => color.Stop();     // ramp and vibrance back to normal
        if (!args.Contains("--tray")) win.ShowNearTray();
    }

    // a realistic engine status for --smoke screenshots
    private static string SampleStatus(string lang) => """
        {"sensor": true, "released": false, "lux": 214.2, "smooth": 214.0, "range": "1/8/100", "now": 56, "target": 56,
         "con_now": 80, "con_target": 80, "contrast_ok": true, "moving": false, "teach": false, "mode": "smart",
         "fullscreen": true, "manual": true, "con_manual": false, "learn_in": 12, "day1_left_h": 18.2, "loo": 2.4, "loo_c": null,
         "samples": [[15.3, 24], [22.5, 27], [35.2, 30], [45.4, 34], [56.6, 36], [75.3, 39], [92.6, 44], [120.0, 48], [148.9, 52], [204.0, 56]],
         "samples_c": [[40, 78], [300, 82]],
         "curve": [[0.1, 5, 79], [1, 5, 79], [3.16, 9, 79], [10, 16, 79], [31.6, 30, 80], [100, 45, 80], [316, 60, 81], [1000, 75, 81], [3162, 90, 82], [10000, 100, 82], [100000, 100, 83]],
         "settings": {"mode": "smart", "speed": "balanced", "min_change": 2, "bri_min": 5, "bri_max": 100, "contrast_learn": 1,
                      "fs_slow": 1, "hud": 0, "sensor_rate": "normal", "lux_scale": 1.0, "lang": "LANG"},
         "t": NOW}
        """.Replace("LANG", lang).Replace("NOW", (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture));
}
