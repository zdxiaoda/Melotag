namespace Melotag.UI.Platform;

using Avalonia.Controls;
using Avalonia.Platform;

/// <summary>
/// 按屏幕工作区限制窗口的逻辑尺寸。
/// 高缩放下逻辑分辨率会明显小于 XAML 的默认 DIP 尺寸（2K 16:10 屏 200% 只有约 1280×752），
/// 固定尺寸的窗口会超出屏幕。
/// </summary>
internal static class WindowSizing
{
    /// <summary>窗口外框与工作区边缘之间预留的余量（DIP）。</summary>
    private const double EdgeMargin = 24;

    public static void FitToScreen(Window window, Screen? screen)
    {
        if (screen is null) return;

        var scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var maxWidth = screen.WorkingArea.Width / scale - EdgeMargin * 2;
        var maxHeight = screen.WorkingArea.Height / scale - EdgeMargin * 2;
        if (maxWidth <= 0 || maxHeight <= 0) return;

        var width = double.IsFinite(window.Width) ? Math.Min(window.Width, maxWidth) : maxWidth;
        var height = double.IsFinite(window.Height) ? Math.Min(window.Height, maxHeight) : maxHeight;

        window.Width = width;
        window.Height = height;

        // 屏幕本身小于最小尺寸时允许继续缩小，避免 MinWidth/MinHeight 把窗口顶出屏幕。
        window.MinWidth = Math.Min(window.MinWidth, width);
        window.MinHeight = Math.Min(window.MinHeight, height);
    }
}
