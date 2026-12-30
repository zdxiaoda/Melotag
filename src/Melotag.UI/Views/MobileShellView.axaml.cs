namespace Melotag.UI.Views;

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Melotag.Core.Rename;
using Melotag.UI.Dialogs;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

/// <summary>
/// Android（单视图）主界面：一个列表页 + 一个详情页，对话框全部走 ModalHost 浮层。
/// </summary>
public partial class MobileShellView : UserControl
{
    public static readonly StyledProperty<bool> IsMultiSelectModeProperty =
        AvaloniaProperty.Register<MobileShellView, bool>(nameof(IsMultiSelectMode));

    private readonly UpdateUi _updates = new();
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string _pendingFilter = "";
    private bool _syncingFilter;

    public MobileShellView()
    {
        InitializeComponent();
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            if (Vm is { } vm) vm.FilterText = _pendingFilter;
        };

        Loaded += (_, _) =>
        {
            SubscribeTracks();
            SyncFilterFromVm();
            UpdateEmptyHint();
            Localizer.Instance.LanguageChanged -= OnLanguageChanged;
            Localizer.Instance.LanguageChanged += OnLanguageChanged;
        };
        Unloaded += (_, _) =>
        {
            UnsubscribeTracks();
            Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        };

        DataContextChanged += (_, _) =>
        {
            // 切换 DataContext 时先退订旧集合，避免每次变化都叠加一个 lambda 订阅。
            UnsubscribeTracks();
            SubscribeTracks();
            SyncFilterFromVm();
            UpdateEmptyHint();
        };
    }

    private INotifyCollectionChanged? _tracks;

    private void SubscribeTracks()
    {
        if (_tracks is not null) return;
        if (Vm is not { } vm) return;

        _tracks = vm.Tracks;
        _tracks.CollectionChanged += OnTracksChanged;
    }

    private void UnsubscribeTracks()
    {
        if (_tracks is null) return;

        _tracks.CollectionChanged -= OnTracksChanged;
        _tracks = null;
    }

    private void OnTracksChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyHint();

    private void OnLanguageChanged()
    {
        if (_multiSelect) RefreshSelectionCount();
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>多选模式开关；行模板据此显示勾选框、隐藏移除按钮。</summary>
    public bool IsMultiSelectMode
    {
        get => GetValue(IsMultiSelectModeProperty);
        set => SetValue(IsMultiSelectModeProperty, value);
    }

    private TopLevel? Top => TopLevel.GetTopLevel(this);

    private TopLevel? _backTopLevel;
    private KeyboardInsetObserver? _keyboardObserver;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookBackRequested();
        HookKeyboard();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnhookKeyboard();
        UnhookBackRequested();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>TopLevel 在 attach 前拿不到，随视图附着到新的 TopLevel 重新挂返回键。</summary>
    private void HookBackRequested()
    {
        if (_backTopLevel is not null || Top is not { } top) return;

        _backTopLevel = top;
        top.BackRequested += OnBackRequested;
    }

    private void UnhookBackRequested()
    {
        if (_backTopLevel is not { } top) return;

        top.BackRequested -= OnBackRequested;
        _backTopLevel = null;
    }

    private void HookKeyboard()
    {
        if (_keyboardObserver is not null || Top is not { } top) return;

        _keyboardObserver = new KeyboardInsetObserver(top, ApplyKeyboardHeight);
        ApplyKeyboardHeight();
    }

    private void UnhookKeyboard()
    {
        _keyboardObserver?.Dispose();
        _keyboardObserver = null;
        KeyboardAvoider.Padding = default;
    }

    private void ApplyKeyboardHeight()
    {
        var height = _keyboardObserver?.Height ?? 0;
        KeyboardAvoider.Padding = new Thickness(0, 0, 0, height);
    }

    /// <summary>返回键级联：先关最上层浮层，再退多选模式，再退详情页，最后交给系统默认。</summary>
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (ModalHost.CloseTopmost())
        {
            e.Handled = true;
            return;
        }

        if (_multiSelect)
        {
            SetMultiSelect(false);
            e.Handled = true;
            return;
        }

        if (!_detailShown)
        {
            if (Vm is { IsSaving: true } savingVm)
            {
                e.Handled = true;
                savingVm.StatusText = Localizer.T("Status.Busy");
                return;
            }

            if (Vm is { HasUnsavedChanges: true } vm)
            {
                e.Handled = true;
                _ = ConfirmMobileExitAsync(vm);
            }
            else
            {
                // 列表根页按返回即真正退出，避免 Activity 结束后保留旧进程与文件状态。
                e.Handled = true;
                PlatformServices.ExitApp?.Invoke();
            }
            return;
        }

        ShowDetail(false);
        e.Handled = true;
    }

    private bool _exitPromptOpen;

    private async Task ConfirmMobileExitAsync(MainWindowViewModel vm)
    {
        if (_exitPromptOpen) return;
        _exitPromptOpen = true;
        try
        {
            var dialog = new ExitConfirmDialog(vm.UnsavedCount);
            var result = await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.ExitConfirm"), 520, 340);
            if (result is not ExitChoice choice || choice == ExitChoice.Cancel) return;

            if (choice == ExitChoice.SaveAndExit)
            {
                await vm.SaveUnsavedAsync();
                if (vm.HasUnsavedChanges) return;
            }

            if (vm.IsSaving)
            {
                vm.StatusText = Localizer.T("Status.Busy");
                return;
            }

            PlatformServices.ExitApp?.Invoke();
        }
        finally
        {
            _exitPromptOpen = false;
        }
    }

    private void UpdateEmptyHint()
    {
        if (Vm is null) return;
        EmptyHint.IsVisible = Vm.Tracks.Count == 0;
    }

    private void SyncFilterFromVm()
    {
        if (Vm is not { } vm) return;
        var text = vm.FilterText ?? "";
        _pendingFilter = text;
        if (string.Equals(FilterBox.Text, text, StringComparison.Ordinal)) return;

        _syncingFilter = true;
        try
        {
            FilterBox.Text = text;
        }
        finally
        {
            _syncingFilter = false;
        }
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (_syncingFilter) return;
        _pendingFilter = FilterBox.Text ?? "";
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private bool _syncingSort;

    private void OnSortFlyoutOpened(object? sender, EventArgs e)
    {
        if (Vm is null) return;

        var options = Vm.SortOptions.ToList();
        _syncingSort = true;
        try
        {
            SortFieldList.ItemsSource = options.Select(o => o.Label).ToList();
            SortFieldList.SelectedIndex = Vm.SortField is { } field
                ? options.FindIndex(o => o.Field == field)
                : -1;
            SortDescendingBox.IsChecked = Vm.SortDescending;
        }
        finally
        {
            _syncingSort = false;
        }
    }

    private void OnSortFieldChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSort || Vm is null) return;

        var index = SortFieldList.SelectedIndex;
        if (index < 0 || index >= Vm.SortOptions.Count) return;

        Vm.SetSort(Vm.SortOptions[index].Field, SortDescendingBox.IsChecked == true);
    }

    private void OnSortDescendingChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncingSort || Vm is null) return;
        if (Vm.SortField is not { } field) return;

        Vm.SetSort(field, SortDescendingBox.IsChecked == true);
    }

    private void OnClearSort(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        _syncingSort = true;
        try
        {
            SortFieldList.SelectedIndex = -1;
            SortDescendingBox.IsChecked = false;
        }
        finally
        {
            _syncingSort = false;
        }

        Vm.SetSort(null, false);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // 排序/过滤正在增量移动行时，选中项可能短暂变为 null，不应关闭详情页。
        if (Vm?.IsReordering == true) return;

        // 选中项被移除（或过滤掉）时退回列表；打开详情只由用户点击触发。
        if (TrackList.SelectedItem is null && _detailShown)
            ShowDetail(false);
    }

    private void OnRowHolding(object? sender, HoldingRoutedEventArgs e)
    {
        // 长按进入多选并勾选当前行；已有多选时长按同样切换该行。
        if (e.HoldingState != HoldingState.Started) return;
        if (e.Source is not Visual source) return;
        if (source.FindAncestorOfType<CheckBox>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not TrackRowViewModel row) return;

        if (!_multiSelect) SetMultiSelect(true);
        row.IsChecked = !row.IsChecked;
        RefreshSelectionCount();
        e.Handled = true;
    }

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        // 多选模式下点整行等于切换勾选；点在勾选框上时由勾选框自己处理，避免来回抵消。
        if (_multiSelect)
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<CheckBox>(includeSelf: true) is null)
            {
                if (TrackList.SelectedItem is TrackRowViewModel row)
                    row.IsChecked = !row.IsChecked;
            }

            RefreshSelectionCount();
            return;
        }

        if (TrackList.SelectedItem is TrackRowViewModel)
            ShowDetail(true);
    }

    private bool _multiSelect;

    private void OnToggleMultiSelect(object? sender, RoutedEventArgs e) => SetMultiSelect(!_multiSelect);

    private void SetMultiSelect(bool enabled)
    {
        _multiSelect = enabled;
        IsMultiSelectMode = enabled;
        MultiBar.IsVisible = enabled;

        if (!enabled && Vm is { } vm)
        {
            foreach (var row in vm.AllTracks)
                row.IsChecked = false;
        }

        RefreshSelectionCount();
    }

    private void RefreshSelectionCount() =>
        SelectionCountText.Text = Localizer.F("Mobile.SelectedCount", CheckedRows().Count);

    private IReadOnlyList<TrackRowViewModel> CheckedRows() =>
        Vm?.AllTracks.Where(row => row.IsChecked).ToList() ?? [];

    /// <summary>菜单入口的作用范围：多选模式下用勾选行，否则用全部行。</summary>
    private IReadOnlyList<TrackRowViewModel> TargetRows() =>
        _multiSelect ? CheckedRows() : Vm?.AllTracks.ToList() ?? [];

    private IReadOnlyList<TrackRowViewModel>? RequireChecked()
    {
        if (Vm is not { } vm) return null;

        var rows = CheckedRows();
        if (rows.Count == 0)
        {
            vm.StatusText = Localizer.T("Mobile.NeedSelection");
            return null;
        }

        return rows;
    }

    private void OnSelectAll(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;

        foreach (var row in vm.AllTracks)
            row.IsChecked = true;

        RefreshSelectionCount();
    }

    private async void OnSaveChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is { } rows) await Vm!.SaveSelectedRowsAsync(rows);
    }

    private async void OnAutoMatchChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is { } rows) await TrackDialogs.ShowAutoMatchAsync(Top, Vm!, rows);
    }

    private async void OnAlbumMatchChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is { } rows) await TrackDialogs.ShowAlbumMatchAsync(Top, Vm!, rows);
    }

    private async void OnBatchEditChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is { } rows) await TrackDialogs.ShowBatchEditAsync(Top, Vm!, rows);
    }

    private async void OnHealthChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is { } rows) await TrackDialogs.ShowHealthAsync(Top, Vm!, rows);
    }

    private void OnRemoveChecked(object? sender, RoutedEventArgs e)
    {
        if (RequireChecked() is not { } rows) return;

        Vm!.RemoveRange(rows);
        UpdateEmptyHint();
        RefreshSelectionCount();
    }

    private async void OnBatchEdit(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.ShowBatchEditAsync(Top, vm, TargetRows());
    }

    private async void OnHealth(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.ShowHealthAsync(Top, vm, TargetRows());
    }

    private async void OnMojibake(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.ShowMojibakeAsync(Top, vm, TargetRows());
    }

    private async void OnPlay(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.SelectedTrack is not { } row)
        {
            vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        await vm.OpenExternallyAsync(row);
    }

    private void OnBack(object? sender, RoutedEventArgs e) => ShowDetail(false);

    private bool _detailShown;
    private CancellationTokenSource? _detailAnimationCts;

    private void ShowDetail(bool detail)
    {
        if (_detailShown == detail) return;
        _detailShown = detail;

        // 详情页是编辑页，不需要搜索/排序；返回列表时恢复。
        FilterSortBar.IsVisible = !detail;
        if (detail && FilterBox.IsFocused)
            Top?.FocusManager?.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);

        _detailAnimationCts?.Cancel();
        _detailAnimationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _detailAnimationCts = cts;
        _ = AnimateDetailAsync(detail, cts.Token);
    }

    /// <summary>
    /// 列表 ↔ 详情切换：只让进入的页面做单向淡入和轻微位移，避免两页同时半透明叠加。
    /// 跟随系统动画时长缩放；系统关闭动画时直接切换可见性。
    /// </summary>
    private async Task AnimateDetailAsync(bool detail, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        var target = detail ? DetailPage : ListPage;
        var other = detail ? ListPage : DetailPage;

        other.Transitions = null;
        other.IsVisible = false;
        other.Opacity = 1;
        other.RenderTransform = null;

        target.Transitions = null;
        target.IsVisible = true;

        var scale = PlatformServices.AnimationScale;
        if (!double.IsFinite(scale) || scale <= 0.01)
        {
            target.Opacity = 1;
            target.RenderTransform = null;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(180 * Math.Clamp(scale, 0, 3));
        var offset = detail ? "translateX(18px)" : "translateX(-18px)";
        target.Opacity = 0;
        target.RenderTransform = TransformOperations.Parse(offset);
        target.Transitions =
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
        target.Opacity = 1;
        target.RenderTransform = TransformOperations.Parse("translateX(0px)");

        try
        {
            await Task.Delay(duration + TimeSpan.FromMilliseconds(30), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested) return;
        target.Transitions = null;
        target.Opacity = 1;
        target.RenderTransform = null;
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || Top is not { } top) return;

        try
        {
            var files = await PlatformServices.FilePicker.PickFilesAsync(top);
            if (files.Count > 0) await Vm.AddFilesAsync(files);
        }
        catch (Exception ex)
        {
            Vm.StatusText = Localizer.F("Status.ImportFailed", ex.Message);
            Vm.Notify(Localizer.T("Notify.ImportTitle"), Vm.StatusText, PlatformNotificationSeverity.Error);
        }
        UpdateEmptyHint();
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || Top is not { } top) return;

        try
        {
            Vm.StatusText = Localizer.T("Status.FolderScanning");
            var files = await PlatformServices.FilePicker.PickFolderAsync(top, Vm.CanHandle);
            if (files.Count > 0) await Vm.AddFilesAsync(files);
            else Vm.StatusText = Localizer.T("Status.Ready");
        }
        catch (Exception)
        {
            Vm.StatusText = Localizer.T("Status.FolderPickUnsupported");
            Vm.Notify(Localizer.T("Notify.ImportTitle"), Vm.StatusText, PlatformNotificationSeverity.Error);
        }

        UpdateEmptyHint();
    }

    private async void OnReload(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.IsBusy) return;
        if (vm.HasUnsavedChanges)
        {
            var dialog = new ConfirmDialog(
                Localizer.T("Dialog.ReloadConfirm"),
                Localizer.T("Reload.ConfirmMessage"),
                Localizer.T("Menu.Edit.Reload"),
                destructive: true);
            if (await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.ReloadConfirm"), 480, 280) is not true)
                return;
        }
        await vm.ReloadCommand.ExecuteAsync(null);
    }

    private async void OnSaveAll(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.SaveAllWithPreviewAsync(Top, vm);
    }

    private async void OnSaveSelected(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SaveSelectedCommand.ExecuteAsync(null);
    }

    private async void OnClearTags(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.SelectedTrack is not { } row)
        {
            Vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        // 详情页的清空标签只作用于当前歌曲，不再清空列表里的全部文件。
        await Vm.ClearTagsAsync([row]);
    }

    private async void OnRemoveSelected(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await Vm.RemoveSelectedCommand.ExecuteAsync(null);
        ShowDetail(false);
        UpdateEmptyHint();
    }

    private async void OnAutoMatch(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await TrackDialogs.ShowAutoMatchAsync(Top, Vm, Vm.AllTracks.ToList());
    }

    private async void OnAlbumMatch(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await TrackDialogs.ShowAlbumMatchAsync(Top, Vm, TargetRows());
    }

    private async void OnReviewQueue(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await TrackDialogs.ShowMatchReviewAsync(Top, Vm);
    }

    private void OnShowProgress(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) _ = TrackDialogs.ShowProgressAsync(Top, vm);
    }

    private async void OnExtractCovers(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ExtractCoversAsync();
    }

    private async void OnTagsToTraditional(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertTagsAsync(toTraditional: true);
    }

    private async void OnTagsToSimplified(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertTagsAsync(toTraditional: false);
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        if (!Vm.AllTracks.Any(r => r.Source?.CanRename == true))
        {
            Vm.StatusText = Localizer.T("Status.AndroidRenameUnsupported");
            return;
        }

        if (Vm.AllTracks.Count == 0)
        {
            Vm.StatusText = Localizer.T("Status.EmptyList");
            return;
        }

        // 传快照：对话框存续期间列表可能被后台导入并发修改。
        var dialog = new RenameDialog(Vm.AllTracks.ToList(), new PortableSafeNamePolicy(), Vm.HistoryStore);
        var result = await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.Rename"), 780, 640);
        if (result is true && dialog.ResultMessage is { Length: > 0 } message)
        {
            Vm.StatusText = message;
            Vm.Notify(Localizer.T("Notify.RenameTitle"), message, PlatformNotificationSeverity.Success);
        }
        Vm.RefreshSort();
    }

    private async void OnTagSearch(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.SelectedTrack is not { } row)
        {
            Vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        var dialog = new TagSearchDialog(Vm.Search, Vm.Settings, row, Vm.Search.Sources);
        if (await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.TagSearch"), 940, 640) is true &&
            dialog.Selected is { } candidate)
            await Vm.ApplyCandidateAsync(row, candidate, dialog.Rule);
    }

    private async void OnLyrics(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.SelectedTrack is not { } row)
        {
            Vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        var dialog = new LyricsDialog(Vm.Search, Vm.Settings, row);
        if (await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.Lyrics"), 860, 680) is true)
        {
            row.Lyrics = dialog.ResultLyrics;
            Vm.StatusText = Localizer.T("Status.LyricsUpdated");
        }
    }

    private async void OnCover(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.SelectedTrack is not { } row)
        {
            Vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        var dialog = new CoverDialog(Vm.Search, Vm.Settings, row);
        if (await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.Cover"), 820, 600) is not true) return;

        if (dialog.Removed)
        {
            row.ClearCover();
            Vm.StatusText = Localizer.T("Status.CoverRemoved");
        }
        else if (dialog.Result is { } data)
        {
            row.SetCover(data, dialog.ResultMime);
            Vm.StatusText = Localizer.T("Status.CoverUpdated");
        }
    }

    private async void OnHistory(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.SelectedTrack is not { } row)
        {
            Vm.StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        var dialog = new HistoryDialog(Vm.HistoryStore, row.Key,
            entry => Vm.RestoreHistoryAsync(row, entry));
        await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.History"), 820, 560);
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var dialog = new SettingsDialog(Vm.Settings, Vm.Search.Sources);
        if (await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.Settings"), 760, 840) is true)
            Vm.SaveSettings();
    }

    private void OnToggleTheme(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is not App app) return;

        var next = app.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
        var code = next == ThemeVariant.Dark ? "Dark" : "Light";
        app.ApplyTheme(code);

        if (Vm is { } vm)
        {
            vm.Settings.Ui.Theme = code;
            vm.SaveSettings();
        }
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        var dialog = new InfoDialog(Localizer.T("App.AboutTitle"), AboutContent.Create(Top, android: true));
        await ModalHost.ShowAsync(Top, dialog, Localizer.T("App.AboutTitle"), 480, 580);
    }

    private async void OnCheckUpdates(object? sender, RoutedEventArgs e) => await _updates.ShowManualAsync(Top);
}
