namespace Melotag.Desktop;

using Avalonia;
using Melotag.UI.Platform;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 命令行传入的音频文件/目录，启动后自动加载（也支持"打开方式"）
        UI.App.StartupPaths = args;
        // 指纹解码是平台差异（Windows Media Foundation / Linux GStreamer），必须在 App 装配源之前注入。
        PlatformServices.Fingerprinter = new Audio.DesktopFingerprinter();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<UI.App>()
            .UsePlatformDetect();

        // Linux 用应用自绘标题栏（GNOME 默认标题栏与应用配色割裂）。这是 Avalonia 12 的实验特性，
        // 只在 Linux 下开启，Windows / macOS 仍由系统绘制。
        if (OperatingSystem.IsLinux())
        {
#pragma warning disable AVALONIA_X11_CSD
            builder = builder.With(new Avalonia.X11PlatformOptions { EnableDrawnDecorations = true });
#pragma warning restore AVALONIA_X11_CSD
        }

        return builder.LogToTrace();
    }
}
