namespace Melotag.Droid;

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using Melotag.UI.Platform;
using AndroidManifest = Android.Manifest;

/// <summary>
/// Android 系统通知：
/// 普通通知与实时进度通知统一使用 AndroidX NotificationCompat / NotificationManagerCompat；
/// 批量任务进度在 Android 8+ 使用进度通知，Android 16（API 36）及以上通过
/// NotificationCompat.ProgressStyle + RequestPromotedOngoing 请求 Live Update 提升。
/// </summary>
public sealed class AndroidNotifications : IPlatformNotifications
{
    private const int ProgressNotificationId = 0x4D5401;
    private const int NotificationPermissionRequestCode = 0x4D56;

    private readonly Context _context;
    private bool _channelsReady;
    private bool _permissionRequested;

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
            if (!HasNotificationPermission())
            {
                RequestPermission();
                return Task.FromResult(false);
            }

            EnsureChannels();
            var category = severity switch
            {
                PlatformNotificationSeverity.Error => PlatformNotificationChannels.Error,
                PlatformNotificationSeverity.Warning => PlatformNotificationChannels.Warning,
                _ => PlatformNotificationChannels.Default,
            };

            var builder = new NotificationCompat.Builder(_context, category)
                .SetContentTitle(title)
                .SetContentText(message)
                .SetSmallIcon(Resource.Drawable.IconNotification)
                .SetAutoCancel(true)
                .SetContentIntent(CreateContentIntent())
                .SetCategory(NotificationCompat.CategoryStatus!)
                .SetPriority(severity is PlatformNotificationSeverity.Error or PlatformNotificationSeverity.Warning
                    ? NotificationCompat.PriorityHigh
                    : NotificationCompat.PriorityDefault);

            var id = (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() & 0x7FFFFFFF);
            NotificationManagerCompat.From(_context).Notify(id, builder.Build());
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public IPlatformProgressNotification? CreateProgressNotification() => new AndroidProgressNotification(this);

    public void RequestPermission()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.Tiramisu) return;
        if (HasNotificationPermission()) return;
        if (_permissionRequested) return;
        if (_context is not Activity activity) return;

        _permissionRequested = true;
        activity.RequestPermissions(
            new[] { AndroidManifest.Permission.PostNotifications! },
            NotificationPermissionRequestCode);
    }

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

    private PendingIntent CreateContentIntent()
    {
        var intent = new Intent(_context, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            _context, 0, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    private void PostProgress(string title, string detail, string secondary,
        int completed, int total, double percent, bool indeterminate)
    {
        if (!HasNotificationPermission())
        {
            RequestPermission();
            return;
        }

        EnsureChannels();
        var percentInt = (int)Math.Round(Math.Clamp(percent, 0, 100));
        var builder = new NotificationCompat.Builder(_context, PlatformNotificationChannels.Progress)
            .SetContentTitle(title)
            .SetContentText(string.IsNullOrWhiteSpace(detail) ? secondary : detail)
            .SetSubText(secondary)
            .SetSmallIcon(Resource.Drawable.IconNotification)
            .SetContentIntent(CreateContentIntent())
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetAutoCancel(false)
            .SetShowWhen(false)
            .SetCategory(NotificationCompat.CategoryProgress!)
            .SetPriority(NotificationCompat.PriorityLow);

        var style = new NotificationCompat.ProgressStyle()
            .SetProgress(percentInt)
            .SetProgressIndeterminate(indeterminate)
            .SetStyledByProgress(true);
        builder
            .SetStyle(style)
            .SetRequestPromotedOngoing(true)
            .SetShortCriticalText(indeterminate ? null : $"{percentInt}%");

        NotificationManagerCompat.From(_context).Notify(ProgressNotificationId, builder.Build());
    }

    private void CancelProgress() =>
        NotificationManagerCompat.From(_context).Cancel(ProgressNotificationId);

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
