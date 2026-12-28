namespace Melotag.UI.Views;

using System.ComponentModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.Core.Rename;
using Melotag.UI.Dialogs;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

public partial class MainWindow : Window
{
    private readonly UpdateUi _updates = new();
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string _pendingFilter = "";
    private bool _applyingLayout;
    private bool _forceClose;
    private bool _exitPromptOpen;
    private bool _closingForExit;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _trayShowItem;
    private NativeMenuItem? _trayExitItem;

    public MainWindow()
    {
        InitializeComponent();
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            if (Vm is { } vm) vm.FilterText = _pendingFilter;
        };

        WindowChrome.Apply(this, "MelotagBrandWindowDecorations");

        // XAML 的 1360×760 是 DIP；高缩放下逻辑工作区可能更小，启动时按屏幕收缩。
        WindowSizing.FitToScreen(this, Screens.Primary);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        LocalizeColumns();
        Localizer.Instance.LanguageChanged += LocalizeColumns;
        Localizer.Instance.LanguageChanged += LocalizeTray;

        foreach (var column in TracksGrid.Columns)
            column.HeaderPointerPressed += (_, e) => OnColumnHeaderPointerPressed(e);

        TracksGrid.Sorting += OnGridSorting;
        TracksGrid.ColumnReordered += (_, _) => OnColumnReordered();
        TracksGrid.ContextRequested += OnTracksContextRequested;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (Vm is { } vm)
            vm.SortRefreshRequested += OnSortRefreshRequested;

