using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;

namespace AutoBrightness.App;

/// What the SYSTEM engine last reported (status.json). Missing fields keep their defaults.
public sealed class Status
{
    public bool Sensor, Released, ContrastOk, Moving, Teach, Fullscreen, Manual, ConManual, Fresh;
    public double Lux, Smooth;
    public string Range = "";
    public string? SensorError;   // "COM3: <reason>" while the sensor port will not open (another program holds it)
    /// Sensor pill text (English key for Tx): a held port is "Busy", not "Not found".
    public string SensorPill => !Fresh ? "Not found" : Sensor ? "Connected" : SensorError != null ? "Busy" : "Not found";
    public int Now, Target, ConNow = 80, ConTarget = 80;
    public string Mode = "smart";
    public int? LearnIn;
    public double Day1LeftH;
    public double? Loo, LooC;
    public List<(double lux, int pct)> Samples = new(), SamplesC = new();
    public List<(double lux, int bri, int con)> Curve = new();
    public Dictionary<string, string> Settings = new();
    public string Set(string key, string dflt) => Settings.TryGetValue(key, out var v) ? v : dflt;
}

/// The app's only link to the engine: reads %ProgramData%\AutoBrightness\status.json, appends commands to cmd\cmd.txt
/// (the only folder a user may write; the engine validates every value). Also reports fullscreen apps, which the
/// SYSTEM engine cannot see from the sign-in session.
public sealed class Engine
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AutoBrightness");
    private static readonly string StatusFile = Path.Combine(Dir, "status.json");
    private static readonly string CmdFile = Path.Combine(Dir, "cmd", "cmd.txt");

    public Status S { get; private set; } = new();
    public event Action? Changed;
    private readonly DispatcherTimer timer;
    private bool? fsSent;
    private DateTime fsAt, movieAt;

    public Engine()
    {
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => Poll();
    }

    public void Start() { Poll(); timer.Start(); }

    public void Send(string line)
    {
        try { File.AppendAllText(CmdFile, line + "\n", Encoding.ASCII); }
        catch { }   // engine renaming the file this instant: the next command still gets through
    }

    private void Poll()
    {
        // movie (fullscreen, or the app in front playing sound): once a second, sent on change and every 10 s.
        // The engine's command is still called "fs".
        if ((DateTime.Now - movieAt).TotalSeconds >= 1)
        {
            movieAt = DateTime.Now;
            bool fs = Movie.Check();
            if (fs != fsSent || (DateTime.Now - fsAt).TotalSeconds > 10) { Send(fs ? "fs on" : "fs off"); fsSent = fs; fsAt = DateTime.Now; }
        }
        try
        {
            using var f = new FileStream(StatusFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var s = Parse(JsonDocument.Parse(f).RootElement);
            S = s;
            Changed?.Invoke();
        }
        catch { }   // being replaced right now, or no engine yet
    }

    public static Status Parse(JsonElement r)
    {
        var s = new Status();
        bool B(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        double D(string k, double d = 0) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : d;
        double? DN(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        string Str(string k, string d) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : d;
        s.Sensor = B("sensor"); s.Released = B("released"); s.ContrastOk = B("contrast_ok"); s.Moving = B("moving");
        s.Teach = B("teach"); s.Fullscreen = B("fullscreen"); s.Manual = B("manual"); s.ConManual = B("con_manual");
        s.Lux = D("lux"); s.Smooth = D("smooth"); s.Range = Str("range", "");
        s.SensorError = r.TryGetProperty("sensor_error", out var se) && se.ValueKind == JsonValueKind.String ? se.GetString() : null;
        s.Now = (int)D("now"); s.Target = (int)D("target"); s.ConNow = (int)D("con_now", 80); s.ConTarget = (int)D("con_target", 80);
        s.Mode = Str("mode", "smart"); s.Day1LeftH = D("day1_left_h"); s.Loo = DN("loo"); s.LooC = DN("loo_c");
        s.LearnIn = DN("learn_in") is double li ? (int)li : null;
        s.Fresh = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - D("t") < 5 && !B("quit");
        if (r.TryGetProperty("samples", out var a)) foreach (var p in a.EnumerateArray()) s.Samples.Add((p[0].GetDouble(), (int)p[1].GetDouble()));
        if (r.TryGetProperty("samples_c", out var c)) foreach (var p in c.EnumerateArray()) s.SamplesC.Add((p[0].GetDouble(), (int)p[1].GetDouble()));
        if (r.TryGetProperty("curve", out var cv)) foreach (var p in cv.EnumerateArray()) s.Curve.Add((p[0].GetDouble(), (int)p[1].GetDouble(), (int)p[2].GetDouble()));
        if (r.TryGetProperty("settings", out var st))
            foreach (var p in st.EnumerateObject())
                s.Settings[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
        return s;
    }
}
