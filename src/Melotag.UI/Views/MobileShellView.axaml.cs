namespace Melotag.UI.Views;

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Styling;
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
    private readonly TranslateTransform _listTranslate = new();
    private readonly TranslateTransform _detailTranslate = new();

    public MobileShellView()
    {
        InitializeComponent();
        ListPage.RenderTransform = _listTranslate;
        DetailPage.RenderTransform = _detailTranslate;

        Loaded += HookBackRequested;
        Loaded += (_, _) =>
        {
            SubscribeTracks();
            UpdateEmptyHint();
        };
        Unloaded += (_, _) => UnsubscribeTracks();

        DataContextChanged += (_, _) =>
        {
            // 切换 DataContext 时先退订旧集合，避免每次变化都叠加一个 lambda 订阅。
            UnsubscribeTracks();
            SubscribeTracks();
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

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>多选模式开关；行模板据此显示勾选框、隐藏移除按钮。</summary>
    public bool IsMultiSelectMode
    {
        get => GetValue(IsMultiSelectModeProperty);
        set => SetValue(IsMultiSelectModeProperty, value);
    }

    private TopLevel? Top => TopLevel.GetTopLevel(this);

    private bool _backHooked;

    /// <summary>TopLevel 在 attach 前拿不到，Loaded 时挂系统返回键。</summary>
    private void HookBackRequested(object? sender, RoutedEventArgs e)
    {
        if (_backHooked || Top is not { } top) return;

        _backHooked = true;
        top.BackRequested += OnBackRequested;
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

        if (!_detailShown) return;

        ShowDetail(false);
        e.Handled = true;
    }

    private void UpdateEmptyHint()
    {
        if (Vm is null) return;
        EmptyHint.IsVisible = Vm.Tracks.Count == 0;
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (Vm is not null) Vm.FilterText = FilterBox.Text ?? "";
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

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        // 多选模式下点整行等于切换勾选；点在勾选框上时由勾选框自己处理，避免来回抵消。
        if (_multiSelect)
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<CheckBox>() is null)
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

        _detailAnimationCts?.Cancel();
        _detailAnimationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _detailAnimationCts = cts;
        _ = AnimateDetailAsync(detail, cts.Token);
    }

    /// <summary>
    /// 列表 ↔ 详情切换：采用 Android 共享轴 X 转场（轻微横移 + 淡入淡出），
    /// 比直接切换可见性更连贯；系统关闭动画时直接落到终态。
    /// </summary>
    private async Task AnimateDetailAsync(bool detail, CancellationToken token)
    {
        if (!AppMotion.Enabled)
        {
            DetailPage.IsVisible = detail;
            ListPage.IsVisible = !detail;
            DetailPage.Opacity = 1;
            ListPage.Opacity = 1;
            _detailTranslate.X = 0;
            _listTranslate.X = 0;
            return;
        }

        try
        {
            if (detail)
            {
                DetailPage.IsVisible = true;
                DetailPage.Opacity = 0;
                _detailTranslate.X = 24;
                ListPage.Opacity = 1;
                _listTranslate.X = 0;

                await Task.WhenAll(
                    AppMotion.FadeAsync(DetailPage, 0, 1, 250, AppMotion.Decelerate, token),
                    AppMotion.TranslateXAsync(_detailTranslate, 24, 0, 280, AppMotion.Decelerate, token),
                    AppMotion.FadeAsync(ListPage, 1, 0, 160, AppMotion.Accelerate, token));
                token.ThrowIfCancellationRequested();

                ListPage.IsVisible = false;
                ListPage.Opacity = 1;
                _listTranslate.X = 0;
                DetailPage.Opacity = 1;
                _detailTranslate.X = 0;
            }
            else
            {
                ListPage.IsVisible = true;
                ListPage.Opacity = 0;
                _listTranslate.X = -18;
                DetailPage.Opacity = 1;
                _detailTranslate.X = 0;

                await Task.WhenAll(
                    AppMotion.FadeAsync(ListPage, 0, 1, 250, AppMotion.Decelerate, token),
                    AppMotion.TranslateXAsync(_listTranslate, -18, 0, 260, AppMotion.Decelerate, token),
                    AppMotion.FadeAsync(DetailPage, 1, 0, 160, AppMotion.Accelerate, token));
                token.ThrowIfCancellationRequested();

                DetailPage.IsVisible = false;
                DetailPage.Opacity = 1;
                _detailTranslate.X = 0;
                ListPage.Opacity = 1;
                _listTranslate.X = 0;
            }
        }
        catch (OperationCanceledException)
        {
            // 快速连续切换：由后一次切换重新设置起始状态。
        }
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || Top is not { } top) return;

        var files = await PlatformServices.FilePicker.PickFilesAsync(top);
        if (files.Count > 0) await Vm.AddFilesAsync(files);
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
        }

        UpdateEmptyHint();
    }

    private async void OnReload(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ReloadCommand.ExecuteAsync(null);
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
        await TrackDialogs.ShowAlbumMatchAsync(Top, Vm, Vm.AllTracks.ToList());
    }

    private async void OnReviewQueue(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await TrackDialogs.ShowMatchReviewAsync(Top, Vm);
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
        var dialog = new RenameDialog(Vm.AllTracks.ToList(), new WindowsSafeNamePolicy(), Vm.HistoryStore);
        await ModalHost.ShowAsync(Top, dialog, Localizer.T("Dialog.Rename"), 780, 640);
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
            entry => _ = Vm.RestoreHistoryAsync(row, entry));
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
        if (Application.Current is not { } app) return;

        var next = app.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
        app.RequestedThemeVariant = next;

        if (Vm is { } vm)
        {
            vm.Settings.Ui.Theme = next == ThemeVariant.Dark ? "Dark" : "Light";
            vm.SaveSettings();
        }
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        var dialog = new InfoDialog(Localizer.T("App.AboutTitle"), AboutContent.Create(Top, android: true));
        await ModalHost.ShowAsync(Top, dialog, Localizer.T("App.AboutTitle"), 480, 500);
    }

    private async void OnCheckUpdates(object? sender, RoutedEventArgs e) => await _updates.ShowManualAsync(Top);
}
