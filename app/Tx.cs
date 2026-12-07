using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoBrightness.App;

/// English is written in the XAML and code; Persian comes from this table (same approach as BS1 Cooler).
public static class Tx
{
    public static string Lang = "en";

    private static readonly Dictionary<string, string> Fa = new()
    {
        ["Auto Brightness"] = "روشنایی هوشمند",
        ["Sensor not found"] = "سنسور پیدا نشد",
        ["Sensor busy"] = "سنسور مشغول است",
        ["Sensor paused for an upload"] = "سنسور برای آپلود آزاد شده",
        ["Service not running"] = "سرویس اجرا نمی‌شود",
        ["Manual"] = "دستی",
        ["Manual · {0} s"] = "دستی · {0} ث",
        ["Movie"] = "فیلم",
        ["Automatic"] = "خودکار",
        ["Back to automatic"] = "برگشت به خودکار",
        ["This monitor doesn't report contrast."] = "این مانیتور کنتراست را گزارش نمی‌کند.",
        ["Your curve"] = "منحنی تو",
        ["{0} points · ±{1}%"] = "{0} نقطه · خطا {1}%",   // ± flips in RTL
        ["No points yet"] = "هنوز نقطه‌ای نیست",
        ["Teach"] = "آموزش",
        ["Set the sliders, then save."] = "اسلایدرها را تنظیم کن، بعد ذخیره کن.",
        ["Save"] = "ذخیره",
        ["Done"] = "تمام",
        ["Settings"] = "تنظیمات",
        ["Response"] = "واکنش",
        ["Calm"] = "آرام",
        ["Balanced"] = "متعادل",
        ["Fast"] = "سریع",
        ["Smallest change"] = "حداقل تغییر",
        ["Brightness keys"] = "کلیدهای روشنایی",
        ["Brightness range"] = "محدودهٔ روشنایی",
        ["{0} to {1}%"] = "{0} تا {1}%",
        ["Startup & behavior"] = "شروع و رفتار",
        ["Before you sign in"] = "قبل از ورود به ویندوز",
        ["Active"] = "فعال",
        ["Off"] = "خاموش",
        ["Calmer in movies and games"] = "فیلم و بازی آرام‌تر",
        ["Smart colors"] = "رنگ هوشمند",
        ["Movies & colors"] = "فیلم و رنگ",
        ["Night warmth"] = "گرمی رنگ در شب",
        ["Movie brightness"] = "روشنایی فیلم",
        ["Shadow detail"] = "جزئیات سایه",
        ["Highlights"] = "نقاط روشن",
        ["Vibrance"] = "زنده بودن رنگ",
        ["Show brightness bar"] = "نمایش نوار روشنایی",
        ["Start with Windows"] = "اجرا با ویندوز",
        ["Learning"] = "یادگیری",
        ["Learn contrast too"] = "کنتراست هم یاد بگیرد",
        ["Fast learning (first week)"] = "یادگیری سریع (هفته اول)",
        ["{0} h left"] = "{0} ساعت مانده",
        ["{0} d left"] = "{0} روز مانده",
        ["Reset learning"] = "پاک کردن یادگیری",
        ["Reset"] = "پاک کن",
        ["Sure?"] = "مطمئنی؟",
        ["Sensor"] = "سنسور",
        ["Connected"] = "وصل",
        ["Not found"] = "پیدا نشد",
        ["Busy"] = "مشغول",
        ["Read speed"] = "سرعت خواندن",
        ["Saver"] = "کم‌مصرف",
        ["Normal"] = "عادی",
        ["Lux correction"] = "تصحیح لوکس",
        ["Language"] = "زبان",
        ["Open"] = "باز کردن",
        ["Exit"] = "خروج",
        ["lux"] = "لوکس",   // Latin "lux" after a number flips in RTL
    };
    // first wins: two English texts sharing one Persian text must never crash the app (Collisions() reports them)
    private static readonly Dictionary<string, string> En = Fa.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);

    public static string[] Collisions() => Fa.GroupBy(kv => kv.Value).Where(g => g.Count() > 1).Select(g => string.Join(" | ", g.Select(kv => kv.Key))).ToArray();

    public static string Tr(string en, params object[] args)
    {
        string s = Lang == "fa" && Fa.TryGetValue(en, out var fa) ? fa : en;
        return args.Length > 0 ? string.Format(s, args) : s;
    }

    /// A text that may already be in either language (static XAML strings): show it in the current one.
    public static string Retranslate(string text)
    {
        string en = En.TryGetValue(text, out var e) ? e : text;
        return Tr(en);
    }

    public static bool Known(string text) => Fa.ContainsKey(text) || En.ContainsKey(text);
}
