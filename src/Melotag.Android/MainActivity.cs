using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Melotag.UI.Platform;
using AndroidUri = Android.Net.Uri;
using AndroidXSplashScreen = AndroidX.Core.SplashScreen.SplashScreen;

namespace Melotag.Droid;

[Activity(
    Theme = "@style/MelotagTheme.Starting",
    Icon = "@drawable/Icon",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
                          ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode |
                          ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : AvaloniaMainActivity
{
    private const int PickFilesRequestCode = 0x4D54;
    private const int PickFolderRequestCode = 0x4D55;
    // 首帧迟迟未就绪时最多保留 3 秒启动画面，避免异常情况下一直停在启动页。
    private const int SplashMaxHoldMs = 3000;

    private static TaskCompletionSource<IReadOnlyList<AndroidUri>>? _pickedFiles;
    private static TaskCompletionSource<AndroidUri?>? _pickedFolder;
    private static volatile bool _splashHeld = true;
    private static int _splashTimeoutStarted;

    internal static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;

        // App 在 base.OnCreate 里初始化，文件选择器必须先就位。
        PlatformServices.FilePicker = SafDocumentPicker.Instance;
        PlatformServices.Notifications = new AndroidNotifications(this);
        PlatformServices.ExitApp = ExitApplication;
        PlatformServices.NotifyContentReady = ReleaseSplash;

        // 必须在 base.OnCreate 之前安装：把主题从启动主题切到 postSplashScreenTheme，
        // 并在 Avalonia 首帧绘制前保持系统启动画面。
        var splashScreen = AndroidXSplashScreen.InstallSplashScreen(this);
        splashScreen.SetKeepOnScreenCondition(new SplashKeepCondition());
        EnsureSplashTimeout();

        base.OnCreate(savedInstanceState);
    }

    /// <summary>
    /// 退出应用：仅 FinishAffinity 会保留进程与 Avalonia App 实例，下次打开仍是上次的文件列表；
    /// 这里同时移除任务并结束进程，保证再次启动是全新的会话。
    /// </summary>
    private void ExitApplication()
    {
        // 保存/恢复标签写入文件期间不能杀进程，否则可能截断正在写入的音频文件。
        if (Avalonia.Application.Current is Melotag.UI.App { ViewModel: { IsSaving: true } })
            return;

        try
        {
            if (PlatformServices.Notifications is AndroidNotifications notifications)
                notifications.CancelProgressNotification();
            if (Avalonia.Application.Current is Melotag.UI.App { ViewModel: { } viewModel })
                viewModel.ClearSessionForExit();
        }
        catch
        {
            // 退出路径上的清理失败不影响关闭。
        }

        try { FinishAndRemoveTask(); }
        catch
        {
            try { FinishAffinity(); }
            catch { Finish(); }
        }

        try { Android.OS.Process.KillProcess(Android.OS.Process.MyPid()); }
        catch
        {
            try { Java.Lang.JavaSystem.Exit(0); }
            catch { }
        }
    }

    private static void ReleaseSplash()
    {
        _splashHeld = false;

        // AndroidX 的保持条件在 OnPreDrawListener 里检查；满足条件后如果界面静止、
        // 没有新的绘制帧，就不会再次触发检查，只能等超时。这里主动请求一次重绘，
        // 让启动画面在首屏就绪后立即退出。
        if (Current is not { } activity) return;
        try
        {
            activity.RunOnUiThread(() =>
            {
                try { activity.Window?.DecorView?.Invalidate(); }
                catch { }
            });
        }
        catch
        {
            // 界面已销毁时忽略，超时兜底仍会释放。
        }
    }

    private static void EnsureSplashTimeout()
    {
        if (Interlocked.Exchange(ref _splashTimeoutStarted, 1) != 0) return;
        _ = ReleaseSplashAfterTimeoutAsync();
    }

    private static async Task ReleaseSplashAfterTimeoutAsync()
    {
        try
        {
            await Task.Delay(SplashMaxHoldMs).ConfigureAwait(false);
        }
        catch
        {
            // 忽略取消/平台差异，下面仍释放启动画面。
        }

        ReleaseSplash();
    }

    private sealed class SplashKeepCondition : Java.Lang.Object, AndroidXSplashScreen.IKeepOnScreenCondition
    {
        public bool ShouldKeepOnScreen() => _splashHeld;
    }

    protected override void OnDestroy()
    {
        if (!IsChangingConfigurations)
        {
            _pickedFiles?.TrySetResult([]);
            _pickedFiles = null;
            _pickedFolder?.TrySetResult(null);
            _pickedFolder = null;
        }

        if (ReferenceEquals(Current, this))
        {
            Current = null;
            if (PlatformServices.Notifications is AndroidNotifications notifications)
                notifications.CancelProgressNotification();
            PlatformServices.Notifications = null;
            PlatformServices.ExitApp = null;
            PlatformServices.NotifyContentReady = null;
        }
        base.OnDestroy();
    }

    /// <summary>弹出系统 SAF 选择器，返回用户选中的文档 URI（取消则返回空）。</summary>
    internal Task<IReadOnlyList<AndroidUri>> PickDocumentsAsync()
    {
        if (_pickedFiles is { } pending) return pending.Task;

        var completion = new TaskCompletionSource<IReadOnlyList<AndroidUri>>();
        _pickedFiles = completion;

        try
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("*/*");
            intent.PutExtra(Intent.ExtraAllowMultiple, true);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            StartActivityForResult(intent, PickFilesRequestCode);
        }
        catch (Exception ex)
        {
            _pickedFiles = null;
            completion.SetException(ex);
        }

        return completion.Task;
    }

    /// <summary>弹出 SAF 目录选择器，返回用户选中的目录树 URI（取消则返回 null）。</summary>
    internal Task<AndroidUri?> PickFolderAsync()
    {
        if (_pickedFolder is { } pending) return pending.Task;

        var completion = new TaskCompletionSource<AndroidUri?>();
        _pickedFolder = completion;

        try
        {
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission |
                            ActivityFlags.GrantWriteUriPermission |
                            ActivityFlags.GrantPersistableUriPermission);
            StartActivityForResult(intent, PickFolderRequestCode);
        }
        catch (Exception ex)
        {
            _pickedFolder = null;
            completion.SetException(ex);
        }

        return completion.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode == PickFolderRequestCode)
        {
            var pendingFolder = _pickedFolder;
            _pickedFolder = null;
            if (pendingFolder is null) return;

            var tree = resultCode == Result.Ok ? data?.Data : null;
            if (tree is not null) TryPersist(tree);
            pendingFolder.SetResult(tree);
            return;
        }

        if (requestCode != PickFilesRequestCode) return;

        var completion = _pickedFiles;
        _pickedFiles = null;
        if (completion is null) return;

        var uris = new List<AndroidUri>();
        if (resultCode == Result.Ok && data is not null)
        {
            if (data.Data is { } single) uris.Add(single);

            if (data.ClipData is { } clip)
            {
                for (var i = 0; i < clip.ItemCount; i++)
                    if (clip.GetItemAt(i)?.Uri is { } uri) uris.Add(uri);
            }
        }

        completion.SetResult(uris);
    }

    private void TryPersist(AndroidUri uri)
    {
        try
        {
            ContentResolver!.TakePersistableUriPermission(
                uri,
                ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        }
        catch
        {
            // 只读 provider 不支持读写一起持久化，退化为仅读授权。
            try
            {
                ContentResolver!.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
            }
            catch
            {
                // 少数 provider 不支持持久化授权，忽略即可。
            }
        }
    }
}
