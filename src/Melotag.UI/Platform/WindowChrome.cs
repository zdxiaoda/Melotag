namespace Melotag.UI.Platform;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

/// <summary>
/// 桌面窗口的应用自绘装饰（标题栏、边框、阴影）：主窗口与所有模态子窗口共用
/// <c>MelotagWindowDecorations</c> 主题（见 Assets/WindowDecorations.axaml）。
/// </summary>
internal static class WindowChrome
{
    private const string DefaultThemeKey = "MelotagWindowDecorations";
    private const double TitleBarHeight = 34;

    /// <summary>
    /// 让窗口自行绘制标题栏，返回是否已开启。
    /// themeKey 可指定主窗口的品牌标题栏（MelotagBrandWindowDecorations）。
    /// 目前只在 Linux 启用：GNOME 默认标题栏与应用配色割裂，且 Avalonia 12 的 X11 自绘装饰
    /// 需要 Program 里打开 X11PlatformOptions.EnableDrawnDecorations。
    /// Windows / macOS 仍交给系统绘制，可行性见 docs/dev/Windows自绘标题栏评估.md。
    /// </summary>
    public static bool Apply(Window window, string themeKey = DefaultThemeKey)
    {
        if (!OperatingSystem.IsLinux()) return false;

        if (Application.Current?.TryFindResource(themeKey, out var resource) != true ||
            resource is not ControlTheme theme)
            return false;

        window.WindowDecorations = WindowDecorations.Full;
        window.WindowDecorationsTheme = theme;
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = TitleBarHeight;

        // 标题栏画在客户端之上且不留边距，内容必须让出 WindowDecorationMargin。
        window.Bind(Window.PaddingProperty, window.GetObservable(Window.WindowDecorationMarginProperty));
        return true;
    }
}
