namespace Melotag.UI.Platform;

using Avalonia.Controls;
using Melotag.Core.Abstractions;

/// <summary>平台文件选择。桌面走 Avalonia StorageProvider；Android 走 SAF。</summary>
public interface IFilePickerPlatform
{
    /// <summary>Android 的 SAF 目录选择不保证可递归枚举，视平台而定。</summary>
    bool SupportsFolderPick { get; }

    Task<IReadOnlyList<IFileHandle>> PickFilesAsync(TopLevel top);

    Task<IReadOnlyList<IFileHandle>> PickFolderAsync(TopLevel top, Func<string, bool>? filter = null);
}

public enum PlatformNotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>各平台通知渠道 ID；桌面通过 Avalonia.Labs.Notifications 注册，Android 直接创建 NotificationChannel。</summary>
public static class PlatformNotificationChannels
{
    public const string Default = "melotag_default";
    public const string Warning = "melotag_warning";
    public const string Error = "melotag_error";
    public const string Progress = "melotag_progress";
}

/// <summary>系统通知里的进行中任务（Android 8+ 进度通知 / Android 16 Live Update）。</summary>
public interface IPlatformProgressNotification : IDisposable
{
    void Update(string title, string detail, string secondary,
        int completed, int total, double percent, bool indeterminate);

    void Finish();
}

/// <summary>系统通知能力；由各平台头在启动时注入，未注入时通知静默降级。</summary>
public interface IPlatformNotifications
{
    Task<bool> ShowAsync(string title, string message,
        PlatformNotificationSeverity severity = PlatformNotificationSeverity.Info);

    IPlatformProgressNotification? CreateProgressNotification() => null;

    /// <summary>在合适的上下文（首次发送或用户打开通知开关）请求系统通知权限；桌面平台默认无需请求。</summary>
    void RequestPermission() { }
}

public static class PlatformServices
{
    /// <summary>平台能力；桌面默认由 Melotag.Storage.FileSystemPlatformHost 提供。</summary>
    public static IPlatformHost Host { get; set; } = new Storage.FileSystemPlatformHost();

    /// <summary>系统通知；各平台头在启动时注入，未注入时通知静默降级。</summary>
    public static IPlatformNotifications? Notifications { get; set; }

    public static IFilePickerPlatform FilePicker { get; set; } = new StorageProviderFilePicker();

    /// <summary>音频指纹提供方；各平台头在启动时注入（桌面系统解码 + AcoustID.NET，Android MediaCodec + AcoustID.NET）。</summary>
    public static IFingerprinter? Fingerprinter { get; set; }

    /// <summary>Microsoft Store / MSIX 打包版本由商店负责更新，禁用应用内更新检查。</summary>
    public static bool UpdatesDisabledByStore { get; set; }

    /// <summary>系统动画时长缩放（Android 读取系统设置，0 表示关闭动画）；桌面默认 1。</summary>
    public static double AnimationScale { get; set; } = 1;

    /// <summary>平台退出应用入口（Android 用于未保存确认后关闭 Activity）；桌面为 null。</summary>
    public static Action? ExitApp { get; set; }

    /// <summary>
    /// 把界面主题偏好同步给平台（true 深色、false 浅色、null 跟随系统）。
    /// Android 用来设置应用级夜间模式，让系统启动画面和状态栏在启动前就匹配应用主题。
    /// </summary>
    public static Action<bool?>? ApplySystemTheme { get; set; }

    /// <summary>首屏内容已就绪（Android 用于释放系统启动画面）；桌面为 null。</summary>
    public static Action? NotifyContentReady { get; set; }
}
