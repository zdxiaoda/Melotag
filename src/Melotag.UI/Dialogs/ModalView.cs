namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Melotag.UI.Platform;

/// <summary>
/// 模态内容的基类：内容是 UserControl，桌面由 ModalHost 包成窗口，
/// Android（单视图生命周期）没有 Window，改为覆盖层显示。
/// </summary>
public abstract class ModalView : UserControl
{
    public event Action<object?>? CloseRequested;

    /// <summary>关闭结果，供宿主在取消/返回键时读取。</summary>
    public object? CloseResult { get; private set; }

    /// <summary>桌面窗口自带标题栏，卡内标题栏只在浮层模式下显示。</summary>
    public bool ShowHeader
    {
        get => this.FindControl<Border>("HeaderBar")?.IsVisible ?? false;
        set
        {
            if (this.FindControl<Border>("HeaderBar") is { } header)
                header.IsVisible = value;
        }
    }

    /// <summary>设置这类长页面在窄屏上是否按黄金比例限制高度，避免占满整屏。</summary>
    public bool LimitHeightToGoldenRatio { get; init; }

    protected void Close(object? result = null)
    {
        CloseResult = result;
        CloseRequested?.Invoke(result);
    }

    /// <summary>供宿主（Escape、窗口关闭等）触发关闭。</summary>
    public void RequestClose(object? result = null) => Close(result);

    /// <summary>
    /// 窄屏（手机）下给自身切换 <c>narrow</c> 类，供 XAML 里
    /// <c>UserControl.narrow</c> 前缀的样式收紧布局。
    /// </summary>
    protected void HookNarrowMode() =>
        SizeChanged += (_, _) =>
        {
            var narrow = Bounds.Width is > 0 and < ModalHost.NarrowWidth;
            if (narrow == Classes.Contains("narrow")) return;

            if (narrow) Classes.Add("narrow");
            else Classes.Remove("narrow");
            OnNarrowChanged(narrow);
        };

    /// <summary>窄屏/宽屏切换时重排无法只靠样式表达的布局（如把多列改成单列）。</summary>
    protected virtual void OnNarrowChanged(bool narrow)
    {
    }
}

public static class ModalHost
{
    /// <summary>窄于此宽度按手机布局处理（浮层启用 narrow 样式）。</summary>
    internal const double NarrowWidth = 600;

    /// <summary>窄屏浮层的最大高宽比，供 <see cref="ModalView.LimitHeightToGoldenRatio"/> 使用。</summary>
    private const double GoldenRatio = 1.618033988749895;

    private static readonly List<ModalView> Overlays = [];

    private static bool IsSingleView =>
        Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime;

    /// <summary>显示模态内容，返回关闭结果。</summary>
    public static Task<object?> ShowAsync(TopLevel? owner, ModalView view, string title, double width = 760, double height = 680)
    {
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (IsSingleView || owner is not Window window)
            ShowOverlay(owner, view, width, height, completion);
        else
            ShowWindow(window, view, title, width, height, completion);

        return completion.Task;
    }

    /// <summary>
    /// Android 等单视图平台：居中显示为卡片，尺寸取"请求尺寸"与"屏幕减去边距"的较小值。
    /// 入场为遮罩淡入 + 卡片上移淡入，关闭时先做反向退场动画再移除浮层。
    /// </summary>
    private static void ShowOverlay(TopLevel? owner, ModalView view, double requestedWidth,
        double requestedHeight, TaskCompletionSource<object?> completion)
    {
        if (owner is null || OverlayLayer.GetOverlayLayer(owner) is not { } layer)
        {
            completion.TrySetResult(null);
            return;
        }

        view.ShowHeader = true;
        view.HorizontalAlignment = HorizontalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Center;

        var viewTransform = new TranslateTransform();
        view.RenderTransform = viewTransform;

        var backdrop = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
        };

