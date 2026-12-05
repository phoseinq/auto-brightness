using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace AutoBrightness.App;

/// Win32 bits Avalonia doesn't cover: the real taskbar rectangle and Windows 11 rounded corners.
public static class Desk
{
    [StructLayout(LayoutKind.Sequential)] private struct Rc { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData { public int cbSize; public IntPtr hWnd; public uint msg, edge; public Rc rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref AppBarData d);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

    /// Working area minus the taskbar. Screen.WorkingArea is the whole screen here (auto-hide or a taskbar
    /// that doesn't reserve space), which put the window's bottom buttons under the taskbar.
    public static PixelRect WorkArea(Screen scr)
    {
        var wa = scr.WorkingArea;
        var d = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
        if (SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref d) == IntPtr.Zero) return wa;
        var tb = new PixelRect(d.rc.L, d.rc.T, d.rc.R - d.rc.L, d.rc.B - d.rc.T);
        if (!tb.Intersects(scr.Bounds)) return wa;
        int l = wa.X, t = wa.Y, r = wa.Right, b = wa.Bottom;
        switch (d.edge)
        {
            case 0: l = Math.Max(l, tb.Right); break;
            case 1: t = Math.Max(t, tb.Bottom); break;
            case 2: r = Math.Min(r, tb.X); break;
            default: b = Math.Min(b, tb.Y); break;
        }
        return new PixelRect(l, t, r - l, b - t);
    }

    /// DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND (borderless windows are square otherwise). No-op before Windows 11.
    public static void RoundCorners(Window w)
    {
        if (w.TryGetPlatformHandle()?.Handle is IntPtr h && h != IntPtr.Zero) { int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); }
    }
}
