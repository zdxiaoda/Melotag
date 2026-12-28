namespace Melotag.Droid;

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Melotag.UI.Platform;
using AndroidManifest = Android.Manifest;

/// <summary>
/// Android 系统通知：
/// 普通通知与实时进度通知都直接使用 Android 原生 NotificationManager；
/// 批量任务进度在 Android 8+ 使用进度通知，Android 16（API 36）及以上使用
/// Notification.ProgressStyle + Live Update 提升为持续通知。
/// 点击通知统一通过 PendingIntent 打开 MainActivity。
/// </summary>
public sealed class AndroidNotifications : IPlatformNotifications
{
    private const int ProgressNotificationId = 0x4D5401;
    private const int ApiLevel36 = 36;

    private readonly Context _context;
    private bool _channelsReady;

    public AndroidNotifications(Context context)
    {
        _context = context;
        EnsureChannels();
    }

    public Task<bool> ShowAsync(string title, string message,
        PlatformNotificationSeverity severity = PlatformNotificationSeverity.Info)
    {
        try
        {
            if (!HasNotificationPermission()) return Task.FromResult(false);
            EnsureChannels();

            var manager = GetManager();
            if (manager is null) return Task.FromResult(false);

            var category = severity switch
            {
                PlatformNotificationSeverity.Error => PlatformNotificationChannels.Error,
                PlatformNotificationSeverity.Warning => PlatformNotificationChannels.Warning,
                _ => PlatformNotificationChannels.Default,
            };

            var builder = CreateBuilder(category);
            var notification = builder
                .SetContentTitle(title)
                .SetContentText(message)
                .SetSmallIcon(Resource.Drawable.IconNotification)
                .SetAutoCancel(true)
                .SetContentIntent(CreateContentIntent())
                .SetCategory(severity is PlatformNotificationSeverity.Error or PlatformNotificationSeverity.Warning
                    ? Notification.CategoryStatus
                    : Notification.CategoryProgress)
                .Build();

            var id = (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() & 0x7FFFFFFF);
            manager.Notify(id, notification);
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public IPlatformProgressNotification? CreateProgressNotification() => new AndroidProgressNotification(this);

    internal void CancelProgressNotification() => CancelProgress();

    private void EnsureChannels()
    {
        if (_channelsReady || Build.VERSION.SdkInt < BuildVersionCodes.O) return;

        var manager = GetManager();
        if (manager is null) return;

        CreateChannel(manager, PlatformNotificationChannels.Default,
            Resource.String.notification_channel_default, NotificationImportance.Default);
        CreateChannel(manager, PlatformNotificationChannels.Warning,
            Resource.String.notification_channel_warning, NotificationImportance.High);
        CreateChannel(manager, PlatformNotificationChannels.Error,
            Resource.String.notification_channel_error, NotificationImportance.High);
        CreateChannel(manager, PlatformNotificationChannels.Progress,
            Resource.String.notification_channel_progress, NotificationImportance.Low, showBadge: false);
        _channelsReady = true;
    }

    private void CreateChannel(NotificationManager manager, string id, int nameResource,
        NotificationImportance importance, bool showBadge = true)
    {
        var channel = new NotificationChannel(
            id,
            _context.GetString(nameResource) ?? "Melotag",
            importance);
        channel.SetShowBadge(showBadge);
        manager.CreateNotificationChannel(channel);
    }

    private Notification.Builder CreateBuilder(string channelId) =>
        Build.VERSION.SdkInt >= BuildVersionCodes.O
            ? new Notification.Builder(_context, channelId)
            : new Notification.Builder(_context);

    private PendingIntent CreateContentIntent()
    {
        var intent = new Intent(_context, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            _context, 0, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    private void PostProgress(string title, string detail, string secondary,
        int completed, int total, double percent, bool indeterminate)
    {
        if (!HasNotificationPermission()) return;

        EnsureChannels();
        var manager = GetManager();
        if (manager is null) return;

        var builder = CreateBuilder(PlatformNotificationChannels.Progress);
        builder
            .SetContentTitle(title)
            .SetContentText(string.IsNullOrWhiteSpace(detail) ? secondary : detail)
            .SetSubText(secondary)
            .SetSmallIcon(Resource.Drawable.IconNotification)
            .SetContentIntent(CreateContentIntent())
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetAutoCancel(false)
            .SetShowWhen(false);

        var percentInt = (int)Math.Round(Math.Clamp(percent, 0, 100));
        if ((int)Build.VERSION.SdkInt >= ApiLevel36)
        {
            var style = new Notification.ProgressStyle()
                .SetProgress(percentInt)
                .SetProgressIndeterminate(indeterminate)
                .SetStyledByProgress(true);
            builder.SetStyle(style);
            // 与 Notification.Builder#setRequestPromotedOngoing(true) 等价；直接写 extras 兼容当前绑定。
            builder.Extras?.PutBoolean("android.requestPromotedOngoing", true);
            builder.SetShortCriticalText(indeterminate ? null : $"{percentInt}%");
        }
        else
        {
            var max = Math.Max(total, 1);
            builder.SetProgress(max, Math.Clamp(completed, 0, max), indeterminate);
        }

        manager.Notify(ProgressNotificationId, builder.Build());
    }

    private void CancelProgress() => GetManager()?.Cancel(ProgressNotificationId);

    private bool HasNotificationPermission()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu) return true;
        return _context.CheckSelfPermission(AndroidManifest.Permission.PostNotifications!) == Permission.Granted;
    }

    private NotificationManager? GetManager() =>
        _context.GetSystemService(Context.NotificationService) as NotificationManager;

    private sealed class AndroidProgressNotification(AndroidNotifications owner) : IPlatformProgressNotification
    {
        private bool _finished;

        public void Update(string title, string detail, string secondary,
            int completed, int total, double percent, bool indeterminate)
        {
            if (_finished) return;
            try
            {
                owner.PostProgress(title, detail, secondary, completed, total, percent, indeterminate);
            }
            catch
            {
                // 进度通知失败不能影响实际批量任务。
            }
        }

        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            try
            {
                owner.CancelProgress();
            }
            catch
            {
                // 清理失败忽略。
            }
        }

        public void Dispose() => Finish();
    }
}
