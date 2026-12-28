namespace Melotag.UI.Platform;

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;

/// <summary>
/// 全局动效参数与工具：采用 Android / Material 的 fast-out-slow-in 运动曲线与时长，
/// 并按平台注入的动画缩放（Android 系统「动画时长」设置）等比调整；关闭系统动画时直接落到终态。
/// </summary>
public static class AppMotion
{
    /// <summary>Android 标准曲线 fast_out_slow_in：cubic-bezier(0.4, 0, 0.2, 1)。</summary>
    public static readonly Easing Standard = new SplineEasing(0.4, 0, 0.2, 1);
    public static readonly Easing Decelerate = new SplineEasing(0, 0, 0.2, 1);
    public static readonly Easing Accelerate = new SplineEasing(0.4, 0, 1, 1);

    private static double Scale
    {
        get
        {
            var scale = PlatformServices.AnimationScale;
            return double.IsFinite(scale) ? Math.Clamp(scale, 0, 3) : 1;
        }
    }

    public static bool Enabled => Scale > 0.01;

    public static Task FadeAsync(Visual target, double from, double to, int milliseconds,
        Easing easing, CancellationToken token = default) =>
        AnimateAsync(target, Visual.OpacityProperty, from, to, milliseconds, easing, token,
            () => target.Opacity = to);

    public static Task TranslateXAsync(TranslateTransform target, double from, double to, int milliseconds,
        Easing easing, CancellationToken token = default) =>
        AnimateAsync(target, TranslateTransform.XProperty, from, to, milliseconds, easing, token,
            () => target.X = to);

    public static Task TranslateYAsync(TranslateTransform target, double from, double to, int milliseconds,
        Easing easing, CancellationToken token = default) =>
        AnimateAsync(target, TranslateTransform.YProperty, from, to, milliseconds, easing, token,
            () => target.Y = to);

    private static async Task AnimateAsync(Animatable target, AvaloniaProperty property,
        double from, double to, int milliseconds, Easing easing, CancellationToken token, Action applyFinal)
    {
        token.ThrowIfCancellationRequested();
        if (!Enabled)
        {
            applyFinal();
            return;
        }

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(milliseconds * Scale),
            Easing = easing,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters = { new Setter(property, from) },
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters = { new Setter(property, to) },
                },
            },
        };

        await animation.RunAsync(target, token);
        applyFinal();
    }
}
