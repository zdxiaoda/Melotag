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

public static class PlatformServices
{
    /// <summary>平台能力；桌面默认由 Melotag.Storage.FileSystemPlatformHost 提供。</summary>
    public static IPlatformHost Host { get; set; } = new Storage.FileSystemPlatformHost();

    public static IFilePickerPlatform FilePicker { get; set; } = new StorageProviderFilePicker();

    /// <summary>音频指纹提供方；各平台头在启动时注入（桌面系统解码 + AcoustID.NET，Android MediaCodec + AcoustID.NET）。</summary>
    public static IFingerprinter? Fingerprinter { get; set; }

    /// <summary>Microsoft Store / MSIX 打包版本由商店负责更新，禁用应用内更新检查。</summary>
    public static bool UpdatesDisabledByStore { get; set; }

    /// <summary>系统动画时长缩放（Android 读取系统设置，0 表示关闭动画）；桌面默认 1。</summary>
    public static double AnimationScale { get; set; } = 1;

    /// <summary>平台退出应用入口（Android 用于未保存确认后关闭 Activity）；桌面为 null。</summary>
    public static Action? ExitApp { get; set; }
}
