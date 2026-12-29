namespace Melotag.Desktop;

using Avalonia.Labs.Notifications;
using Melotag.UI.Platform;

/// <summary>
/// 桌面系统通知：
/// Windows/macOS 以及 Flatpak/Snap 沙盒通过 Avalonia 官方 Avalonia.Labs.Notifications 发送
/// （Windows 原生 WinRT/COM Toast、Linux Portal D-Bus、macOS UNUserNotificationCenter）；
/// Linux 普通桌面环境优先直连 org.freedesktop.Notifications（GNOME/KDE 原生实现，兼容性最好）。
/// </summary>
internal sealed class DesktopNotifications : IPlatformNotifications
{
    public async Task<bool> ShowAsync(string title, string message,
        PlatformNotificationSeverity severity = PlatformNotificationSeverity.Info)
    {
        if (OperatingSystem.IsLinux() && !IsSandboxedLinux())
        {
            if (await FreedesktopDbusNotifications.TryShowAsync(title, message, severity).ConfigureAwait(false))
                return true;
            // 直连失败时退回 Portal 实现。
        }

        return TryShowViaLabs(title, message, severity);
    }

    internal static NotificationChannel[] CreateChannels() =>
    [
        new(PlatformNotificationChannels.Default, "Melotag", NotificationPriority.Default),
        new(PlatformNotificationChannels.Warning, "Melotag warnings", NotificationPriority.High),
        new(PlatformNotificationChannels.Error, "Melotag errors", NotificationPriority.Max),
    ];

    private static bool TryShowViaLabs(string title, string message, PlatformNotificationSeverity severity)
    {
        var manager = NativeNotificationManager.Current;
        if (manager is null) return false;

        try
        {
            var notification = manager.CreateNotification(CategoryFor(severity));
            if (notification is null) return false;

            notification.Title = title;
            notification.Message = message;
            notification.Tag = $"melotag-{Guid.NewGuid():N}";
            notification.Show();
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsSandboxedLinux() =>
        File.Exists("/.flatpak-info") ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID")) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAP"));

    private static string CategoryFor(PlatformNotificationSeverity severity) => severity switch
    {
        PlatformNotificationSeverity.Error => PlatformNotificationChannels.Error,
        PlatformNotificationSeverity.Warning => PlatformNotificationChannels.Warning,
        _ => PlatformNotificationChannels.Default,
    };
}
