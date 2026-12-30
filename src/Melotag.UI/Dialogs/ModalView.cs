namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    protected void Close(object? result = null)
    {
        CloseResult = result;
        CloseRequested?.Invoke(result);
    }

    /// <summary>供宿主（Escape、窗口关闭等）触发关闭。</summary>
    public void RequestClose(object? result = null) => Close(result);

    private readonly Dictionary<Grid, FooterLayoutState> _footerLayouts = [];

    /// <summary>
    /// 窄屏（手机）下给自身切换 <c>narrow</c> 类，供 XAML 里
    /// <c>UserControl.narrow</c> 前缀的样式收紧布局。
    /// </summary>
    protected void HookNarrowMode() =>
        SizeChanged += (_, _) =>
        {
            // 桌面小对话框按窗口显示时，内容区宽度（例如 480 宽的对话框约 448）仍应保持横向布局；
            // 只有手机单视图浮层才沿用 600 的窄屏阈值。
            var narrowThreshold = TopLevel.GetTopLevel(this) is Window ? 420 : ModalHost.NarrowWidth;
            var width = Bounds.Width;
            var narrow = width > 0 && width < narrowThreshold;
            if (narrow == Classes.Contains("narrow")) return;

            if (narrow) Classes.Add("narrow");
            else Classes.Remove("narrow");
            ApplyDialogFooters(narrow);
            OnNarrowChanged(narrow);
        };

    /// <summary>
    /// 带 <c>dialogFooter</c> 类的底部操作区在窄屏上把提示文本放在上方，操作按钮保持自然宽度横排。
    /// </summary>
    private void ApplyDialogFooters(bool narrow)
    {
        foreach (var footer in this.GetVisualDescendants().OfType<Grid>())
        {
            if (!footer.Classes.Contains("dialogFooter")) continue;
            if (!_footerLayouts.TryGetValue(footer, out var state))
            {
                state = new FooterLayoutState(footer);
                _footerLayouts[footer] = state;
            }

            if (narrow) state.ApplyNarrow(footer);
            else state.ApplyWide(footer);
        }
    }

    private sealed class FooterLayoutState
    {
        private readonly ColumnDefinitions? _columns;
        private readonly RowDefinitions? _rows;
        private readonly double _columnSpacing;
        private readonly double _rowSpacing;
        private readonly List<ChildState> _children = [];
        private readonly List<ChildState> _info = [];
        private readonly List<ChildState> _actions = [];

        private sealed record ChildState(
            Control Child, int Row, int Column, int RowSpan, int ColumnSpan,
            HorizontalAlignment Horizontal, VerticalAlignment Vertical, Thickness Margin);

        public FooterLayoutState(Grid footer)
        {
            _columns = footer.ColumnDefinitions;
            _rows = footer.RowDefinitions;
            _columnSpacing = footer.ColumnSpacing;
            _rowSpacing = footer.RowSpacing;
            foreach (var child in footer.Children.OfType<Control>())
            {
                var state = new ChildState(
                    child,
                    Grid.GetRow(child),
                    Grid.GetColumn(child),
                    Grid.GetRowSpan(child),
                    Grid.GetColumnSpan(child),
                    child.HorizontalAlignment,
                    child.VerticalAlignment,
                    child.Margin);
                _children.Add(state);
                if (IsAction(child))
                    _actions.Add(state);
                else
                    _info.Add(state);
            }
        }

        private static bool IsAction(Control child) =>
            child is Button ||
            child is Panel panel && panel.Classes.Contains("dialogActions");

        public void ApplyNarrow(Grid footer)
        {
            footer.ColumnSpacing = 0;
            footer.RowSpacing = 8;

            if (_actions.Count == 1 && _actions[0].Child is Panel actionPanel)
            {
                footer.ColumnDefinitions = new ColumnDefinitions("*");
                footer.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", Math.Max(1, _info.Count + 1))));

                for (var i = 0; i < _info.Count; i++)
                {
                    var child = _info[i].Child;
                    Grid.SetRow(child, i);
                    Grid.SetColumn(child, 0);
                    Grid.SetColumnSpan(child, 1);
                    child.HorizontalAlignment = HorizontalAlignment.Stretch;
                    child.Margin = default;
                }

                Grid.SetRow(actionPanel, _info.Count);
                Grid.SetColumn(actionPanel, 0);
                Grid.SetColumnSpan(actionPanel, 1);
                actionPanel.HorizontalAlignment = HorizontalAlignment.Right;
                actionPanel.Margin = default;
                return;
            }

            var actionCount = Math.Max(1, _actions.Count);
            var columns = new List<string> { "*" };
            columns.AddRange(Enumerable.Repeat("Auto", actionCount));
            footer.ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns));
            footer.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", Math.Max(1, _info.Count + 1))));
            footer.ColumnSpacing = 8;

            for (var i = 0; i < _info.Count; i++)
            {
                var child = _info[i].Child;
                Grid.SetRow(child, i);
                Grid.SetColumn(child, 0);
                Grid.SetColumnSpan(child, actionCount + 1);
                child.HorizontalAlignment = HorizontalAlignment.Stretch;
                child.Margin = default;
            }

            for (var i = 0; i < _actions.Count; i++)
            {
                var child = _actions[i].Child;
                Grid.SetRow(child, _info.Count);
                Grid.SetColumn(child, i + 1);
                Grid.SetColumnSpan(child, 1);
                child.HorizontalAlignment = HorizontalAlignment.Right;
                child.Margin = default;
            }
        }

        public void ApplyWide(Grid footer)
        {
            if (_columns is not null) footer.ColumnDefinitions = _columns;
            if (_rows is not null) footer.RowDefinitions = _rows;
            footer.ColumnSpacing = _columnSpacing;
            footer.RowSpacing = _rowSpacing;

            foreach (var child in _children)
            {
                Grid.SetRow(child.Child, child.Row);
                Grid.SetColumn(child.Child, child.Column);
                Grid.SetRowSpan(child.Child, child.RowSpan);
                Grid.SetColumnSpan(child.Child, child.ColumnSpan);
                child.Child.HorizontalAlignment = child.Horizontal;
                child.Child.VerticalAlignment = child.Vertical;
                child.Child.Margin = child.Margin;
            }
        }
    }

    /// <summary>窄屏/宽屏切换时重排无法只靠样式表达的布局（如把多列改成单列）。</summary>
    protected virtual void OnNarrowChanged(bool narrow)
    {
    }
}