        ApplyColumnLayout();
        RestoreSort();
    }

    private void OnShowProgress(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) _ = TrackDialogs.ShowProgressAsync(this, vm);
    }

    private void LocalizeColumns()
    {
        foreach (var column in TracksGrid.Columns)
        {
            if (column.Tag is string id)
                column.Header = Localizer.T(TrackColumns.LabelKey(id));
        }
    }

    /// <summary>按列目录顺序给表头右键菜单提供勾选项；右键任意表头即可打开。</summary>
    private void OnColumnHeaderPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(TracksGrid).Properties.IsRightButtonPressed) return;

        e.Handled = true;

        var items = new List<object>();
        foreach (var entry in TracksGrid.Columns.OrderBy(c => c.DisplayIndex))
        {
            if (entry.Tag is not string id) continue;

            var item = new MenuItem
            {
                Header = Localizer.T(TrackColumns.LabelKey(id)),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = entry.IsVisible,
                StaysOpenOnClick = true,
                // 文件名是列表的锚点，不允许隐藏。
                IsEnabled = id != TrackColumns.FileName,
            };
            item.Click += (_, _) => ToggleColumn(entry, item);
            items.Add(item);
        }

        items.Add(new Separator());

        var reset = new MenuItem { Header = Localizer.T("Column.ResetLayout") };
        reset.Click += (_, _) => ResetColumnLayout();
        items.Add(reset);

        var flyout = new MenuFlyout
        {
            ItemsSource = items,
            Placement = PlacementMode.Pointer,
        };
        flyout.ShowAt(TracksGrid);
    }

    private void ToggleColumn(DataGridColumn column, MenuItem item)
    {
        var id = column.Tag as string;
        if (id == TrackColumns.FileName && item.IsChecked != true)
        {
            item.IsChecked = true;
            return;
        }

        column.IsVisible = item.IsChecked == true;

        if (!column.IsVisible && Vm is { } vm && IsColumnSorted(column))
        {
            // 被隐藏的列如果正在参与排序，列表会变成“看不到排序键”的状态，直接清除排序。
            TracksGrid.CollectionView?.SortDescriptions.Clear();
            vm.SetSort(null, false);
            RefreshNativeView(force: true);
        }

        SaveColumnLayout();
        Vm?.SaveSettings();
    }

    private bool IsColumnSorted(DataGridColumn column)
    {
        if (Vm is null) return false;

        if (column.Tag is string id &&
            string.Equals(Vm.Settings.Ui.SortColumn, id, StringComparison.Ordinal))
            return true;

        var descriptions = TracksGrid.CollectionView?.SortDescriptions;
        if (descriptions is null || string.IsNullOrEmpty(column.SortMemberPath))
            return false;

        foreach (var description in descriptions)
        {
            if (string.Equals(description.PropertyPath, column.SortMemberPath, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private void ApplyColumnLayout()
    {
        if (Vm is null) return;

        var saved = Vm.Settings.Ui.VisibleColumns;
        var visible = saved.Count > 0
            ? saved.Where(TrackColumns.IsKnown).Distinct(StringComparer.Ordinal).ToList()
            : TrackColumns.DefaultVisible.ToList();

        if (!visible.Contains(TrackColumns.FileName))
            visible.Insert(0, TrackColumns.FileName);

        var byId = TracksGrid.Columns
            .Where(c => c.Tag is string)
            .ToDictionary(c => (string)c.Tag!, c => c);

        var visibleSet = visible.ToHashSet(StringComparer.Ordinal);

        _applyingLayout = true;
        try
        {
            // 先统一切换可见性，再排 DisplayIndex；穿插执行会被 IsVisible 的重新索引覆盖。
            foreach (var (id, column) in byId)
                column.IsVisible = visibleSet.Contains(id);

            var index = 0;
            foreach (var id in visible)
            {
                if (byId.TryGetValue(id, out var column))
                    column.DisplayIndex = index++;
            }

            foreach (var id in TrackColumns.All)
            {
                if (visibleSet.Contains(id)) continue;
                if (byId.TryGetValue(id, out var column))
                    column.DisplayIndex = index++;
            }
        }
        finally
        {
            _applyingLayout = false;
        }

        // 配置里保存的排序键被隐藏（或重置列时被隐藏）时，不要留下不可见的排序。
        if (byId.Values.Any(column => !column.IsVisible && IsColumnSorted(column)))
        {
            TracksGrid.CollectionView?.SortDescriptions.Clear();
            Vm.SetSort(null, false);
            RefreshNativeView(force: true);
        }
    }

    private void ResetColumnLayout()
    {
        if (Vm is null) return;

        Vm.Settings.Ui.VisibleColumns = [];
        ApplyColumnLayout();
        Vm.SaveSettings();
    }

    private void SaveColumnLayout()
    {
        if (Vm is null || TracksGrid.Columns.Count == 0) return;

        var visible = TracksGrid.Columns
            .OrderBy(c => c.DisplayIndex)
            .Where(c => c.IsVisible && c.Tag is string)
            .Select(c => (string)c.Tag!)
            .ToList();

        // 布局尚未就绪时不要把配置写成空列表。
        if (visible.Count > 0)
            Vm.Settings.Ui.VisibleColumns = visible;
    }

    private void OnColumnReordered()
    {
        if (_applyingLayout || Vm is null) return;

        SaveColumnLayout();
        Vm.SaveSettings();
    }

    private void OnGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (Vm is null) return;
        if (e.Column.Tag is not string) return;

        // Sorting 在 DataGrid 真正修改 SortDescriptions 之前触发，推迟到下一轮读取实际状态，
        // 才能正确区分升/降序、Ctrl/Cmd 清除排序和 Shift 多列排序；程序化恢复排序也能安全复用。
        Dispatcher.UIThread.Post(SyncSortFromGrid);
    }

    private void SyncSortFromGrid()
    {
        if (Vm is null) return;

        var descriptions = TracksGrid.CollectionView?.SortDescriptions;
        if (descriptions is null) return;

        if (descriptions.Count == 0)
        {
            Vm.SetSort(null, false);
            // 清除排序后 DataGridCollectionView 已按旧源顺序刷新过一次，再按 VM 恢复的导入顺序重建。
            RefreshNativeView(force: true);
            return;
        }

        var description = descriptions[0];
        var column = TracksGrid.Columns.FirstOrDefault(c =>
            string.Equals(c.SortMemberPath, description.PropertyPath, StringComparison.Ordinal));

        if (column?.Tag is not string id) return;
        if (!TrackColumns.TryParseSortField(id, out var field)) return;

        Vm.SetSort(field, description.Direction == ListSortDirection.Descending);
    }

    private void OnSortRefreshRequested()
    {
        // 保存/重读/重命名/自动匹配等修改了排序键，原生排序视图不会自动重排。
        RefreshNativeView(force: Vm?.SortField is not null);
    }

    private void RefreshNativeView(bool force = false)
    {
        var view = TracksGrid.CollectionView;
        if (view is null) return;
        if (!force && view.SortDescriptions.Count == 0) return;

        var selectedItems = TracksGrid.SelectedItems;
        if (selectedItems is null) return;

        var previous = selectedItems.Cast<object>().ToList();
        var current = TracksGrid.SelectedItem as TrackRowViewModel ?? Vm?.SelectedTrack;

        // 恢复期间让 VM 忽略绑定的临时 null，避免选中项闪断触发封面反复解码。
        Vm?.BeginSelectionRestore();
        try
        {
            view.Refresh();

            // Refresh 可能替换 SelectedItems 实例，重新取一次。
            var items = TracksGrid.SelectedItems;
            if (items is null) return;

            // 只补回仍在列表里的行；不再无条件 Clear 整个选中集合。
            foreach (var item in previous)
            {
                if (item is TrackRowViewModel row && Vm?.Tracks.Contains(row) != true) continue;
                if (!items.Contains(item))
                    items.Add(item);
            }

            if (current is not null &&
                Vm?.Tracks.Contains(current) == true &&
                !ReferenceEquals(TracksGrid.SelectedItem, current))
                TracksGrid.SelectedItem = current;
        }
        finally
        {
            Vm?.EndSelectionRestore();
        }
    }

    private void RestoreSort()
    {
        if (Vm is null) return;
        if (!TrackColumns.TryParseSortField(Vm.Settings.Ui.SortColumn, out _)) return;

        var column = TracksGrid.Columns
            .FirstOrDefault(c => string.Equals(c.Tag as string, Vm.Settings.Ui.SortColumn, StringComparison.Ordinal));
        if (column is null) return;

        column.Sort(Vm.Settings.Ui.SortDescending
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is null) return;

        var items = e.DataTransfer.TryGetFiles();
        if (items is null) return;

        var paths = items
            .Select(i => i.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();

        if (paths.Count > 0) await Vm.AddPathsAsync(paths);
    }

    private async void OnTracksKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;

        var selected = TracksGrid.SelectedItems?.OfType<TrackRowViewModel>().ToList() ?? [];
        if (selected.Count == 0) return;

        if (e.Key == Key.Delete)
        {
            Vm.RemoveRange(selected);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            try
            {
                if (clipboard is not null) await clipboard.SetTextAsync(BuildTsv(selected));
                Vm.StatusText = Localizer.F("Status.Copied", selected.Count);
            }
            catch
            {
                Vm.StatusText = Localizer.T("Status.CopyFailed");
            }

            e.Handled = true;
        }
    }

    /// <summary>列表右键：单选与多选分别给出菜单；右键未选中的行时先切换为单行选中。</summary>
    private void OnTracksContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm) return;

        var row = (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        if (row?.DataContext is TrackRowViewModel track && !TracksGrid.SelectedItems.Contains(track))
        {
            TracksGrid.SelectedItems.Clear();
            TracksGrid.SelectedItems.Add(track);
            TracksGrid.SelectedItem = track;
            vm.SelectedTrack = track;
        }

        var selected = TracksGrid.SelectedItems?.OfType<TrackRowViewModel>().ToList() ?? [];
        if (selected.Count == 0) return;

        var items = selected.Count > 1 ? BuildMultiTrackMenu(selected) : BuildSingleTrackMenu(selected[0]);
        var flyout = new MenuFlyout
        {
            ItemsSource = items,
            Placement = PlacementMode.Pointer,
        };
        flyout.ShowAt(TracksGrid);
        e.Handled = true;
    }

    private IReadOnlyList<object> BuildSingleTrackMenu(TrackRowViewModel row)
    {
        var vm = Vm;
        if (vm is null) return [];

        return
        [
            TrackMenu(Localizer.T("Menu.File.SaveCurrent"), () => vm.SaveSelectedCommand.Execute(null)),
            TrackMenu(Localizer.T("Toolbar.TagSearch"), () => OnTagSearch(null, new RoutedEventArgs())),
            TrackMenu(Localizer.T("Toolbar.Rename"), () => OnRename(null, new RoutedEventArgs())),
            TrackMenu(Localizer.T("Toolbar.Lyrics"), () => OnLyrics(null, new RoutedEventArgs())),
            TrackMenu(Localizer.T("Toolbar.Cover"), () => OnCover(null, new RoutedEventArgs())),
            TrackMenu(Localizer.T("Toolbar.History"), () => OnHistory(null, new RoutedEventArgs())),
            new Separator(),
            TrackMenu(Localizer.T("Menu.Tools.Play"), () => _ = vm.OpenExternallyAsync(row)),
            TrackMenu(Localizer.T("Menu.Tools.BatchEdit"), () => _ = TrackDialogs.ShowBatchEditAsync(this, vm, [row])),
            new Separator(),
            TrackMenu(Localizer.T("Menu.Edit.Remove"), () => vm.RemoveSelectedCommand.Execute(null)),
        ];
    }

    private IReadOnlyList<object> BuildMultiTrackMenu(IReadOnlyList<TrackRowViewModel> rows)
    {
        var vm = Vm;
        if (vm is null) return [];

        return
        [
            TrackMenu(Localizer.T("Context.SaveSelected"), () => _ = vm.SaveSelectedRowsAsync(rows)),
            TrackMenu(Localizer.T("Context.AutoMatchSelected"), () => _ = ShowAutoMatchAsync(rows)),
            TrackMenu(Localizer.T("Context.AlbumMatchSelected"), () => _ = ShowAlbumMatchAsync(rows)),
            TrackMenu(Localizer.T("Menu.Tools.BatchEdit"), () => _ = TrackDialogs.ShowBatchEditAsync(this, vm, rows)),
            TrackMenu(Localizer.T("Context.HealthSelected"), () => _ = TrackDialogs.ShowHealthAsync(this, vm, rows)),
            TrackMenu(Localizer.T("Menu.Edit.ClearTags"), () => _ = vm.ClearTagsAsync(rows)),
            new Separator(),
            TrackMenu(Localizer.T("Context.RemoveSelected"), () => vm.RemoveRange(rows)),
        ];
    }

    private static MenuItem TrackMenu(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>复制为 TSV，列集合跟随当前可见列。</summary>
    private string BuildTsv(IEnumerable<TrackRowViewModel> rows)
    {
        static string Clean(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.AsSpan().IndexOfAny('\t', '\r', '\n') < 0) return value;

            var builder = new StringBuilder(value.Length);
            foreach (var ch in value)
                builder.Append(ch is '\t' or '\r' or '\n' ? ' ' : ch);
            return builder.ToString();
        }

        var ids = TracksGrid.Columns
            .OrderBy(c => c.DisplayIndex)
            .Where(c => c.IsVisible && c.Tag is string)
            .Select(c => (string)c.Tag!)
            .ToList();

        var builder = new StringBuilder();
        builder.AppendLine(string.Join('\t', ids.Select(id => Localizer.T(TrackColumns.LabelKey(id)))));

        foreach (var row in rows)
        {
            builder.AppendLine(string.Join('\t', ids.Select(id => Clean(CellValue(row, id)))));
        }

        return builder.ToString();
    }

    private static string CellValue(TrackRowViewModel row, string id) => id switch
    {
        TrackColumns.FileName => row.FileName,
        TrackColumns.Title => row.Title ?? "",
        TrackColumns.Artist => row.Artist ?? "",
        TrackColumns.Album => row.Album ?? "",
        TrackColumns.AlbumArtist => row.AlbumArtist ?? "",
        TrackColumns.Year => row.YearText ?? "",
        TrackColumns.Track => row.TrackText ?? "",
        TrackColumns.Disc => row.DiscText ?? "",
        TrackColumns.Genre => row.Genre ?? "",
        TrackColumns.Duration => row.DurationText,
        TrackColumns.Size => row.SizeText,
        TrackColumns.Format => row.FormatText,
        TrackColumns.Bitrate => row.BitrateText,
        TrackColumns.SampleRate => row.SampleRateText,
        TrackColumns.Channels => row.ChannelsText,
        TrackColumns.Modified => row.ModifiedText,
        TrackColumns.Created => row.CreatedText,
        TrackColumns.Status => row.StatusText,
        _ => "",
    };

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        try
        {
            var files = await Platform.PlatformServices.FilePicker.PickFilesAsync(this);
            if (files.Count > 0) await vm.AddFilesAsync(files);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.ImportFailed", ex.Message);
            vm.Notify(Localizer.T("Notify.ImportTitle"), vm.StatusText, PlatformNotificationSeverity.Error);
        }
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        try
        {
            var files = await Platform.PlatformServices.FilePicker.PickFolderAsync(this, vm.CanHandle);
            if (files.Count > 0) await vm.AddFilesAsync(files);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.FolderScanFailed", ex.Message);
            vm.Notify(Localizer.T("Notify.ImportTitle"), vm.StatusText, PlatformNotificationSeverity.Error);
        }
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e)
    {
        _pendingFilter = FilterBox.Text ?? "";
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void OnFocusFilter(object? sender, RoutedEventArgs e) => FilterBox.Focus();

    private async void OnSaveAll(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.SaveAllWithPreviewAsync(this, vm);
    }

    private async void OnClearTags(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.AllTracks.Count == 0) return;

        var dialog = new ConfirmDialog(
            Localizer.T("Dialog.ClearTagsConfirm"),
            Localizer.F("ClearTags.ConfirmMessage", vm.AllTracks.Count),
            Localizer.T("Menu.Edit.ClearTags"));
        if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.ClearTagsConfirm"), 480, 280) is true)
            await vm.ClearTagsAsync();
    }

    private async void OnReload(object? sender, RoutedEventArgs e) => await ReloadWithConfirmAsync();

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F5) return;
        e.Handled = true;
        await ReloadWithConfirmAsync();
    }

    private async Task ReloadWithConfirmAsync()
    {
        if (Vm is not { } vm) return;
        if (vm.IsBusy) return;

        if (vm.HasUnsavedChanges)
        {
            var dialog = new ConfirmDialog(
                Localizer.T("Dialog.ReloadConfirm"),
                Localizer.T("Reload.ConfirmMessage"),
                Localizer.T("Menu.Edit.Reload"));
            if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.ReloadConfirm"), 480, 280) is not true)
                return;
        }

        await vm.ReloadCommand.ExecuteAsync(null);
    }

    private static ISafeNamePolicy PlatformSafeNamePolicy() =>
        OperatingSystem.IsWindows() ? new WindowsSafeNamePolicy() : new PortableSafeNamePolicy();

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.AllTracks.Count == 0)
        {
            Vm.StatusText = Localizer.T("Status.EmptyList");
            return;
        }

        // 传快照：对话框存续期间列表可能被后台导入并发修改。
        var dialog = new RenameDialog(Vm.AllTracks.ToList(), PlatformSafeNamePolicy(), Vm.HistoryStore);
        var result = await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.Rename"), 780, 640);
        if (result is true && dialog.ResultMessage is { Length: > 0 } message)
        {
            Vm.StatusText = message;
            Vm.Notify(Localizer.T("Notify.RenameTitle"), message, PlatformNotificationSeverity.Success);
        }
        Vm.RefreshSort();
    }

    private async void OnAutoMatch(object? sender, RoutedEventArgs e) => await ShowAutoMatchAsync(null);

    /// <summary>rows 为 null 时处理全部；多选右键时只处理选中行。</summary>
    private Task ShowAutoMatchAsync(IReadOnlyList<TrackRowViewModel>? rows) =>
        Vm is { } vm ? TrackDialogs.ShowAutoMatchAsync(this, vm, rows ?? vm.AllTracks.ToList()) : Task.CompletedTask;

    private async void OnAlbumMatch(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            await TrackDialogs.ShowAlbumMatchAsync(this, vm, vm.AllTracks.ToList());
    }

    private Task ShowAlbumMatchAsync(IReadOnlyList<TrackRowViewModel> rows) =>
        Vm is { } vm ? TrackDialogs.ShowAlbumMatchAsync(this, vm, rows) : Task.CompletedTask;

    private async void OnReviewQueue(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await TrackDialogs.ShowMatchReviewAsync(this, vm);
    }

    private async void OnBatchEdit(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await TrackDialogs.ShowBatchEditAsync(this, vm, vm.AllTracks.ToList());
    }

    private async void OnHealth(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await TrackDialogs.ShowHealthAsync(this, vm, vm.AllTracks.ToList());
    }

    private async void OnMojibake(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await TrackDialogs.ShowMojibakeAsync(this, vm, vm.AllTracks.ToList());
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

    private async void OnTagsToTraditional(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertTagsAsync(toTraditional: true);
    }

    private async void OnTagsToSimplified(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertTagsAsync(toTraditional: false);
    }

    private async void OnNamesToTraditional(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertFileNamesAsync(toTraditional: true, PlatformSafeNamePolicy());
    }

    private async void OnNamesToSimplified(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ConvertFileNamesAsync(toTraditional: false, PlatformSafeNamePolicy());
    }

    private async void OnExtractCovers(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.ExtractCoversAsync();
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
        if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.TagSearch"), 940, 640) is true && dialog.Selected is { } candidate)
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
        if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.Lyrics"), 860, 680) is true)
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
        if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.Cover"), 820, 600) is not true) return;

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
        await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.History"), 820, 560);
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        var dialog = new SettingsDialog(Vm.Settings, Vm.Search.Sources);
        if (await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.Settings"), 760, 840) is true)
            Vm.SaveSettings();
    }

    private void OnToggleTheme(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is not { } app) return;

        var next = ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
        app.RequestedThemeVariant = next;

        if (Vm is { } vm)
        {
            vm.Settings.Ui.Theme = next == ThemeVariant.Dark ? "Dark" : "Light";
            vm.SaveSettings();
        }
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        var dialog = new InfoDialog(Localizer.T("App.AboutTitle"), AboutContent.Create(this));
        await ModalHost.ShowAsync(this, dialog, Localizer.T("App.AboutTitle"), 500, 430);
    }

    private async void OnCheckUpdates(object? sender, RoutedEventArgs e) => await _updates.ShowManualAsync(this);

    private void OnExit(object? sender, RoutedEventArgs e)
    {
        // 与托盘退出同一路径：标记「想退出」，避免被 OnClosing 当作普通关闭而最小化到托盘。
        _closingForExit = true;
        Close();
    }

    /// <summary>有未保存修改时先确认；保存失败则留在当前窗口。开启「关闭到托盘」且没有未保存修改时改为隐藏窗口。</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_exitPromptOpen)
        {
            // 确认框仍在等待用户选择时再次触发关闭：必须取消，不能放行丢失修改。
            e.Cancel = true;
            return;
        }

        if (_forceClose || Vm is not { HasUnsavedChanges: true } vm)
        {
            // 只在用户主动关闭窗口时隐藏到托盘；应用退出/系统关机/所有者关闭必须真正关闭。
            if (!_forceClose && !_exitPromptOpen && !_closingForExit &&
                e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined &&
                Vm?.Settings.Ui.CloseToTray == true && TryHideToTray())
            {
                e.Cancel = true;
                return;
            }

            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        _ = ConfirmExitAsync(vm);
    }

    /// <summary>隐藏窗口并激活托盘图标；平台没有托盘实现时返回 false，让关闭照常进行（否则窗口再也找不回来）。</summary>
    private bool TryHideToTray()
    {
        if (!EnsureTrayIcon()) return false;

        Hide();
        _trayIcon!.IsVisible = true;
        return true;
    }

    private bool EnsureTrayIcon()
    {
        if (_trayIcon is not null) return true;
        if (Application.Current is not { } app) return false;

        var show = new NativeMenuItem(Localizer.T("Tray.Show"));
        show.Click += (_, _) => RestoreFromTray();

        var exit = new NativeMenuItem(Localizer.T("Tray.Exit"));
        exit.Click += (_, _) => ExitFromTray();

        WindowIcon windowIcon;
        using (var iconStream = Avalonia.Platform.AssetLoader.Open(
                   new Uri("avares://Melotag.UI/Assets/melotag-tray.png")))
            windowIcon = new WindowIcon(iconStream);

        _trayShowItem = show;
        _trayExitItem = exit;
        var icon = new TrayIcon
        {
            Icon = windowIcon,
            ToolTipText = Localizer.T("App.Name"),
            Menu = new NativeMenu { show, new NativeMenuItemSeparator(), exit },
            IsVisible = false,
        };
        icon.Clicked += (_, _) => RestoreFromTray();

        var icons = new TrayIcons();
        try
        {
            // 平台没有托盘实现（或初始化抛错）时回滚已注册的图标，让关闭照常进行，避免窗口再也找不回来。
            TrayIcon.SetIcons(app, icons);
            icons.Add(icon);

            if (icon.NativeMenuExporter is null)
            {
                icons.Remove(icon);
                icon.Dispose();
                return false;
            }

            _trayIcon = icon;
            return true;
        }
        catch (Exception)
        {
            try
            {
                icons.Remove(icon);
                icon.Dispose();
                TrayIcon.SetIcons(app, new TrayIcons());
            }
            catch (Exception)
            {
                // 清理失败不影响关闭流程。
            }

            return false;
        }
    }

    private void RestoreFromTray()
    {
        if (_trayIcon is not null) _trayIcon.IsVisible = false;

        Show();
        Activate();
    }

    /// <summary>托盘菜单的退出：先恢复窗口，再走正常关闭流程（有未保存修改时仍然要确认）。</summary>
    private void ExitFromTray()
    {
        RestoreFromTray();
        _closingForExit = true;
        Close();
    }

    private async Task ConfirmExitAsync(MainWindowViewModel vm)
    {
        if (_exitPromptOpen) return;
        _exitPromptOpen = true;
        try
        {
            var dialog = new ExitConfirmDialog(vm.UnsavedCount);
            var result = await ModalHost.ShowAsync(this, dialog, Localizer.T("Dialog.ExitConfirm"), 520, 340);

            if (result is not ExitChoice choice || choice == ExitChoice.Cancel)
            {
                _closingForExit = false;
                return;
            }

            if (choice == ExitChoice.SaveAndExit)
            {
                await vm.SaveUnsavedAsync();
                // 保存失败/被其他操作占用时不要静默丢掉修改。
                if (vm.HasUnsavedChanges)
                {
                    _closingForExit = false;
                    return;
                }
            }

            _forceClose = true;
            // 必须先释放确认框占位，否则 Close() 触发的 OnClosing 会把本次退出当成
            // “确认框仍打开时再次关闭”而取消，导致保存并退出/不保存退出都没反应。
            _exitPromptOpen = false;
            Close();
        }
        finally
        {
            _exitPromptOpen = false;
        }
    }

    private void LocalizeTray()
    {
        if (_trayShowItem is not null) _trayShowItem.Header = Localizer.T("Tray.Show");
        if (_trayExitItem is not null) _trayExitItem.Header = Localizer.T("Tray.Exit");
        if (_trayIcon is not null) _trayIcon.ToolTipText = Localizer.T("App.Name");
    }

    protected override void OnClosed(EventArgs e)
    {
        Localizer.Instance.LanguageChanged -= LocalizeColumns;
        Localizer.Instance.LanguageChanged -= LocalizeTray;
        _trayShowItem = null;
        _trayExitItem = null;
        _trayIcon?.Dispose();
        _trayIcon = null;

        if (Vm is { } vm)
        {
            vm.SortRefreshRequested -= OnSortRefreshRequested;
            vm.SaveSettings();
            // 退订全局语言事件并取消仍在跑的导入/匹配，避免 VM 比窗口活得更久。
            vm.Dispose();
        }

        base.OnClosed(e);
    }
}
