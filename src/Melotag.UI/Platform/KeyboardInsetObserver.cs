namespace Melotag.UI.Platform;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Threading;

/// <summary>
/// 跟踪软键盘遮挡高度。Android 上键盘收起时 <see cref="TopLevel.InputPane"/> 的
/// StateChanged 可能不会触发（Avalonia 12 只在 IME 动画开始时通知），因此同时监听
/// 窗口 Insets 变化并在当前布局回调结束后复检，保证键盘收起后布局能恢复原状。
/// </summary>
internal sealed class KeyboardInsetObserver : IDisposable
{
    private const double SettleDelayMs = 120;

    private readonly TopLevel _top;
    private readonly Action _changed;
    private readonly DispatcherTimer _settleTimer;
    private bool _disposed;

    /// <summary>当前软键盘遮挡高度（DIP）；键盘收起时为 0。</summary>
    public double Height { get; private set; }

    public KeyboardInsetObserver(TopLevel top, Action changed)
    {
        _top = top;
        _changed = changed;

        _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SettleDelayMs) };
        _settleTimer.Tick += OnSettleTick;

        if (top.InputPane is { } inputPane)
            inputPane.StateChanged += OnInputPaneStateChanged;
        if (top.InsetsManager is { } insets)
            insets.SafeAreaChanged += OnSafeAreaChanged;
        top.SizeChanged += OnTopSizeChanged;

        Refresh();
    }

    private void OnInputPaneStateChanged(object? sender, InputPaneStateEventArgs e) => ScheduleRefresh();

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => ScheduleRefresh();

    private void OnTopSizeChanged(object? sender, SizeChangedEventArgs e) => ScheduleRefresh();

    private void ScheduleRefresh()
    {
        if (_disposed) return;

        // AndroidInsetsManager 在更新 InputPane.State 之前先触发 SafeAreaChanged，
        // 且键盘动画相关数值可能要到回调返回后才稳定，所以先异步刷新、再延时复检。
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    private void OnSettleTick(object? sender, EventArgs e)
    {
        _settleTimer.Stop();
        Refresh();
    }

    private void Refresh()
    {
        if (_disposed) return;

        var height = 0d;
        // Android 15 以下是非 edge-to-edge 的 adjustResize 模式，系统已经把内容高度减去键盘；
        // 再按 IME inset 补一次会双倍缩进。只有 Android 15+ 强制 edge-to-edge 时才由应用补偿。
        var systemResizesForKeyboard = OperatingSystem.IsAndroid()
            && _top.InsetsManager is { DisplaysEdgeToEdge: false };
        if (!systemResizesForKeyboard && _top.InputPane is { State: InputPaneState.Open } inputPane)
        {
            var occluded = inputPane.OccludedRect.Height;
            if (double.IsFinite(occluded) && occluded > 0)
                height = occluded;
        }

        if (Math.Abs(height - Height) < 0.5) return;

        Height = height;
        _changed();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _settleTimer.Stop();
        _settleTimer.Tick -= OnSettleTick;
        if (_top.InputPane is { } inputPane)
            inputPane.StateChanged -= OnInputPaneStateChanged;
        if (_top.InsetsManager is { } insets)
            insets.SafeAreaChanged -= OnSafeAreaChanged;
        _top.SizeChanged -= OnTopSizeChanged;
    }
}
