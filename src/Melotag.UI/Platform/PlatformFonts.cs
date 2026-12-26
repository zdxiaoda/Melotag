namespace Melotag.UI.Platform;

using Avalonia.Media;

/// <summary>
/// 界面字体：按平台与界面语言挑系统自带、显示效果最好的字体，不随包分发任何字体文件。
/// 家族名按「首选 → 备选」排列，找不到时由 Avalonia 继续往后找，最终回落到平台默认字体。
/// 品牌名用的是另一套随包子集字体（见 App.axaml 的 BrandFont），这里只管正文。
/// </summary>
public static class PlatformFonts
{
    private sealed record CjkFonts(string Windows, string Android, string Linux);

    private static readonly CjkFonts Simplified = new(
        Windows: "Microsoft YaHei UI, Microsoft YaHei, Segoe UI",
        Android: "Noto Sans CJK SC, Noto Sans SC, Roboto",
        Linux: "Noto Sans CJK SC, Source Han Sans SC, WenQuanYi Micro Hei, Noto Sans");

    private static readonly CjkFonts Traditional = new(
        Windows: "Microsoft JhengHei UI, Microsoft JhengHei, Segoe UI",
        Android: "Noto Sans CJK TC, Noto Sans TC, Roboto",
        Linux: "Noto Sans CJK TC, Source Han Sans TC, WenQuanYi Micro Hei, Noto Sans");

    private static readonly CjkFonts Japanese = new(
        Windows: "Yu Gothic UI, Yu Gothic, Meiryo, Segoe UI",
        Android: "Noto Sans CJK JP, Noto Sans JP, Roboto",
        Linux: "Noto Sans CJK JP, Source Han Sans JP, VL Gothic, Noto Sans");

    private const string WindowsLatin = "Segoe UI";
    private const string AndroidLatin = "Roboto";
    private const string LinuxLatin = "Noto Sans, DejaVu Sans";

    private const string WindowsMono = "Consolas, Cascadia Mono, monospace";
    private const string AndroidMono = "Droid Sans Mono, Noto Sans Mono, monospace";
    private const string LinuxMono = "DejaVu Sans Mono, Noto Sans Mono, WenQuanYi Mono, monospace";

    /// <summary>language 取 Localizer 的语言代码（zh-Hans / zh-Hant / ja / en）。</summary>
    public static FontFamily For(string language) => new(Names(language));

    /// <summary>
    /// 等宽字体，歌词编辑器的时间列对齐依赖它；不随语言切换。
    /// 家族名里带 CJK 等宽备选，找不到时由 Avalonia 继续回落到平台默认等宽字体。
    /// </summary>
    public static FontFamily Mono() => new(
        OperatingSystem.IsWindows() ? WindowsMono :
        OperatingSystem.IsAndroid() ? AndroidMono :
        LinuxMono);

    private static string Names(string language)
    {
        var cjk = language switch
        {
            "zh-Hant" => Traditional,
            "ja" => Japanese,
            "zh-Hans" => Simplified,
            _ => null,
        };

        if (OperatingSystem.IsWindows()) return cjk?.Windows ?? WindowsLatin;
        if (OperatingSystem.IsAndroid()) return cjk?.Android ?? AndroidLatin;

        return cjk?.Linux ?? LinuxLatin;
    }
}
