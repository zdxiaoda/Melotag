using Android.App;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using AndroidX.AppCompat.App;
using Avalonia;
using Avalonia.Android;
using Melotag.UI.Platform;

namespace Melotag.Droid;

[Application]
public class MelotagAndroidApplication : AvaloniaAndroidApplication<Melotag.UI.App>
{
    protected MelotagAndroidApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
        // 数据目录必须在 App 读取 settings.json / 打开 history.db 之前确定。
        PlatformServices.Host = new AndroidPlatformHost(this);

        // 让 Android 的夜间模式/系统启动画面跟随应用内的明暗主题设置。
        PlatformServices.ApplySystemTheme = ApplySystemTheme;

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

    /// <summary>
    /// 同步应用明暗主题偏好：API 31+ 交给系统持久化的应用级夜间模式（系统启动画面也会使用它），
    /// 低版本走 AppCompatDelegate；低版本的系统启动窗口仍只能跟随系统夜间模式，这是平台限制。
    /// </summary>
    private void ApplySystemTheme(bool? dark)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var manager = UiModeManager.FromContext(this);
                if (manager is null) return;

                var mode = dark switch
                {
                    true => UiNightMode.Yes,
                    false => UiNightMode.No,
                    // AOSP 对应用级夜间模式把 AUTO/CUSTOM 映射为 UI_MODE_NIGHT_UNDEFINED，即跟随系统。
                    _ => UiNightMode.Auto,
                };
                manager.SetApplicationNightMode((int)mode);
            }
            else
            {
                AppCompatDelegate.DefaultNightMode = dark switch
                {
                    true => AppCompatDelegate.ModeNightYes,
                    false => AppCompatDelegate.ModeNightNo,
                    _ => AppCompatDelegate.ModeNightFollowSystem,
                };
            }
        }
        catch
        {
            // 主题同步只影响启动画面与系统栏观感，失败不能阻断应用启动。
        }
    }
}
