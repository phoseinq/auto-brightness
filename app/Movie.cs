using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Control;

namespace AutoBrightness.App;

/// "Is a movie on?" Fullscreen (Windows' own notification state: busy, D3D fullscreen, presentation), or the app in
/// front is the one making sound (a windowed player or browser). Sound is read from Windows' audio meters, the
/// same way BS1 Cooler does it. Music is not a movie: an app Windows' media controls report as playing music
/// (Spotify, Media Player...) only counts when fullscreen (user, 2026-12-05). Held 15 s, so a pause or VLC's controls
/// flickering fullscreen don't end it.
public static class Movie
{
    private const double HoldS = 15;
    private static DateTime seen = DateTime.MinValue;
    private static GlobalSystemMediaTransportControlsSessionManager? media;

    static Movie() => Task.Run(async () => { try { media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); } catch (Exception) { } });

    public static bool Check()
    {
        bool fs = SHQueryUserNotificationState(out int q) == 0 && q is 2 or 3 or 4;
        if (fs || ForegroundPlays()) seen = DateTime.Now;
        return (DateTime.Now - seen).TotalSeconds < HoldS;
    }

    /// By process name: browsers play sound from a helper process, not the one that owns the window.
    private static bool ForegroundPlays()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint fg);
            if (fg == 0 || fg == Environment.ProcessId) return false;
            string name = Process.GetProcessById((int)fg).ProcessName;
            foreach (uint pid in SoundPids())
                if (pid == fg || Process.GetProcessById((int)pid).ProcessName == name) return !PlaysMusic(name);
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException) { }
        return false;
    }

    /// Windows' media controls say this app is playing music (its session id carries the exe name, e.g. Spotify.exe).
    private static bool PlaysMusic(string process)
    {
        try
        {
            foreach (var s in media?.GetSessions() ?? (System.Collections.Generic.IReadOnlyList<GlobalSystemMediaTransportControlsSession>)Array.Empty<GlobalSystemMediaTransportControlsSession>())
                if (s.SourceAppUserModelId.Contains(process, StringComparison.OrdinalIgnoreCase) && s.GetPlaybackInfo().PlaybackType == MediaPlaybackType.Music)
                    return true;
        }
        catch (Exception) { }   // the session list changed under us
        return false;
    }

    /// Apps (not system sounds) with audio above silence on any active output device.
    private static System.Collections.Generic.IEnumerable<uint> SoundPids()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        en.EnumAudioEndpoints(0 /* render */, 1 /* active */, out var devices);
        devices.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            devices.Item(i, out var dev);
            var iid = typeof(IAudioSessionManager2).GUID;
            dev.Activate(ref iid, 1 /* in-process */, IntPtr.Zero, out var o);
            ((IAudioSessionManager2)o).GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int count);
            for (int k = 0; k < count; k++)
            {
                uint pid = 0;
                try
                {
                    sessions.GetSession(k, out var s);
                    if (s.IsSystemSoundsSession() == 0) continue;   // S_OK = the system sounds session
                    s.GetProcessId(out pid);
                    ((IAudioMeterInformation)s).GetPeakValue(out float peak);
                    if (peak <= 0.001f) pid = 0;
                }
                catch (COMException) { pid = 0; }                     // a session that closed under us
                if (pid != 0) yield return pid;
            }
        }
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    // Core Audio COM interfaces (from BS1 Cooler); unused methods are placeholders that keep the vtable order.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator { void EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices); }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection { void GetCount(out uint count); void Item(uint index, out IMMDevice device); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice { void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object obj); }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2 { void _GetAudioSessionControl(); void _GetSimpleAudioVolume(); void GetSessionEnumerator(out IAudioSessionEnumerator sessions); }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator { void GetCount(out int count); void GetSession(int index, out IAudioSessionControl2 session); }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void _GetState(); void _GetDisplayName(); void _SetDisplayName(); void _GetIconPath(); void _SetIconPath();
        void _GetGroupingParam(); void _SetGroupingParam(); void _RegisterNotification(); void _UnregisterNotification();
        void _GetSessionIdentifier(); void _GetSessionInstanceIdentifier();
        void GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation { void GetPeakValue(out float peak); }
}