public static class ModalHost
{
    /// <summary>窄于此宽度按手机布局处理（浮层启用 narrow 样式）。</summary>
    internal const double NarrowWidth = 600;

    private static readonly List<ModalView> Overlays = [];

    private static bool IsSingleView =>
        Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime or IActivityApplicationLifetime;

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
    /// 动效使用 Avalonia 官方控件 Transitions（DoubleTransition + TransformOperationsTransition），
    /// 并跟随系统动画时长缩放；系统关闭动画时直接以终态显示/关闭。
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
        view.Focusable = true;
        view.HorizontalAlignment = HorizontalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Center;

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

        var scale = AnimationScale();
        var animated = scale > 0.01;
        var duration = TimeSpan.FromMilliseconds(180 * scale);

        if (animated)
        {
            backdrop.Opacity = 0;
            view.Opacity = 0;
            view.RenderTransform = TransformOperations.Parse("translateY(16px)");
            backdrop.Transitions = CreateOverlayTransitions(duration);
            view.Transitions = CreateOverlayTransitions(duration);
        }

        host.Children.Add(backdrop);
        host.Children.Add(view);
        layer.Children.Add(host);
        Overlays.Add(view);

        var focusManager = owner.FocusManager;
        var previousFocus = focusManager?.GetFocusedElement();
        focusManager?.Focus(view, NavigationMethod.Unspecified, KeyModifiers.None);

        if (animated)
        {
            // 在加入可视树后改变目标值，交给 Avalonia 的 Transitions 引擎补间。
            backdrop.Opacity = 1;
            view.Opacity = 1;
            view.RenderTransform = TransformOperations.Parse("translateY(0px)");
        }

        const double enterOffset = 16;
        var closing = false;
        var cleanedUp = false;
        KeyboardInsetObserver? keyboard = null;

