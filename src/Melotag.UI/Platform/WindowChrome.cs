namespace Melotag.UI.Platform;

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

/// <summary>
/// 桌面窗口装饰：Linux 用应用自绘标题栏与圆角窗面（见 Assets/WindowDecorations.axaml）；
/// Windows / macOS 保留系统标题栏，只把圆角开关映射为平台能力（Windows 11+ 的 DWM 圆角偏好）。
/// </summary>
internal static class WindowChrome
{
    private const string DefaultThemeKey = "MelotagWindowDecorations";
    private const string BackgroundBrushKey = "ApplicationPageBackgroundThemeBrush";
    private const double TitleBarHeight = 34;
    private const string TitleBarName = "MelotagTitleBar";
    private const string DragWiredClass = "melotag-drag-wired";

    /// <summary>已启用自绘装饰的窗口集合（仅 Linux）。</summary>
    private static readonly ConditionalWeakTable<Window, object> DrawnWindows = [];

    /// <summary>已收到双击按下、等待抬起时切换最大化状态的窗口。</summary>
    private static readonly HashSet<Window> PendingDoubleClick = [];

    /// <summary>窗口圆角开关（默认开启）；启动时由设置注入，设置页保存后即时更新已打开的窗口。</summary>
    public static bool RoundedCorners { get; set; } = true;

    /// <summary>
    /// 让窗口自行绘制标题栏（仅 Linux），返回是否已开启。
    /// themeKey 可指定主窗口的品牌标题栏（MelotagBrandWindowDecorations）。
    /// Windows / macOS 仍交给系统绘制，但仍在这里应用圆角开关（Windows 11+ DWM 圆角偏好，
    /// macOS 系统窗口自带圆角）。
    /// </summary>
    public static bool Apply(Window window, string themeKey = DefaultThemeKey)
    {
        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsCorners(window);
            return false;
        }

        if (!OperatingSystem.IsLinux()) return false;

        if (Application.Current?.TryFindResource(themeKey, out var resource) != true ||
            resource is not ControlTheme theme)
            return false;

        DrawnWindows.AddOrUpdate(window, new object());
        window.WindowDecorations = WindowDecorations.Full;
        window.WindowDecorationsTheme = theme;

        // 透明视觉与透明底色在窗口创建时就固定：X11 运行期切透明档位/底色会破坏渲染；
        // 关闭圆角时只切换 :square-corners 样式，让装饰窗面不透明并铺满整个窗口。
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.TransparencyBackgroundFallback = ResolveBackground();
        window.Background = Brushes.Transparent;
        window.ActualThemeVariantChanged += (_, _) =>
            window.TransparencyBackgroundFallback = ResolveBackground();
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = TitleBarHeight;

        // 透明与圆角由 Avalonia 的自绘装饰机制处理，不要手动改 TransparencyLevelHint/Background，
        // 否则运行期切换或某些合成器下会破坏窗面渲染。

        // 标题栏画在客户端之上且不留边距，内容必须让出 WindowDecorationMargin；
        // 关闭圆角时没有阴影留边，只保留标题栏高度与 1px 边框的内边距。
        Observe(window.GetObservable(Window.WindowDecorationMarginProperty), _ => window.Padding = ContentPadding(window));
        window.Padding = ContentPadding(window);

        // 模板尚未应用时拿不到 WindowDrawnDecorations，窗口打开后再补一次样式与内边距。
        window.Opened += (_, _) => ApplyCorners(window);

        return true;
    }

    private static void OnTitleBarPointerPressed(Window window, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;
        if (IsCaptionButton(e.Source as Visual)) return;

        if (e.ClickCount == 2)
        {
            // 状态切换放到指针抬起时执行，避免在 Pressed 中同步改变窗口尺寸打断指针事件链。
            PendingDoubleClick.Add(window);
            e.Handled = true;
            return;
        }

        PendingDoubleClick.Remove(window);
        window.BeginMoveDrag(e);
        e.Handled = true;
    }

    private static void OnTitleBarPointerReleased(Window window, PointerReleasedEventArgs e)
    {
        if (!PendingDoubleClick.Remove(window)) return;

        window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
        e.Handled = true;
    }

    /// <summary>命中测试是否落在标题栏的窗口控制按钮上（关闭/最小化/最大化/全屏）。</summary>
    private static bool IsCaptionButton(Visual? source)
    {
        for (var visual = source; visual is not null; visual = visual.GetVisualParent() as Visual)
        {
            var role = WindowDecorationProperties.GetElementRole(visual);
            if (role == WindowDecorationsElementRole.TitleBar) return false;
            if (role is WindowDecorationsElementRole.CloseButton or WindowDecorationsElementRole.MinimizeButton
                or WindowDecorationsElementRole.MaximizeButton or WindowDecorationsElementRole.FullScreenButton)
                return true;
        }

        return false;
    }

    /// <summary>按当前开关为窗口设置圆角；窗口显示后也可调用它即时切换。</summary>
    public static void ApplyCorners(Window window)
    {
        if (OperatingSystem.IsWindows())
        {
            ApplyWindowsCorners(window);
            return;
        }

        if (!OperatingSystem.IsLinux() || !DrawnWindows.TryGetValue(window, out _)) return;

        window.Padding = ContentPadding(window);

        // 装饰模板内容在独立视觉层，/template/ 样式选择器匹配不到，直接调整窗面与标题栏的属性。
        var decorations = window.GetLogicalDescendants().OfType<WindowDrawnDecorations>().FirstOrDefault();
        if (decorations?.Content is not { } content) return;

        var shadow = decorations.ShadowThickness;
        if (content.Underlay is Border surface)
        {
            surface.Margin = RoundedCorners ? shadow : default;
            surface.CornerRadius = RoundedCorners ? new CornerRadius(8) : default;
            surface.BoxShadow = RoundedCorners ? RoundedShadow : default;
        }

        if (content.Overlay is Panel { Name: TitleBarName } titleBar)
        {
            titleBar.Margin = RoundedCorners ? shadow : default;

            // 装饰内容在独立视觉层，挂到窗口上的事件路由收不到标题栏输入，直接挂在标题栏面板上。
            if (!titleBar.Classes.Contains(DragWiredClass))
            {
                titleBar.Classes.Add(DragWiredClass);
                titleBar.PointerPressed += (_, e) => OnTitleBarPointerPressed(window, e);
                titleBar.PointerReleased += (_, e) => OnTitleBarPointerReleased(window, e);
                titleBar.PointerCaptureLost += (_, _) => PendingDoubleClick.Remove(window);
            }
        }
    }

    private static readonly BoxShadows RoundedShadow = BoxShadows.Parse("0 4 16 0 #33000000");

    private static IBrush ResolveBackground() =>
        Application.Current?.TryFindResource(BackgroundBrushKey, out var value) == true && value is IBrush brush
            ? brush
            : Brushes.White;

    private static Thickness ContentPadding(Window window) =>
        RoundedCorners
            ? window.WindowDecorationMargin
            : new Thickness(1, TitleBarHeight + 1, 1, 1);

    private static void Observe<T>(IObservable<T> source, Action<T> onNext) =>
        source.Subscribe(new CallbackObserver<T>(onNext));

    private sealed class CallbackObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(T value) => onNext(value);
    }

    private static void ApplyWindowsCorners(Window window) =>
        // 仅 Windows 11（Build 22000）+ 生效；Windows 10 及更早版本自动忽略。
        Win32Properties.SetWindowCornerPreference(
            window,
            RoundedCorners
                ? Win32Properties.WindowCornerPreference.Round
                : Win32Properties.WindowCornerPreference.DoNotRound);
}
