// AutoBrightness service: keeps autobright.py running as SYSTEM inside the active console session (the
// sign-in screen included), so the monitor follows the room light and the Fn keys work before anyone signs in.
// A logon task would only start after sign-in; a plain SYSTEM process in session 0 sees no monitors.
//
// Every 3 s: if the engine is not running in the current console session (boot, sign-out, crash), start it
// there with a copy of this service's SYSTEM token. Only files under its own folder in Program Files are run
// (admin-only write), never anything a user can modify.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

public class AutoBrightnessService : ServiceBase
{
    const uint NoSession = 0xFFFFFFFF;
    readonly ManualResetEvent stopping = new ManualResetEvent(false);
    IntPtr proc = IntPtr.Zero;
    uint procSession = NoSession;
    int fastFails;

    static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
    static string LogFile
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"AutoBrightness\service.log"); }
    }

    public static void Main() { ServiceBase.Run(new AutoBrightnessService()); }

    public AutoBrightnessService() { ServiceName = "AutoBrightness"; CanStop = true; CanShutdown = true; }

    protected override void OnStart(string[] args) { new Thread(Loop) { IsBackground = true }.Start(); }
    protected override void OnStop() { stopping.Set(); Kill(); }
    protected override void OnShutdown() { OnStop(); }

    void Loop()
    {
        Log("service started");
        DateTime started = DateTime.MinValue;
        while (!stopping.WaitOne(3000))
        {
            try
            {
                uint sid = WTSGetActiveConsoleSessionId();
                bool alive = proc != IntPtr.Zero && WaitForSingleObject(proc, 0) == 0x102;   // WAIT_TIMEOUT
                if (alive && sid == procSession) continue;
                if (proc != IntPtr.Zero && !alive)
                {
                    uint code; GetExitCodeProcess(proc, out code);
                    Log("engine exited, code " + code);
                    // crash loop guard: died within 20 s of starting -> wait longer each time (max ~1 min)
                    fastFails = (DateTime.Now - started).TotalSeconds < 20 ? Math.Min(fastFails + 1, 20) : 0;
                    if (fastFails > 0 && stopping.WaitOne(fastFails * 3000)) break;
                }
                Kill();
                if (sid == NoSession) continue;
                if (Launch(sid)) started = DateTime.Now;
            }
            catch (Exception e) { Log("loop: " + e.Message); }
        }
        Log("service stopping");
    }

    void Kill()
    {
        if (proc == IntPtr.Zero) return;
        TerminateProcess(proc, 0);
        CloseHandle(proc);
        proc = IntPtr.Zero;
        procSession = NoSession;
    }

    bool Launch(uint sid)
    {
        IntPtr tok = IntPtr.Zero, dup = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out tok)) return Fail("OpenProcessToken");
            if (!DuplicateTokenEx(tok, 0x02000000, IntPtr.Zero, 2, 1, out dup)) return Fail("DuplicateTokenEx");
            if (!SetTokenInformation(dup, 12, ref sid, 4)) return Fail("SetTokenInformation(session)");
            string py = Path.Combine(Dir, @"python\python3.exe");
            string app = Path.Combine(Dir, @"app\autobright.py");
            string cmd = "\"" + py + "\" -I \"" + app + "\" --log";
            var si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(si);
            si.lpDesktop = @"winsta0\default";
            PROCESS_INFORMATION pi;
            if (!CreateProcessAsUser(dup, null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /*CREATE_NO_WINDOW*/,
                                     IntPtr.Zero, Path.Combine(Dir, "app"), ref si, out pi))
                return Fail("CreateProcessAsUser");
            CloseHandle(pi.hThread);
            proc = pi.hProcess;
            procSession = sid;
            Log("engine started in session " + sid + ", pid " + pi.dwProcessId);
            return true;
        }
        finally
        {
            if (tok != IntPtr.Zero) CloseHandle(tok);
            if (dup != IntPtr.Zero) CloseHandle(dup);
        }
    }

    static bool Fail(string what) { Log(what + " failed, error " + Marshal.GetLastWin32Error()); return false; }

    static void Log(string msg)
    {
        try { File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + msg + Environment.NewLine); }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr tok);
    [DllImport("advapi32", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr tok, uint access, IntPtr attrs, int level, int type, out IntPtr dup);
    [DllImport("advapi32", SetLastError = true)]
    static extern bool SetTokenInformation(IntPtr tok, int cls, ref uint value, int len);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr tok, string app, string cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
}