        void ApplySize()
        {
            var area = owner.Bounds.Size;
            var safe = owner.InsetsManager?.SafeAreaPadding ?? default;
            var keyboardHeight = keyboard?.Height ?? 0;
            var narrow = area.Width < NarrowWidth;

            // 窄屏（手机）铺满安全区的宽度；内容按实际高度收缩，软键盘弹出时扣除遮挡高度。
            var outer = narrow ? 0 : 24;
            var width = Math.Min(requestedWidth,
                Math.Max(280, area.Width - safe.Left - safe.Right - outer));
            var availableHeight = Math.Max(200,
                area.Height - safe.Top - safe.Bottom - outer - keyboardHeight);
            var heightLimit = Math.Min(requestedHeight, availableHeight);

            host.Width = area.Width;
            host.Height = area.Height;
            view.Width = width;
            view.Height = double.NaN;
            view.MaxHeight = heightLimit;
            view.Margin = new Thickness(safe.Left, safe.Top, safe.Right, safe.Bottom + keyboardHeight);
        }

        ApplySize();
        owner.SizeChanged += OnOwnerSizeChanged;
        owner.InsetsManager?.SafeAreaChanged += OnInsetsChanged;
        keyboard = new KeyboardInsetObserver(owner, ApplySize);
        ApplySize();

        void Cleanup()
        {
            if (cleanedUp) return;
            cleanedUp = true;

            keyboard.Dispose();
            owner.SizeChanged -= OnOwnerSizeChanged;
            owner.InsetsManager?.SafeAreaChanged -= OnInsetsChanged;
            view.CloseRequested -= OnCloseRequested;
            view.DetachedFromVisualTree -= OnViewDetached;
            Overlays.Remove(view);
            layer.Children.Remove(host);
            host.Children.Clear();
            if (previousFocus is Visual previousVisual && TopLevel.GetTopLevel(previousVisual) == owner)
                focusManager?.Focus(previousFocus, NavigationMethod.Unspecified, KeyModifiers.None);
        }

        void OnViewDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            if (closing) return;
            closing = true;
            Cleanup();
            completion.TrySetResult(view.CloseResult);
        }

        view.DetachedFromVisualTree += OnViewDetached;

        async void OnCloseRequested(object? result)
        {
            if (closing) return;
            closing = true;
            view.CloseRequested -= OnCloseRequested;

            if (animated)
            {
                backdrop.Opacity = 0;
                view.Opacity = 0;
                view.RenderTransform = TransformOperations.Parse($"translateY({enterOffset * 0.75}px)");
                await Task.Delay(duration);
            }

            Cleanup();
            completion.TrySetResult(result);
        }

        view.CloseRequested += OnCloseRequested;

        void OnOwnerSizeChanged(object? sender, SizeChangedEventArgs e) => ApplySize();
        void OnInsetsChanged(object? sender, EventArgs e) => ApplySize();
    }

    private static double AnimationScale()
    {
        var scale = PlatformServices.AnimationScale;
        return double.IsFinite(scale) ? Math.Clamp(scale, 0, 3) : 1;
    }

    private static Transitions CreateOverlayTransitions(TimeSpan duration) =>
    [
        new DoubleTransition
        {
            Property = Visual.OpacityProperty,
            Duration = duration,
            Easing = new CubicEaseOut(),
        },
        new TransformOperationsTransition
        {
            Property = Visual.RenderTransformProperty,
            Duration = duration,
            Easing = new CubicEaseOut(),
        },
    ];

    /// <summary>
    /// 关闭最上层浮层（Android 返回键等场景）。没有浮层时返回 false，
    /// 由调用方继续处理（如返回详情页 / 交给系统默认行为）。
    /// </summary>
    public static bool CloseTopmost()
    {
        // Activity 重建后旧浮层会随旧 TopLevel 一起销毁，不能把残留项当成还能关闭的浮层。
        while (Overlays.Count > 0)
        {
            var view = Overlays[^1];
            if (TopLevel.GetTopLevel(view) is null)
            {
                Overlays.RemoveAt(Overlays.Count - 1);
                continue;
            }

            view.RequestClose();
            return true;
        }

        return false;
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

        // 入场淡入：使用内置 CrossFade，尊重系统动画开关。
        var scale = AnimationScale();
        if (scale > 0.01)
        {
            var fade = new CrossFade(TimeSpan.FromMilliseconds(180 * scale))
            {
                FadeInEasing = new CubicEaseOut(),
            };
            window.Opacity = 0;
            window.Opened += async (_, _) =>
            {
                try
                {
                    await fade.Start(null, window, CancellationToken.None);
                    window.Opacity = 1;
                }
                catch
                {
                    // 动画失败时兜底恢复可见，绝不让窗口停留在透明不可见状态。
                    window.Opacity = 1;
                }
            };
        }

        _ = window.ShowDialog(owner);
    }
}
