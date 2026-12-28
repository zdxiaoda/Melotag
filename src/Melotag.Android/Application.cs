using Android.App;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Avalonia.Labs.Notifications;
using Melotag.UI.Platform;
using LabsNotificationChannel = Avalonia.Labs.Notifications.NotificationChannel;

namespace Melotag.Droid;

[Application]
public class MelotagAndroidApplication : AvaloniaAndroidApplication<Melotag.UI.App>
{
    protected MelotagAndroidApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
        // 数据目录必须在 App 读取 settings.json / 打开 history.db 之前确定。
        PlatformServices.Host = new AndroidPlatformHost(this);

        // 跟随系统「动画时长」设置（设为关闭时应用内动效直接落到终态）。
        try
        {
            PlatformServices.AnimationScale = Settings.Global.GetFloat(
                ContentResolver!, Settings.Global.AnimatorDurationScale, 1f);
        }
        catch
        {
            PlatformServices.AnimationScale = 1;
        }

        // 指纹：MediaCodec 平台解码 + AcoustID.NET 纯托管指纹计算，无二进制依赖。
        PlatformServices.Fingerprinter = new Audio.AndroidFingerprinter(this);

        // 清理过期的 SAF 私有缓存（后台执行，避免启动时在主线程递归扫描大目录）。
        _ = Task.Run(() => SafCache.CleanupOld(this, TimeSpan.FromDays(7)));
    }

    public override void OnCreate()
    {
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder)
            .WithAppNotifications(this, new AppNotificationOptions
            {
                Channels =
                [
                    new LabsNotificationChannel(
                        PlatformNotificationChannels.Default,
                        GetString(Resource.String.notification_channel_default) ?? "Melotag",
                        Avalonia.Labs.Notifications.NotificationPriority.Default),
                    new LabsNotificationChannel(
                        PlatformNotificationChannels.Warning,
                        GetString(Resource.String.notification_channel_warning) ?? "Melotag",
                        Avalonia.Labs.Notifications.NotificationPriority.High),
                    new LabsNotificationChannel(
                        PlatformNotificationChannels.Error,
                        GetString(Resource.String.notification_channel_error) ?? "Melotag",
                        Avalonia.Labs.Notifications.NotificationPriority.High),
                    new LabsNotificationChannel(
                        PlatformNotificationChannels.Progress,
                        GetString(Resource.String.notification_channel_progress) ?? "Melotag",
                        Avalonia.Labs.Notifications.NotificationPriority.Low),
                ],
            });
}
