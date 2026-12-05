using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace AutoBrightness.App;

/// Picture color through the graphics card (smooth, unlike the monitor's own steps):
///  - warmer at night: the GPU gamma ramp, 6500 K by day -> night_k (4500 K) after sunset, eased over an hour (half in movies)
///  - movie, OLED-like (user, 2026-12-05): blacks stay black, shadow detail lifted by the room light (so night
///    scenes show in daylight), highlights get punch, NVIDIA Digital Vibrance +movie_vib (15 of 63) over the user's own.
///    Checked on a real frame with the same curve: see Curve().
/// Everything is put back when the app exits or the "color" setting is off.
public sealed class GpuColor
{
    public const double LiftFromLux = 30, LiftFullLux = 300;   // the rest are settings (night_k, movie_*)

    private readonly Func<Status> status;
    private readonly DispatcherTimer timer;
    private double kNow = 6500, liftNow, punchNow;
    private int vibNow, vibBase, vibTick;
    private readonly (double lat, double lon)? place;
    private string? applied;

    private static readonly string VibFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoBrightness", "vibrance-base.txt");

    public GpuColor(Func<Status> status)
    {
        this.status = status;
        Nv.Init();
        // a vibrance we raised and never put back (crash): that file holds the user's own value
        vibNow = Nv.Get() ?? 0;
        vibBase = File.Exists(VibFile) && int.TryParse(File.ReadAllText(VibFile), out int v) ? v : vibNow;
        place = Sun.LoadPlace() ?? Sun.DefaultPlace();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };   // a reset ramp is back within 0.1 s
        timer.Tick += (_, _) => Tick();
    }

    public void Start() => timer.Start();

    /// Installer / uninstaller: the app was killed (no Stop), so put the GPU back from here.
    public static void Reset()
    {
        Nv.Init();
        Ramp.Set(6500, 0, 0);
        if (File.Exists(VibFile) && int.TryParse(File.ReadAllText(VibFile), out int v)) Nv.Set(v);
        try { File.Delete(VibFile); } catch { }
    }

    public void Stop()
    {
        timer.Stop();
        Ramp.Set(6500, 0, 0);
        Nv.Set(vibBase);
        try { File.Delete(VibFile); } catch { }
    }

    private void Tick()
    {
        var s = status();
        bool on = s.Fresh && s.Set("color", "1") == "1", movie = on && s.Fullscreen;
        double night = on && place is { } p ? Sun.Night(DateTime.UtcNow, p.lat, p.lon) : 0;
        int I(string key, int d) => int.TryParse(s.Set(key, d.ToString()), out int v) ? v : d;
        double nightK = I("night_k", 4500), maxLift = I("movie_lift", 20) / 100.0, punch = I("movie_punch", 30) / 100.0;
        double kWant = 6500 - (6500 - nightK) * night * (movie ? 0.5 : 1);
        double liftWant = movie ? maxLift * Math.Clamp(Math.Log10(Math.Max(s.Smooth, 1) / LiftFromLux) / Math.Log10(LiftFullLux / LiftFromLux), 0, 1) : 0;
        int vibWant = movie ? Math.Min(63, vibBase + I("movie_vib", 15)) : vibBase;

        if (vibNow == vibBase && vibWant == vibBase && Nv.Get() is int real) vibBase = vibWant = vibNow = real;   // user's NVIDIA app changes
        // ease toward the targets: ~2.5 s for a movie starting, the night shift is already an hour long
        kNow = applied == null ? kWant : kNow + Math.Clamp(kWant - kNow, -16, 16);   // at start: straight to it, no white-to-warm fade
        liftNow += Math.Clamp(liftWant - liftNow, -0.008, 0.008);
        punchNow += Math.Clamp((movie ? punch : 0) - punchNow, -0.012, 0.012);
        if (vibNow != vibWant && ++vibTick % 3 == 0)                 // one level per 0.3 s, as before
        {
            if (vibNow == vibBase) File.WriteAllText(VibFile, vibBase.ToString());
            vibNow += Math.Sign(vibWant - vibNow);
            Nv.Set(vibNow);
            if (vibNow == vibBase) try { File.Delete(VibFile); } catch { }
        }
        string key = $"{kNow:0}/{liftNow:0.000}/{punchNow:0.00}";
        // Windows resets the ramp when the screen wakes from idle (and on display changes): checked every tick and
        // put back at once. Re-applying only every 10 s showed as a flash of white and back when the mouse moved
        // after a while (user, 2026-12-05).
        if (key != applied || !Ramp.IsSet())
        {
            if (key == applied) Log("color table reset by Windows, put back");
            Ramp.Set(kNow, liftNow, punchNow);
            applied = key;
        }
    }

    /// Blackbody white point (Tanner Helland's fit), as gains relative to 6500 K.
    public static (double r, double g, double b) Gains(double k)
    {
        static (double, double, double) Rgb(double t)
        {
            t /= 100;
            double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
            double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            return (r, g, b);
        }
        var (r0, g0, b0) = Rgb(6500);
        var (r1, g1, b1) = Rgb(k);
        return (Math.Min(1, r1 / r0), Math.Min(1, g1 / g0), Math.Min(1, b1 / b0));
    }

    /// Movie tone curve, 0..1 -> 0..1. The plain power lift (x ^ (1 - lift)) greyed the blacks (a frame's 6 % black
    /// pixels all went grey); here the first ~8 % fade into the lift, so black stays black on an IPS panel, and
    /// above the midtones a gentle S brightens highlights (0.75 -> 0.82 at punch 0.3) while mid and white stay put.
    public static double Curve(double x, double lift, double punch)
    {
        double t = Math.Clamp(x / 0.08, 0, 1), toe = t * t * (3 - 2 * t);
        double y = x + (Math.Pow(x, 1 - lift) - x) * toe;
        y += punch * Math.Max(0, y - 0.5) * (1 - y) * 2;
        return Math.Clamp(y, 0, 1);
    }

    private static readonly string LogFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoBrightness", "app.log");

    private static void Log(string text)
    {
        try { File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}\n"); } catch { }
    }

    /// The GPU gamma ramp of every screen: white point gains times the movie tone curve.
    public static class Ramp
    {
        private static ushort[]? last;

        /// Every screen still has the ramp we set (a few points compared, Windows rounds nothing here).
        public static bool IsSet()
        {
            if (last == null) return false;
            var now = new ushort[768];
            foreach (var name in Screens())
            {
                IntPtr dc = CreateDC(null, name, null, IntPtr.Zero);
                bool ok = dc != IntPtr.Zero && GetDeviceGammaRamp(dc, now);
                DeleteDC(dc);
                if (!ok) continue;
                foreach (int i in new[] { 64, 128, 255, 384, 511, 640, 767 })
                    if (Math.Abs(now[i] - last[i]) > 256) return false;
            }
            return true;
        }

        public static bool Set(double k, double lift, double punch)
        {
            var (gr, gg, gb) = Gains(k);
            var ramp = new ushort[768];
            for (int i = 0; i < 256; i++)
            {
                double v = Curve(i / 255.0, lift, punch);
                ramp[i] = (ushort)Math.Round(v * gr * 65535);
                ramp[256 + i] = (ushort)Math.Round(v * gg * 65535);
                ramp[512 + i] = (ushort)Math.Round(v * gb * 65535);
            }
            last = ramp;
            bool all = true;
            foreach (var name in Screens())
            {
                IntPtr dc = CreateDC(null, name, null, IntPtr.Zero);
                all &= dc != IntPtr.Zero && SetDeviceGammaRamp(dc, ramp);
                DeleteDC(dc);
            }
            return all;
        }

        private static System.Collections.Generic.IEnumerable<string> Screens()
        {
            var d = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref d, 0); i++, d.cb = Marshal.SizeOf<DisplayDevice>())
                if ((d.StateFlags & 1) != 0) yield return d.DeviceName;   // attached to the desktop
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? dev, uint i, ref DisplayDevice d, uint f);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string? drv, string dev, string? o, IntPtr m);
        [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
        [DllImport("gdi32.dll")] private static extern bool GetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    }

    /// NVIDIA Digital Vibrance (NVAPI, by function id as nvapi64.dll exports only the lookup). 0..63, 0 = driver
    /// default. Every NVIDIA-driven display gets the same level. No NVIDIA card: all calls do nothing.
    private static class Nv
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface")] private static extern IntPtr Q(uint id);
        private delegate int InitFn();
        private delegate int EnumFn(int i, out IntPtr h);
        [StructLayout(LayoutKind.Sequential)] private struct Dvc { public uint Ver; public int Cur, Min, Max; }
        private delegate int GetFn(IntPtr h, uint output, ref Dvc d);
        private delegate int SetFn(IntPtr h, uint output, int level);
        private static EnumFn? en;
        private static GetFn? get;
        private static SetFn? set;

        private static T? F<T>(uint id) where T : Delegate => Q(id) is var p && p != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

        public static void Init()
        {
            try
            {
                if (F<InitFn>(0x0150E828)?.Invoke() != 0) return;
                en = F<EnumFn>(0x9ABDD40D); get = F<GetFn>(0x4085DE45); set = F<SetFn>(0x172409B4);
            }
            catch (DllNotFoundException) { }
        }

        private static System.Collections.Generic.IEnumerable<IntPtr> Displays()
        {
            for (int i = 0; en != null && i < 8 && en(i, out IntPtr h) == 0; i++) yield return h;
        }

        public static int? Get()
        {
            foreach (var h in Displays())
            {
                var d = new Dvc { Ver = (uint)(Marshal.SizeOf<Dvc>() | (1 << 16)) };
                if (get != null && get(h, 0, ref d) == 0) return d.Cur;
            }
            return null;
        }

        public static void Set(int level)
        {
            foreach (var h in Displays()) set?.Invoke(h, 0, Math.Clamp(level, 0, 63));
        }
    }
}
