using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoBrightness.App;

/// Sunrise / sunset from a place, computed here (no internet). The place is kept rounded to whole degrees
/// (~100 km) and encrypted with Windows DPAPI for this Windows user (%LocalAppData%\AutoBrightness\place.bin).
public static class Sun
{
    private static readonly string PlaceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoBrightness", "place.bin");

    public static void SavePlace(double lat, double lon)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PlaceFile)!);
        File.WriteAllBytes(PlaceFile, Dpapi(Encoding.ASCII.GetBytes($"{Math.Round(lat):0},{Math.Round(lon):0}"), protect: true));
    }

    public static (double lat, double lon)? LoadPlace()
    {
        try
        {
            var p = Encoding.ASCII.GetString(Dpapi(File.ReadAllBytes(PlaceFile), protect: false)).Split(',');
            return (double.Parse(p[0]), double.Parse(p[1]));
        }
        catch { return null; }   // none set yet, or not readable by this user
    }

    /// No place saved: longitude from the time zone (local clock time follows it), latitude from the Windows
    /// region (the country's centre; 35 if unset). A time zone alone says nothing about latitude, which moves
    /// sunset by more than an hour. Usually within ~30 min of the real sun times.
    public static (double lat, double lon) DefaultPlace()
    {
        double lat = 35, lon = TimeZoneInfo.Local.BaseUtcOffset.TotalHours * 15;
        int geo = GetUserGeoID(16 /* GEOCLASS_NATION */);
        var sb = new StringBuilder(32);
        if (geo != -1 && GetGeoInfo(geo, 2 /* GEO_LATITUDE */, sb, sb.Capacity, 0) > 0
            && double.TryParse(sb.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double la))
            lat = la;
        return (lat, lon);
    }

    [DllImport("kernel32.dll")] private static extern int GetUserGeoID(int geoClass);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetGeoInfoW")] private static extern int GetGeoInfo(int geo, int type, StringBuilder data, int size, ushort lang);

    /// Sunrise and sunset as UTC times for the date's UTC day (NOAA's approximate equations, ~1 min).
    /// Null in polar day or night.
    public static (DateTime rise, DateTime set)? Times(DateTime dayUtc, double lat, double lon)
    {
        double g = 2 * Math.PI / 365 * (dayUtc.DayOfYear - 1);
        double eq = 229.18 * (0.000075 + 0.001868 * Math.Cos(g) - 0.032077 * Math.Sin(g) - 0.014615 * Math.Cos(2 * g) - 0.040849 * Math.Sin(2 * g));
        double decl = 0.006918 - 0.399912 * Math.Cos(g) + 0.070257 * Math.Sin(g) - 0.006758 * Math.Cos(2 * g)
                      + 0.000907 * Math.Sin(2 * g) - 0.002697 * Math.Cos(3 * g) + 0.00148 * Math.Sin(3 * g);
        double la = lat * Math.PI / 180;
        double c = Math.Cos(90.833 * Math.PI / 180) / (Math.Cos(la) * Math.Cos(decl)) - Math.Tan(la) * Math.Tan(decl);
        if (c is < -1 or > 1) return null;
        double ha = Math.Acos(c) * 180 / Math.PI;
        var day = dayUtc.Date;
        return (day.AddMinutes(720 - 4 * (lon + ha) - eq), day.AddMinutes(720 - 4 * (lon - ha) - eq));
    }

    /// 0 by day, 1 at night, eased over an hour centred on sunset and sunrise.
    public static double Night(DateTime nowUtc, double lat, double lon)
    {
        if (Times(nowUtc, lat, lon) is not { } t) return 0;
        double Edge(DateTime e) => Math.Clamp(((nowUtc - e).TotalMinutes + 30) / 60, 0, 1);   // 0 -> 1 across e
        return Math.Clamp(1 - Edge(t.rise) + Edge(t.set), 0, 1);
    }

    // ---- DPAPI ----------------------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptProtectData(ref Blob i, string? d, IntPtr e, IntPtr r, IntPtr p, int f, ref Blob o);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob i, IntPtr d, IntPtr e, IntPtr r, IntPtr p, int f, ref Blob o);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    private static byte[] Dpapi(byte[] data, bool protect)
    {
        var h = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var i = new Blob { Size = data.Length, Data = h.AddrOfPinnedObject() };
            var o = new Blob();
            const int uiForbidden = 1;
            bool ok = protect ? CryptProtectData(ref i, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, ref o)
                              : CryptUnprotectData(ref i, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, ref o);
            if (!ok) throw new IOException("DPAPI " + Marshal.GetLastWin32Error());
            var r = new byte[o.Size];
            Marshal.Copy(o.Data, r, 0, o.Size);
            LocalFree(o.Data);
            return r;
        }
        finally { h.Free(); }
    }
}
