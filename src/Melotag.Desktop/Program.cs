namespace Melotag.Desktop;

using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Labs.Notifications;
using Melotag.UI.Platform;

internal static class Program
{
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, StringBuilder? packageFullName);

    [STAThread]
    public static void Main(string[] args)
    {
        // 命令行传入的音频文件/目录，启动后自动加载（也支持"打开方式"）
        UI.App.StartupPaths = args;
        // 指纹解码是平台差异（Windows Media Foundation / Linux GStreamer），必须在 App 装配源之前注入。
        PlatformServices.Fingerprinter = new Audio.DesktopFingerprinter();
        PlatformServices.Notifications = new DesktopNotifications();
        PlatformServices.UpdatesDisabledByStore = IsPackagedWindowsApp();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static bool IsPackagedWindowsApp()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            uint length = 0;
            var result = GetCurrentPackageFullName(ref length, null);
            return result is ErrorInsufficientBuffer or 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ResolveLinuxDesktopAppId()
    {
        if (!OperatingSystem.IsLinux() || DesktopNotifications.IsSandboxedLinux())
            return "io.melotag.app";

        var directories = new[]
        {
            "/usr/share/applications",
            "/usr/local/share/applications",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications"),
        };
        foreach (var id in new[] { "melotag", "melotag-standalone" })
        {
            if (directories.Any(dir => File.Exists(Path.Combine(dir, id + ".desktop"))))
                return id;
        }

        return "melotag";
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<UI.App>()
            .UsePlatformDetect()
            .WithAppNotifications(new AppNotificationOptions
            {
                AppName = "Melotag",
                AppUserModelId = "io.melotag.app",
                AppId = ResolveLinuxDesktopAppId(),
                Channels = DesktopNotifications.CreateChannels(),
            });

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