        var host = new Grid
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };

        host.Children.Add(backdrop);
        host.Children.Add(view);
        layer.Children.Add(host);
        Overlays.Add(view);

        backdrop.Opacity = 0;
        view.Opacity = 0;
        viewTransform.Y = 16;

        var entranceCts = new CancellationTokenSource();
        var entranceTask = AnimateInAsync(backdrop, view, viewTransform, entranceCts.Token);
        var closing = false;

        void ApplySize()
        {
            var area = owner.Bounds.Size;
            var safe = owner.InsetsManager?.SafeAreaPadding ?? default;

            // 窄屏（手机）铺满安全区的宽度；长页面按黄金比例限制高度并居中留白。
            var outer = area.Width < NarrowWidth ? 0 : 24;
            var width = Math.Min(requestedWidth,
                Math.Max(280, area.Width - safe.Left - safe.Right - outer));
            var height = Math.Min(requestedHeight,
                Math.Max(200, area.Height - safe.Top - safe.Bottom - outer));

            if (view.LimitHeightToGoldenRatio && area.Width < NarrowWidth)
                height = Math.Min(height, width * GoldenRatio);

            host.Width = area.Width;
            host.Height = area.Height;
            view.Margin = safe;
            view.Width = width;
            view.Height = height;
        }

        ApplySize();
        owner.SizeChanged += OnOwnerSizeChanged;
        owner.InsetsManager?.SafeAreaChanged += OnInsetsChanged;

        void Cleanup()
        {
            owner.SizeChanged -= OnOwnerSizeChanged;
            owner.InsetsManager?.SafeAreaChanged -= OnInsetsChanged;
            view.CloseRequested -= OnCloseRequested;
            Overlays.Remove(view);
            layer.Children.Remove(host);
            host.Children.Clear();
        }

        async void OnCloseRequested(object? result)
        {
            if (closing) return;
            closing = true;
            view.CloseRequested -= OnCloseRequested;

            entranceCts.Cancel();
            try { await entranceTask; } catch { }

            try
            {
                await Task.WhenAll(
                    AppMotion.FadeAsync(backdrop, backdrop.Opacity, 0, 160, AppMotion.Accelerate),
                    AppMotion.FadeAsync(view, view.Opacity, 0, 160, AppMotion.Accelerate),
                    AppMotion.TranslateYAsync(viewTransform, viewTransform.Y, 12, 160, AppMotion.Accelerate));
            }
            catch
            {
                // 退场动画失败不应阻塞对话框关闭。
            }

            Cleanup();
            entranceCts.Dispose();
            completion.TrySetResult(result);
        }

        view.CloseRequested += OnCloseRequested;

        void OnOwnerSizeChanged(object? sender, SizeChangedEventArgs e) => ApplySize();
        void OnInsetsChanged(object? sender, EventArgs e) => ApplySize();
    }

    private static async Task AnimateInAsync(Visual backdrop, Visual view, TranslateTransform viewTransform,
        CancellationToken token)
    {
        try
        {
            await Task.WhenAll(
                AppMotion.FadeAsync(backdrop, 0, 1, 200, AppMotion.Standard, token),
                AppMotion.FadeAsync(view, 0, 1, 240, AppMotion.Decelerate, token),
                AppMotion.TranslateYAsync(viewTransform, 16, 0, 260, AppMotion.Decelerate, token));
        }
        catch (OperationCanceledException)
        {
            // 入场途中被关闭：从当前位置直接反向退场。
        }
        catch
        {
            backdrop.Opacity = 1;
            view.Opacity = 1;
            viewTransform.Y = 0;
        }
    }

    /// <summary>
    /// 关闭最上层浮层（Android 返回键等场景）。没有浮层时返回 false，
    /// 由调用方继续处理（如返回详情页 / 交给系统默认行为）。
    /// </summary>
    public static bool CloseTopmost()
    {
        if (Overlays.Count == 0) return false;

        Overlays[^1].RequestClose();
        return true;
    }

    private static void ShowWindow(Window owner, ModalView view, string title, double width, double height,
        TaskCompletionSource<object?> completion)
    {
        view.ShowHeader = false;

        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            MinWidth = Math.Min(width, 520),
            MinHeight = Math.Min(height, 360),
            CanResize = true,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = owner.Icon,
            Content = new Border
            {
                Padding = new Thickness(16),
                Child = view,
            },
        };

        // 桌面窗口带上自绘装饰时，窗口自身已有边框与圆角，去掉对话框卡片的内层描边避免双层边框。
        if (Platform.WindowChrome.Apply(window) && view.Content is Border card)
        {
            card.BorderThickness = default;
            card.CornerRadius = new CornerRadius(8);
        }

        // 高缩放下逻辑屏幕可能小于对话框默认尺寸（例如设置的 760×840），按所属屏幕收缩。
        Platform.WindowSizing.FitToScreen(window, owner.Screens.ScreenFromWindow(owner));

        var closed = false;

        void OnCloseRequested(object? result)
        {
            if (closed) return;
            closed = true;
            window.Close();
        }

        view.CloseRequested += OnCloseRequested;
        window.Closed += (_, _) =>
        {
            closed = true;
            view.CloseRequested -= OnCloseRequested;
            completion.TrySetResult(view.CloseResult);
        };

        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            view.RequestClose(false);
            e.Handled = true;
        };

        // 入场淡入：窗口先以透明显示，再按系统曲线浮现。
        window.Opacity = 0;
        FadeIn(window);
        _ = window.ShowDialog(owner);
    }

    /// <summary>
    /// 入场淡入（约 220ms，Android fast-out-slow-in 曲线）。动画被中断或平台异常时兜底设回不透明，
    /// 绝不让内容停在不可见状态。
    /// </summary>
    private static async void FadeIn(Visual target)
    {
        target.Opacity = 0;
        try
        {
            await AppMotion.FadeAsync(target, 0, 1, 220, AppMotion.Standard);
        }
        catch
        {
            // 动画中断（控件提前分离等）：直接落到最终状态。
            target.Opacity = 1;
        }
    }
}
