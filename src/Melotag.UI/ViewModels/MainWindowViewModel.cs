namespace Melotag.UI.ViewModels;

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melotag.Core.Abstractions;
using Melotag.Core.Edit;
using Melotag.Core.Files;
using Melotag.Core.Health;
using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.Core.Rename;
using Melotag.Core.Services;
using Melotag.Core.Sources;
using Melotag.Core.Text;
using Melotag.Storage;
using Melotag.UI.Dialogs;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.Views;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly ITagStore _tagStore;
    private readonly TagSearchService _search;
    private readonly CoverService _covers;
    private readonly IHistoryStore _historyStore;
    private readonly ISettingsStore _settingsStore;
    private readonly IPlatformHost _host;
    private readonly List<TrackRowViewModel> _all = [];

    /// <summary>分批读取，边读边显示；每批之间让出 UI 线程。</summary>
    private const int LoadBatchSize = 40;

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _autoMatchCts;
    private CancellationTokenSource? _convertCts;
    private int _operationVersion;
    private TrackSortField? _sortField;

    // 批量操作守卫：重复点击直接返回，避免两次操作并发写同一批文件。
    private bool _isSaving;
    private bool _isConverting;

    /// <summary>批量匹配/抓封面/抓歌词进行中；状态栏的取消按钮据此显示。</summary>
    [ObservableProperty] private bool isAutoMatching;

    /// <summary>是否有批量流程占用写入门闩（自动匹配 / 抓取封面歌词 / 保存）；模态流程据此避免并发写同一批行。</summary>
    public bool IsBusy => IsAutoMatching || _isSaving || _isConverting || IsLoading;

    /// <summary>正在把标签恢复/写回文件；退出流程必须避开，避免中断写入。</summary>
    public bool IsSaving => _isSaving;

    partial void OnIsAutoMatchingChanged(bool value) => OnPropertyChanged(nameof(IsBusy));
    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsBusy));

    private readonly List<MatchResult> _reviewQueue = [];
    private OverwriteRule _reviewRule = OverwriteRule.Replace;

    private TrackRowViewModel? _previewRow;
    private bool _disposed;

    /// <summary>列表数据变化后请求桌面刷新表头排序箭头（移动端不订阅）。</summary>
    public event Action? SortRefreshRequested;

    public MainWindowViewModel(
        ITagStore tagStore,
        TagSearchService search,
        CoverService covers,
        IHistoryStore historyStore,
        ISettingsStore settingsStore,
        AppSettings settings,
        IPlatformHost? host = null)
    {
        _tagStore = tagStore;
        _search = search;
        _covers = covers;
        _historyStore = historyStore;
        _settingsStore = settingsStore;
        _host = host ?? new FileSystemPlatformHost();
        Settings = settings;

        _sortField = ParseSortField(settings.Ui.SortColumn);
        SortOptions = BuildSortOptions();
        Progress.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationProgressViewModel.IsActive))
            {
                OnPropertyChanged(nameof(StatusBarText));
                OnPropertyChanged(nameof(HasStatusBarText));
            }
        };

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        StatusText = Localizer.T("Status.Ready");
        UpdateCounts();
    }

    private void OnLanguageChanged()
    {
        foreach (var row in _all)
            row.RefreshLocalizedText();

        SortOptions = BuildSortOptions();
        OnPropertyChanged(nameof(SortOptions));
        UpdateCounts();
        OnPropertyChanged(nameof(AppVersionText));
        StatusText = Localizer.T("Status.Ready");
    }

    private static TrackSortField? ParseSortField(string? id) =>
        TrackColumns.TryParseSortField(id, out var field) ? field : null;

    private static IReadOnlyList<SortOption> BuildSortOptions() =>
        TrackColumns.All
            .Select(id => new SortOption(
                Enum.Parse<TrackSortField>(id),
                Localizer.T(TrackColumns.LabelKey(id))))
            .ToList();

    private CoverResult? PrepareCover(byte[] bytes) =>
        _covers.Prepare(
            bytes,
            Settings.Pictures.KeepOriginal,
            Settings.Pictures.MaxWidth,
            Settings.Pictures.MaxHeight,
            Settings.Pictures.MaxSizeKb,
            Settings.Pictures.AllowedFormats);

    public AppSettings Settings { get; }
    public TagSearchService Search => _search;
    public IHistoryStore HistoryStore => _historyStore;
    public IPlatformHost Platform => _host;

    /// <summary>供文件夹导入时按扩展名过滤。</summary>
    public bool CanHandle(string extension) => _tagStore.CanHandle(extension);

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];
    public IReadOnlyList<TrackRowViewModel> AllTracks => _all;

    /// <summary>状态栏版本号，避免在 XAML 里硬编码。</summary>
    public string AppVersionText => UI.AppInfo.VersionLine();

    /// <summary>批量操作进度；前台弹窗与状态栏胶囊共用这一份状态。</summary>
    public OperationProgressViewModel Progress { get; } = new();

    private IPlatformProgressNotification? _platformProgress;

    /// <summary>直接把通知交给系统通知组件；平台未注入时静默降级。</summary>
    public void Notify(
        string title,
        string message,
        PlatformNotificationSeverity severity = PlatformNotificationSeverity.Info)
    {
        if (!Settings.Ui.NotificationsEnabled) return;
        if (PlatformServices.Notifications is not { } system) return;

        var statusAtSend = StatusText;
        var matchesStatus = string.Equals(message, statusAtSend, StringComparison.Ordinal);
        if (matchesStatus)
            SetStatusCoveredByNotification(true);

        _ = SendSystemNotificationAsync(system, title, message, severity, statusAtSend, matchesStatus);
    }

    private void SetStatusCoveredByNotification(bool covered)
    {
        if (_statusCoveredByNotification == covered) return;
        _statusCoveredByNotification = covered;
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(HasStatusBarText));
    }

    private async Task SendSystemNotificationAsync(
        IPlatformNotifications system, string title, string message,
        PlatformNotificationSeverity severity, string statusAtSend, bool matchesStatus)
    {
        var shown = false;
        try
        {
            shown = await system.ShowAsync(title, message, severity);
        }
        catch
        {
            // 系统通知是增强能力，失败不能影响主流程。
        }

        // 隐藏的状态只由成功通知覆盖；通知失败（权限被拒、平台不可用、抛异常）
        // 时在状态栏重新显示同一条结果。
        if (shown || !matchesStatus) return;
        if (!string.Equals(StatusText, statusAtSend, StringComparison.Ordinal)) return;
        SetStatusCoveredByNotification(false);
    }

    private void StartProgress(string title, int total)
    {
        DisposePlatformProgress();
        Progress.Start(title, total, CancelAutoMatch);
        _platformProgress = Settings.Ui.NotificationsEnabled
            ? PlatformServices.Notifications?.CreateProgressNotification()
            : null;
        UpdatePlatformProgress();
    }

    private void ReportProgress(int completed, string detail, string? secondary = null)
    {
        Progress.Report(completed, detail, secondary);
        UpdatePlatformProgress();
    }

    private void UpdatePlatformProgress()
    {
        _platformProgress?.Update(
            Progress.Title, Progress.Detail, Progress.Secondary,
            Progress.Completed, Progress.Total, Progress.Percent, Progress.IsIndeterminate);
    }

    private void FinishProgress()
    {
        if (Progress.IsActive)
            Progress.Finish();
        var platform = _platformProgress;
        _platformProgress = null;
        if (platform is null) return;
        try
        {
            platform.Finish();
        }
        finally
        {
            platform.Dispose();
        }
    }

    private void DisposePlatformProgress()
    {
        var platform = _platformProgress;
        _platformProgress = null;
        platform?.Dispose();
    }

    /// <summary>移动端排序面板的字段列表（标签随语言刷新）。</summary>
    public IReadOnlyList<SortOption> SortOptions { get; private set; } = [];

    public TrackSortField? SortField => _sortField;

    public bool SortDescending => Settings.Ui.SortDescending;

    /// <summary>正在增量调整 Tracks 顺序；移动端据此避免 Move 事件导致的详情页误关闭。</summary>
    public bool IsReordering { get; private set; }

    /// <summary>设置排序字段并立即重排列表；null 表示恢复导入顺序。</summary>
    public void SetSort(TrackSortField? field, bool descending)
    {
        _sortField = field;
        Settings.Ui.SortColumn = field?.ToString() ?? "";
        Settings.Ui.SortDescending = field is not null && descending;
        OnPropertyChanged(nameof(SortField));
        OnPropertyChanged(nameof(SortDescending));
        ApplyFilter();
        SaveSettings();
    }

    /// <summary>行内容被外部操作修改后，重新应用过滤/排序并通知桌面刷新原生排序。</summary>
    public void RefreshSort() => ReapplyView();

    [ObservableProperty] private TrackRowViewModel? selectedTrack;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private string countText = "";
    [ObservableProperty] private string filterText = "";
    [ObservableProperty] private bool isLoading;

    private bool _statusCoveredByNotification;

    /// <summary>
    /// 底部状态栏文案：进度进行中由进度胶囊/弹窗/系统通知展示，操作结果已交给系统通知时不再重复显示，
    /// 只保留尚未被进度或系统通知覆盖的加载进度、选择提示等状态。
    /// </summary>
    public string StatusBarText => Progress.IsActive || _statusCoveredByNotification ? "" : StatusText;

    public bool HasStatusBarText => StatusBarText.Length > 0;

    partial void OnStatusTextChanged(string value)
    {
        _statusCoveredByNotification = string.IsNullOrWhiteSpace(value) ||
            string.Equals(value, Localizer.T("Status.Ready"), StringComparison.Ordinal);
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(HasStatusBarText));
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedTrackChanged(TrackRowViewModel? oldValue, TrackRowViewModel? newValue)
    {
        SyncCoverPreview(newValue);
    }

    /// <summary>只让当前选中项持有详情大图；重复选中同一行时不再重新解码。</summary>
    private void SyncCoverPreview(TrackRowViewModel? target)
    {
        if (ReferenceEquals(_previewRow, target)) return;

        _previewRow?.ReleaseCoverPreview();
        target?.RequestCoverPreview();
        _previewRow = target;
    }

    [RelayCommand]
    private void CancelLoad()
    {
        // 取消当前导入/重载/自动匹配/转换，并让仍在扫描目录的旧请求失效。
        _operationVersion++;
        CancelActiveLoad();
        CancelAutoMatch();
        CancelConvert();
        _loadCts = null;
        IsLoading = false;
        StatusText = Localizer.T("Status.LoadingCanceled");
        ReapplyView();
    }

    private void CancelActiveLoad() => Cancel(_loadCts);

    [RelayCommand]
    private void CancelAutoMatch() => Cancel(_autoMatchCts);

    private void CancelConvert() => Cancel(_convertCts);

    private static void Cancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 旧操作已经结束并释放了令牌源。
        }
    }

    /// <summary>窗口关闭时退订全局事件并释放仍占用的令牌源/位图。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        CancelActiveLoad();
        CancelAutoMatch();
        CancelConvert();
        DisposePlatformProgress();

        foreach (var row in _all)
            row.Dispose();
    }

    /// <summary>桌面入口：把路径展开成文件句柄（目录递归枚举），再走 <see cref="AddFilesAsync"/>。</summary>
    public async Task AddPathsAsync(IEnumerable<string> paths, bool recursive = true)
    {
        var list = paths.ToList();
        var version = ++_operationVersion;
        CancelActiveLoad();
        IsLoading = true;
        StatusText = Localizer.T("Status.FolderScanning");

        try
        {
            List<IFileHandle> candidates;
            try
            {
                candidates = await Task.Run(() =>
                {
                    var result = new List<IFileHandle>();
                    foreach (var path in list)
                    {
                        if (Directory.Exists(path))
                        {
                            foreach (var file in EnumerateAudioFiles(path, recursive))
                                result.Add(new PhysicalFileHandle(file));
                        }
                        else if (File.Exists(path))
                        {
                            result.Add(new PhysicalFileHandle(path));
                        }
                    }

                    return result;
                });
            }
            catch (Exception ex) when (IsScanFailure(ex))
            {
                // 目录被删除/无权限/路径非法：给出可见提示，不能把界面留在“正在加载”。
                if (version != _operationVersion) return;

                IsLoading = false;
                StatusText = Localizer.F("Status.FolderScanFailed", ex.Message);
                Notify(Localizer.T("Notify.ImportTitle"), StatusText, PlatformNotificationSeverity.Error);
                return;
            }

            // 目录扫描期间又来了新的导入/重载/取消请求：旧扫描结果不能覆盖新状态。
            if (version != _operationVersion) return;

            await AddFilesCoreAsync(candidates, version);
        }
        finally
        {
            // 已经被新操作取代时由新操作负责 IsLoading，这里不能误清。
            if (version == _operationVersion)
                IsLoading = false;
        }
    }

    /// <summary>扫描目录时应当转成用户提示（而不是崩溃）的异常集合。</summary>
    private static bool IsScanFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException;

    /// <summary>平台无关入口：接收已经展开好的文件句柄（Android SAF 用这个）。</summary>
    public async Task AddFilesAsync(IEnumerable<IFileHandle> files)
    {
        // 先去掉已存在的文件，避免一次纯重复导入取消正在进行的导入。
        var todo = CollectNewFiles(files);
        if (todo.Count == 0)
        {
            // 已有导入在跑时不要把「正在加载」状态覆盖成「没有新文件」。
            if (!IsLoading)
                StatusText = Localizer.T("Status.NoNewFiles");
            return;
        }

        var version = ++_operationVersion;
        CancelActiveLoad();

        try
        {
            await LoadInBatchesAsync(todo, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 平台选择器（SAF）给出的句柄可能在读取时失效，不能让它冒泡到 async void 事件处理。
            if (version == _operationVersion)
            {
                IsLoading = false;
                StatusText = Localizer.F("Status.ImportFailed", ex.Message);
                Notify(Localizer.T("Notify.ImportTitle"), StatusText, PlatformNotificationSeverity.Error);
            }
        }
    }

    private async Task AddFilesCoreAsync(IEnumerable<IFileHandle> files, int version)
    {
        if (version != _operationVersion) return;

        var current = version == _operationVersion;
        try
        {
            var todo = CollectNewFiles(files);
            if (todo.Count == 0)
            {
                if (version != _operationVersion) return;
                StatusText = Localizer.T("Status.NoNewFiles");
                return;
            }

            await LoadInBatchesAsync(todo, version);
            current = version == _operationVersion;
        }
        catch (OperationCanceledException)
        {
            // 取消由 LoadInBatchesAsync 内部记账，这里只保证状态复位。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            current = version == _operationVersion;
            if (current)
            {
                StatusText = Localizer.F("Status.ImportFailed", ex.Message);
                Notify(Localizer.T("Notify.ImportTitle"), StatusText, PlatformNotificationSeverity.Error);
            }
        }
        finally
        {
            // 被新操作取代时由新操作维护 IsLoading，不能在这里误清。
            if (current && version == _operationVersion)
                IsLoading = false;
        }
    }

    private List<IFileHandle> CollectNewFiles(IEnumerable<IFileHandle> files)
    {
        var known = _all.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var todo = new List<IFileHandle>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (!_tagStore.CanHandle(file.Extension)) continue;
            if (known.Contains(file.Key) || !seen.Add(file.Key)) continue;
            todo.Add(file);
        }

        return todo;
    }

    /// <summary>分批读取并增量更新列表；旧批次在合并前会检查操作版本，已取消/被取代时不落表。</summary>
    private async Task LoadInBatchesAsync(IReadOnlyList<IFileHandle> todo, int version)
    {
        CancelActiveLoad();
        using var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        IsLoading = true;
        var loaded = 0;
        var failed = 0;
        var canceled = false;
        var current = true;
        // 过滤词只归一化一次，避免每行重复 Trim。
        var filter = FilterText?.Trim() ?? "";

        try
        {
            StatusText = Localizer.F("Status.LoadingFiles", todo.Count);

            for (var offset = 0; offset < todo.Count; offset += LoadBatchSize)
            {
                if (token.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }

                var slice = new List<IFileHandle>(Math.Min(LoadBatchSize, todo.Count - offset));
                for (var i = offset; i < todo.Count && i < offset + LoadBatchSize; i++)
                    slice.Add(todo[i]);

                var results = await Task.Run(() => slice.Select(h => SafeRead(h, token)).ToList(), token);

                // 这一批读取完成前可能已被新操作取代或取消，结果必须整批丢弃。
                if (token.IsCancellationRequested ||
                    version != _operationVersion ||
                    !ReferenceEquals(_loadCts, cts))
                {
                    canceled = true;
                    break;
                }

                foreach (var item in results)
                {
                    var row = new TrackRowViewModel(item, Remove, _tagStore.ReadPictures);
                    _all.Add(row);

                    if (MatchesFilter(row, filter)) Tracks.Add(row);

                    if (item.Status == TrackStatus.Loaded) loaded++;
                    else if (item.Status is TrackStatus.Failed or TrackStatus.Skipped) failed++;
                }

                UpdateCounts();
                StatusText = Localizer.F("Status.LoadingProgress", offset + slice.Count, todo.Count);
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        finally
        {
            current = version == _operationVersion && ReferenceEquals(_loadCts, cts);
            if (ReferenceEquals(_loadCts, cts))
                _loadCts = null;
            if (current)
                IsLoading = false;
        }

        if (!current) return;

        ApplyFilter();

        StatusText = canceled
            ? Localizer.T("Status.LoadingCanceled")
            : Localizer.F("Status.LoadedFiles", loaded, failed);
        Notify(
            Localizer.T("Notify.ImportTitle"),
            StatusText,
            canceled ? PlatformNotificationSeverity.Warning : failed > 0 ? PlatformNotificationSeverity.Warning : PlatformNotificationSeverity.Success);
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (_all.Count == 0) return;
        if (IsBusy) return;

        var version = ++_operationVersion;
        CancelActiveLoad();
        using var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        var pairs = _all
            .Select(row => (Row: row, Handle: row.Source ?? (IFileHandle)new PhysicalFileHandle(row.Path)))
            .ToList();
        var existingRows = _all.ToHashSet(ReferenceEqualityComparer.Instance);

        IsLoading = true;
        var canceled = false;
        var current = true;
        try
        {
            StatusText = Localizer.T("Status.Reloading");

            for (var offset = 0; offset < pairs.Count; offset += LoadBatchSize)
            {
                if (token.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }

                var slice = pairs.Skip(offset).Take(LoadBatchSize).ToList();
                var results = await Task.Run(() =>
                {
                    foreach (var pair in slice)
                    {
                        try
                        {
                            // 句柄缓存了 FileInfo/SAF 查询结果，重读前必须刷新。
                            pair.Handle.RefreshMetadata();
                        }
                        catch
                        {
                            // 读取失败交给 SafeRead 标记该行，不阻断整批。
                        }
                    }

                    return slice.Select(p => SafeRead(p.Handle, token)).ToList();
                }, token);

                if (token.IsCancellationRequested ||
                    version != _operationVersion ||
                    !ReferenceEquals(_loadCts, cts))
                {
                    canceled = true;
                    break;
                }

                for (var i = 0; i < results.Count; i++)
                {
                    var row = slice[i].Row;
                    if (!existingRows.Contains(row) || row.IsDisposed) continue;

                    // 等待期间行被改名/换源时，旧句柄的结果不能覆盖新状态。
                    if (row.Source is { } currentHandle &&
                        !string.Equals(currentHandle.Key, slice[i].Handle.Key, StringComparison.Ordinal))
                        continue;

                    row.ApplyFrom(results[i]);
                }

                StatusText = Localizer.F("Status.LoadingProgress", offset + slice.Count, pairs.Count);
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        finally
        {
            current = version == _operationVersion && ReferenceEquals(_loadCts, cts);
            if (ReferenceEquals(_loadCts, cts))
                _loadCts = null;
            if (current)
                IsLoading = false;
        }

        if (!current) return;

        ReapplyView();

        StatusText = canceled ? Localizer.T("Status.LoadingCanceled") : Localizer.T("Status.Reloaded");
        Notify(
            Localizer.T("Notify.ReloadTitle"),
            StatusText,
            canceled ? PlatformNotificationSeverity.Warning : PlatformNotificationSeverity.Success);
    }

    [RelayCommand]
    private async Task SaveSelectedAsync()
    {
        // 与「保存全部」「自动匹配」共用写入门闩，避免同一文件被两个流程同时写。
        if (IsBusy) return;

        if (SelectedTrack is null)
        {
            StatusText = Localizer.T("Status.SelectFile");
            return;
        }

        _isSaving = true;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            await SaveRowsAsync([SelectedTrack]);
        }
        finally
        {
            _isSaving = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    public async Task SaveAllAsync()
    {
        // 重复点击/与自动匹配并发会同时写同一批文件：直接用守卫挡掉后来的请求。
        if (IsBusy) return;

        _isSaving = true;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            var rows = _all
                .Where(r => r.Status == TrackStatus.Modified || r.SaveFailed)
                .ToList();
            if (rows.Count == 0)
            {
                StatusText = Localizer.T("Status.NoSavableFiles");
                return;
            }

            await SaveRowsAsync(rows);
        }
        finally
        {
            _isSaving = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>尚未写回文件的修改行（退出确认与保存前预览用）。</summary>
    public IReadOnlyList<TrackRowViewModel> UnsavedRows =>
        _all.Where(r => r.Status == TrackStatus.Modified || r.SaveFailed).ToList();

    /// <summary>尚未写回文件的修改行数。</summary>
    public int UnsavedCount => UnsavedRows.Count;

    public bool HasUnsavedChanges => UnsavedCount > 0;

    /// <summary>保存所有尚未写回文件的修改行（退出确认用）。</summary>
    public Task SaveUnsavedAsync() => SaveSelectedRowsAsync(UnsavedRows);

    /// <summary>保存右键菜单里选中的多行（不是整个列表）。</summary>
    public async Task SaveSelectedRowsAsync(IEnumerable<TrackRowViewModel> selection)
    {
        if (IsBusy) return;

        var rows = selection
            .Where(r => r.Status != TrackStatus.Skipped && (r.Status != TrackStatus.Failed || r.SaveFailed))
            .ToList();
        if (rows.Count == 0)
        {
            StatusText = Localizer.T("Status.NoSavableFiles");
            return;
        }

        _isSaving = true;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            await SaveRowsAsync(rows);
        }
        finally
        {
            _isSaving = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    private async Task SaveRowsAsync(IReadOnlyList<TrackRowViewModel> rows)
    {
        var ok = 0;
        var failed = 0;

        foreach (var row in rows)
        {
            StatusText = Localizer.F("Status.Saving", row.FileName);
            var tags = row.ToTags();
            var options = new TagWriteOptions(
                Settings.Writing.Id3v2Version,
                Settings.Writing.KeepModifiedTime,
                Settings.Writing.WriteLyricsToTag,
                ReplacePictures: row.PicturesDirty);

            try
            {
                var handle = row.Source ?? (IFileHandle)new PhysicalFileHandle(row.Path);
                if (!handle.IsWritable)
                    throw new InvalidOperationException(Localizer.T("Status.ReadOnlyFile"));

                var previous = await Task.Run(() =>
                {
                    try { return _tagStore.Read(handle, includePictures: false).Tags; }
                    catch { return null; }
                });

                await Task.Run(() =>
                {
                    // 写入前刷新元数据：SAF 原文件被其他应用修改时丢弃旧缓存，避免整份旧缓存写回覆盖。
                    try { handle.RefreshMetadata(); } catch { }
                    _tagStore.Write(handle, tags, options);
                    try
                    {
                        // 写入可能改变文件大小，KeepModifiedTime 关闭时还会改变 mtime。
                        handle.RefreshMetadata();
                    }
                    catch
                    {
                        // 元数据刷新失败不应让已成功的写入变成失败。
                    }
                });
                if (previous is not null)
                {
                    try
                    {
                        // 历史是辅助功能：写失败不能把已经成功的标签写入标记成失败。
                        await Task.Run(() => _historyStore.AddSnapshot(row.Key, previous));
                    }
                    catch
                    {
                        // 忽略历史写入失败，标签本身已保存。
                    }
                }

                row.ApplyFrom(new TrackItem
                {
                    Path = row.Path,
                    DisplayName = row.FileName,
                    HasCover = row.HasCover || tags.Pictures.Count > 0,
                    ModifiedUtc = ModifiedUtcOf(handle),
                    CreatedUtc = handle.CreationTimeUtc,
                    Tags = tags,
                    Info = row.Info is { } info ? info with { SizeBytes = handle.Length } : FallbackInfo(handle),
                    Status = TrackStatus.Saved,
                    Source = handle,
                });
                ok++;
            }
            catch (Exception ex)
            {
                row.MarkSaveFailed();
                row.ErrorText = ex.Message;
                failed++;
            }
        }

        ReapplyView();

        StatusText = failed == 0
            ? Localizer.F("Status.Saved", ok)
            : Localizer.F("Status.SavedPartial", ok, failed);
        Notify(
            Localizer.T("Notify.SaveTitle"),
            StatusText,
            failed == 0
                ? PlatformNotificationSeverity.Success
                : ok == 0 ? PlatformNotificationSeverity.Error : PlatformNotificationSeverity.Warning);
    }

    public Task ClearTagsAsync() => ClearTagsAsync(_all);

    /// <summary>清空指定行的标签（右键多选菜单用）。</summary>
    public Task ClearTagsAsync(IEnumerable<TrackRowViewModel> selection)
    {
        if (IsBusy || IsLoading) return Task.CompletedTask;
        var rows = selection
            .Where(r => r.Status != TrackStatus.Skipped && (r.Status != TrackStatus.Failed || r.SaveFailed))
            .ToList();
        if (rows.Count == 0) return Task.CompletedTask;

        foreach (var row in rows)
        {
            // 清空标签需要连歌词一起清空（Replace 规则），默认 KeepExisting 会保留歌词。
            row.ApplyTags(new TrackTags(), OverwriteRule.Replace);
            row.ClearCover();
        }

        ReapplyView();
        StatusText = Localizer.F("Status.ClearedTags", rows.Count);
        return Task.CompletedTask;
    }

    /// <summary>从列表移除一行（只影响列表，不改文件）。</summary>
    public void Remove(TrackRowViewModel row)
    {
        var wasSelected = ReferenceEquals(SelectedTrack, row);
        var index = Tracks.IndexOf(row);

        _all.Remove(row);
        Tracks.Remove(row);
        row.Dispose();
        PurgeReviewQueue([row]);

        if (wasSelected)
        {
            // 移除选中行后选中原位置的下一行（已是末行则退回上一行），避免详情面板整块变空。
            SelectedTrack = Tracks.Count == 0
                ? null
                : Tracks[Math.Clamp(index, 0, Tracks.Count - 1)];
        }

        UpdateCounts();
        StatusText = Localizer.T("Status.RemovedFromList");
    }

    /// <summary>
    /// Android 退出时清空本次会话的文件状态。即使系统保留了进程，
    /// 再次打开也应该是空列表而不是上次的文件。
    /// </summary>
    public void ClearSessionForExit()
    {
        if (_isSaving) return;

        _operationVersion++;
        CancelActiveLoad();
        CancelAutoMatch();
        CancelConvert();
        DisposePlatformProgress();
        Progress.Finish();
        IsAutoMatching = false;
        IsLoading = false;
        ClearReviewQueue();
        RemoveRange(_all.ToList());
        SelectedTrack = null;
        FilterText = "";
        StatusText = Localizer.T("Status.Ready");
    }

    /// <summary>批量从列表移除（Delete 键）。</summary>
    public void RemoveRange(IEnumerable<TrackRowViewModel> rows)
    {
        var list = rows.Distinct().ToList();
        if (list.Count == 0) return;

        var removeSet = list.ToHashSet(ReferenceEqualityComparer.Instance);
        var previousSelected = SelectedTrack;
        var previousSelectedIndex = previousSelected is null ? -1 : Tracks.IndexOf(previousSelected);

        _all.RemoveAll(removeSet.Contains);
        for (var i = Tracks.Count - 1; i >= 0; i--)
            if (removeSet.Contains(Tracks[i]))
                Tracks.RemoveAt(i);

        foreach (var row in list)
            row.Dispose();

        PurgeReviewQueue(list);

        if (previousSelected is not null && removeSet.Contains(previousSelected))
        {
            SelectedTrack = Tracks.Count == 0
                ? null
                : Tracks[Math.Clamp(previousSelectedIndex, 0, Tracks.Count - 1)];
        }

        UpdateCounts();
        StatusText = list.Count == 1
            ? Localizer.T("Status.RemovedFromList")
            : Localizer.F("Status.RemovedMany", list.Count);
    }

    /// <summary>行被移除/销毁后，把指向这些行的待确认候选一并清出队列，避免对已销毁对象应用候选。</summary>
    private void PurgeReviewQueue(IReadOnlyCollection<TrackRowViewModel> removed)
    {
        if (_reviewQueue.Count == 0) return;

        var set = removed.ToHashSet();
        if (_reviewQueue.RemoveAll(result => set.Contains(result.Row)) == 0) return;

        OnPropertyChanged(nameof(HasReviewQueue));
    }

    [RelayCommand]
    private Task RemoveSelectedAsync()
    {
        if (SelectedTrack is null) return Task.CompletedTask;

        Remove(SelectedTrack);
        return Task.CompletedTask;
    }

    public Task ApplyCandidateAsync(TrackRowViewModel row, TagCandidate candidate, OverwriteRule rule, bool includeCover = true) =>
        ApplyCandidateAsync(row, candidate, new OverwriteOptions { Default = rule, PicturesRule = rule }, includeCover);

    public async Task ApplyCandidateAsync(
        TrackRowViewModel row,
        TagCandidate candidate,
        OverwriteOptions overwrite,
        bool includeCover = true,
        bool resort = true,
        bool spoolCoverToDisk = false,
        CancellationToken cancellationToken = default)
    {
        // 合并只涉及文本字段；不要为批量匹配把已暂存的封面额外读回内存。
        var merged = TagMerger.Merge(row.ToTags(includePictures: false), candidate.ToTags(), overwrite);
        row.ApplyTags(merged, overwrite.RuleFor(FieldKey.Lyrics));

        if (includeCover && ShouldApplyCover(row, overwrite) && !string.IsNullOrWhiteSpace(candidate.CoverUrl))
        {
            var source = _search.Find(candidate.SourceId);
            if (source is not null)
            {
                var bytes = await source.DownloadCoverAsync(candidate.CoverUrl, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (bytes is not null)
                {
                    var normalized = await Task.Run(() => PrepareCover(bytes), cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();

                    if (normalized is not null &&
                        !row.SetCover(normalized.Data, normalized.MimeType, spoolCoverToDisk))
                        throw new IOException(Localizer.T("Status.CoverSpoolFailed"));
                }
            }
        }

        if (resort)
            ReapplyView();

        StatusText = Localizer.F("Status.AppliedCandidate", Localizer.SourceName(candidate.SourceId, candidate.SourceId));
    }

    /// <summary>
    /// 按覆盖规则决定要不要替换封面：只填空字段时仅当当前行没有封面才下载，
    /// 保留已有封面时一律不动，替换时才无条件覆盖。
    /// </summary>
    private static bool ShouldApplyCover(TrackRowViewModel row, OverwriteOptions overwrite) =>
        overwrite.PicturesRule switch
        {
            OverwriteRule.Replace => true,
            OverwriteRule.FillEmptyOnly => !row.HasCover,
            _ => false,
        };

    /// <summary>
    /// 专辑工作流：封面只下载并归一化一次，应用到一组的所有行
    /// （逐首走 <see cref="ApplyCandidateAsync"/> 会把同一张封面下载 N 次）。
    /// </summary>
    public async Task ApplyCoverToRowsAsync(
        IReadOnlyList<TrackRowViewModel> rows,
        string sourceId,
        string coverUrl,
        OverwriteRule rule,
        bool spoolToDisk = false,
        CancellationToken cancellationToken = default)
    {
        var targets = rows.Where(row => rule switch
        {
            OverwriteRule.Replace => true,
            OverwriteRule.FillEmptyOnly => !row.HasCover,
            _ => false,
        }).ToList();
        if (targets.Count == 0 || _search.Find(sourceId) is not { } source) return;

        var bytes = await source.DownloadCoverAsync(coverUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes is null) return;

        var normalized = await Task.Run(() => PrepareCover(bytes), cancellationToken);
        if (normalized is null) return;

        foreach (var row in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row.SetCover(normalized.Data, normalized.MimeType, spoolToDisk))
                throw new IOException(Localizer.T("Status.CoverSpoolFailed"));
        }
    }

    /// <summary>候选是否真的携带了本次批量匹配勾选的字段或封面数据。</summary>
    private static bool CarriesRequestedData(TagCandidate candidate, AutoMatchOptions options)
    {
        if (options.IncludeCover && !string.IsNullOrWhiteSpace(candidate.CoverUrl)) return true;

        foreach (var field in options.Fields)
        {
            var has = field switch
            {
                FieldKey.Title => !string.IsNullOrWhiteSpace(candidate.Title),
                FieldKey.Artist => !string.IsNullOrWhiteSpace(candidate.Artist),
                FieldKey.Album => !string.IsNullOrWhiteSpace(candidate.Album),
                FieldKey.AlbumArtist => !string.IsNullOrWhiteSpace(candidate.AlbumArtist),
                FieldKey.Year => candidate.Year is > 0,
                FieldKey.Track => candidate.Track is > 0,
                FieldKey.Disc => candidate.Disc is > 0,
                FieldKey.Genre => !string.IsNullOrWhiteSpace(candidate.Genre),
                FieldKey.Lyrics => !string.IsNullOrWhiteSpace(candidate.LyricsText),
                _ => false,
            };
            if (has) return true;
        }

        return false;
    }

    /// <summary>对指定行（工具栏全部 / 右键多选）执行批量自动匹配。</summary>
    public async Task AutoMatchAsync(IEnumerable<TrackRowViewModel> selection, AutoMatchOptions? options = null)
    {
        // 重复点击会并发写同一批文件（尤其包含封面时），直接返回。
        if (IsBusy) return;

        options ??= new AutoMatchOptions(
            OverwriteRule.Replace,
            Enum.GetValues<FieldKey>().ToHashSet(),
            IncludeCover: false,
            Settings.Sources.Tags,
            Threshold: Settings.Search.AutoApplyThreshold);

        IsAutoMatching = true;
        using var cts = new CancellationTokenSource();
        _autoMatchCts = cts;
        var token = cts.Token;

        try
        {
            var rows = selection
                .Where(r => r.Status is not (TrackStatus.Failed or TrackStatus.Skipped))
                .ToList();
            if (rows.Count == 0)
            {
                StatusText = Localizer.T("Status.NoMatchFiles");
                return;
            }

            StartProgress(Localizer.T("Progress.AutoMatchTitle"), rows.Count);

            var overwrite = new OverwriteOptions { Default = options.Rule, PicturesRule = options.Rule };
            foreach (var key in Enum.GetValues<FieldKey>())
                if (!options.Fields.Contains(key))
                    overwrite.PerField[key] = OverwriteRule.Ignore;

            var capability = SourceCapability.Tags
                | (options.IncludeCover ? SourceCapability.Cover : SourceCapability.None)
                | (options.Fields.Contains(FieldKey.Lyrics) ? SourceCapability.Lyrics : SourceCapability.None);

            // 新一轮匹配取代上一轮尚未确认的队列，避免同一行出现两条待确认候选。
            ClearReviewQueue();
            _reviewRule = options.Rule;

            var applied = 0;
            var queued = 0;
            var miss = 0;
            var failed = 0;
            var canceled = false;
            var processed = 0;

            // 外层按「批量匹配并发数」有界并发搜索歌曲；每首歌内部仍按「并发查询数」并发来源。
            var parallelism = Math.Clamp(Settings.Search.AutoMatchThreads, 1, 8);
            var jobs = rows.Select((row, index) => (
                Index: index,
                Row: row,
                Query: options.FingerprintFirst
                    ? new TagQuery { File = row.Source, Duration = row.Info?.Duration }
                    : QueryOf(row))).ToList();

            await foreach (var item in RunBoundedAsync(jobs, parallelism, SearchRowAsync, token))
            {
                if (item.Canceled || token.IsCancellationRequested)
                {
                    if (!canceled) await cts.CancelAsync();
                    canceled = true;
                    continue;
                }

                processed++;
                StatusText = Localizer.F("Status.AutoMatching", processed, rows.Count, item.Row.FileName);
                try
                {
                    if (item.Row.IsDisposed) continue;

                    if (item.Error is { } error)
                    {
                        failed++;
                        item.Row.ErrorText = error.Message;
                        continue;
                    }

                    var best = item.Results?
                        .Where(candidate => CarriesRequestedData(candidate, options))
                        .OrderByDescending(candidate => candidate.EffectiveScore)
                        .FirstOrDefault();
                    if (best is null)
                    {
                        miss++;
                        continue;
                    }

                    try
                    {
                        var score = best.EffectiveScore;
                        if (options.AutoApply && score >= options.Threshold)
                        {
                            await ApplyCandidateAsync(
                                item.Row, best, overwrite, options.IncludeCover,
                                resort: false, spoolCoverToDisk: true, cancellationToken: token);
                            applied++;
                        }
                        else
                        {
                            _reviewQueue.Add(new MatchResult(item.Row, best, score, overwrite, options.IncludeCover));
                            queued++;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        if (!canceled) await cts.CancelAsync();
                        canceled = true;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        item.Row.ErrorText = ex.Message;
                    }
                }
                finally
                {
                    ReportProgress(
                        processed,
                        item.Row.FileName,
                        Localizer.F("Progress.AutoMatchStats", applied, queued, failed));
                }
            }

            async Task<(int Index, TrackRowViewModel Row, IReadOnlyList<TagCandidate>? Results,
                Exception? Error, bool Canceled)> SearchRowAsync(
                (int Index, TrackRowViewModel Row, TagQuery Query) job, CancellationToken ct)
            {
                try
                {
                    var results = await _search.SearchAsync(
                        job.Query, capability, options.SourceOrder,
                        Settings.Search.ItemsPerSource, Settings.Search.Threads, ct).ConfigureAwait(false);
                    return (job.Index, job.Row, results, null, false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return (job.Index, job.Row, null, null, true);
                }
                catch (Exception ex)
                {
                    return (job.Index, job.Row, null, ex, false);
                }
            }

            ReapplyView();
            OnPropertyChanged(nameof(HasReviewQueue));

            if (canceled)
            {
                StatusText = Localizer.T("Search.Cancelled");
                Notify(Localizer.T("Progress.AutoMatchTitle"), StatusText, PlatformNotificationSeverity.Warning);
                return;
            }

            StatusText = Localizer.F("Status.AutoMatchSummary", applied, queued, failed);
            if (miss > 0)
                StatusText = $"{StatusText} · {Localizer.F("Status.AutoMatchNoCandidate", miss)}";

            // 源级失败（超时、网络、缺 GStreamer 解码插件等）按国内/国际源分组展示。
            var sourceStatus = SourceStatusUi.Describe(_search, capability, options.SourceOrder, alwaysShow: false);
            if (sourceStatus.Length > 0)
                StatusText = $"{StatusText} · {sourceStatus}";

            var severity = failed > 0 || sourceStatus.Length > 0
                ? PlatformNotificationSeverity.Warning
                : PlatformNotificationSeverity.Success;
            Notify(Localizer.T("Progress.AutoMatchTitle"), StatusText, severity);
        }
        finally
        {
            FinishProgress();
            if (ReferenceEquals(_autoMatchCts, cts))
                _autoMatchCts = null;
            IsAutoMatching = false;
        }
    }

    /// <summary>低置信度候选的确认队列；仅内存态，窗口关闭即丢弃（退出确认已有保护）。</summary>
    public IReadOnlyList<MatchResult> ReviewQueue => _reviewQueue;

    public bool HasReviewQueue => _reviewQueue.Count > 0;

    /// <summary>入队时批量匹配用的覆盖规则；确认队列默认沿用，行内可改。</summary>
    public OverwriteRule ReviewRule => _reviewRule;

    public void RemoveFromReviewQueue(MatchResult result)
    {
        if (!_reviewQueue.Remove(result)) return;
        OnPropertyChanged(nameof(HasReviewQueue));
    }

    public void ClearReviewQueue()
    {
        if (_reviewQueue.Count == 0) return;
        _reviewQueue.Clear();
        OnPropertyChanged(nameof(HasReviewQueue));
    }

    /// <summary>把已有封面导出到音频同目录，命名为 "文件名-cover.jpg/png"。</summary>
    public async Task ExtractCoversAsync()
    {
        var rows = _all.Where(r => r.HasCover).ToList();
        if (rows.Count == 0)
        {
            StatusText = Localizer.T("Status.NoCovers");
            return;
        }

        var count = 0;
        var failed = 0;
        foreach (var row in rows)
        {
            var pictures = await Task.Run(row.LoadPictures);
            if (pictures.Count == 0)
            {
                failed++;
                continue;
            }

            var picture = pictures[0];
            var exportData = picture.Data;
            var exportMime = picture.MimeType;
            if (!exportMime.Contains("jpeg", StringComparison.OrdinalIgnoreCase) &&
                !exportMime.Contains("jpg", StringComparison.OrdinalIgnoreCase) &&
                !exportMime.Contains("png", StringComparison.OrdinalIgnoreCase))
            {
                var converted = await Task.Run(() => _covers.Normalize(picture.Data, 4096, 4096, 4096, ["jpg", "png"]));
                if (converted is not null)
                {
                    exportData = converted.Data;
                    exportMime = converted.MimeType;
                }
            }
            var extension = exportMime.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
            var handle = row.Source ?? (IFileHandle)new PhysicalFileHandle(row.Path);

            try
            {
                var target = await _host.ExportCoverAsync(handle, exportData, extension);
                if (target is null) failed++;
                else count++;
            }
            catch
            {
                failed++;
            }
        }

        StatusText = failed == 0
            ? Localizer.F("Status.ExtractedCovers", count)
            : Localizer.F("Status.ExtractedCoversPartial", count, failed);
    }

    private readonly ChineseConversionService _chinese = new();

    private sealed record ConvertedFields(
        TrackRowViewModel Row,
        string? Title,
        string? Artist,
        string? Album,
        string? AlbumArtist,
        string? Genre,
        string? Comment,
        string? Composer,
        string? Lyricist);

    /// <summary>把列表中所有标签做简繁转换（只改内存，保存后写入）。</summary>
    public async Task ConvertTagsAsync(bool toTraditional, CancellationToken cancellationToken = default)
    {
        if (IsBusy || IsLoading) return;

        var rows = _all.ToList();
        if (rows.Count == 0) return;

        _isConverting = true;
        OnPropertyChanged(nameof(IsBusy));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _convertCts = cts;
        var token = cts.Token;

        try
        {
            // 纯 CPU 的字符转换放到后台线程，UI 线程只做属性写回。
            var converted = await Task.Run(() =>
            {
                var result = new List<ConvertedFields>(rows.Count);
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    result.Add(new ConvertedFields(
                        row,
                        Convert(row.Title),
                        Convert(row.Artist),
                        Convert(row.Album),
                        Convert(row.AlbumArtist),
                        Convert(row.Genre),
                        Convert(row.Comment),
                        Convert(row.Composer),
                        Convert(row.Lyricist)));
                }

                return result;
            }, token).ConfigureAwait(true);

            foreach (var item in converted)
            {
                item.Row.Title = item.Title;
                item.Row.Artist = item.Artist;
                item.Row.Album = item.Album;
                item.Row.AlbumArtist = item.AlbumArtist;
                item.Row.Genre = item.Genre;
                item.Row.Comment = item.Comment;
                item.Row.Composer = item.Composer;
                item.Row.Lyricist = item.Lyricist;
            }

            ReapplyView();
            StatusText = Localizer.T(toTraditional ? "Status.TagsToTraditional" : "Status.TagsToSimplified");
            Notify(Localizer.T("Notify.ConversionTitle"), StatusText, PlatformNotificationSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Search.Cancelled");
            Notify(Localizer.T("Notify.ConversionTitle"), StatusText, PlatformNotificationSeverity.Warning);
        }
        finally
        {
            if (ReferenceEquals(_convertCts, cts))
                _convertCts = null;
            _isConverting = false;
            OnPropertyChanged(nameof(IsBusy));
        }

        return;

        string? Convert(string? value) => value is null ? null : toTraditional
            ? _chinese.ToTraditional(value)
            : _chinese.ToSimplified(value);
    }

    /// <summary>把列表中的文件名做简繁转换（直接改磁盘文件）。</summary>
    public async Task ConvertFileNamesAsync(bool toTraditional, ISafeNamePolicy policy, CancellationToken cancellationToken = default)
    {
        if (IsBusy || IsLoading) return;

        var rows = _all.ToList();
        if (!rows.Any(r => ResolveHandle(r)?.CanRename == true))
        {
            StatusText = Localizer.T("Status.RenameUnsupported");
            return;
        }

        _isConverting = true;
        OnPropertyChanged(nameof(IsBusy));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _convertCts = cts;
        var token = cts.Token;

        try
        {
            // 重命名是磁盘操作：整批放后台，UI 线程只负责把新句柄写回行。
            var outcome = await Task.Run(() =>
            {
                var renames = new List<(TrackRowViewModel Row, IFileHandle Handle)>();
                var done = 0;
                var failed = 0;
                var canceled = false;

                {
                    var service = new RenameService();

                    foreach (var row in rows)
                    {
                        if (token.IsCancellationRequested)
                        {
                            canceled = true;
                            break;
                        }

                        var handle = ResolveHandle(row);
                        var baseName = handle?.FileNameWithoutExtension ?? Path.GetFileNameWithoutExtension(row.FileName);
                        var converted = toTraditional ? _chinese.ToTraditional(baseName) : _chinese.ToSimplified(baseName);
                        if (string.Equals(baseName, converted, StringComparison.Ordinal)) continue;

                        if (handle is not { CanRename: true })
                        {
                            failed++;
                            continue;
                        }

                        try
                        {
                            var result = service.ApplyExact(handle, converted, policy,
                                alsoRenameLyrics: true,
                                alsoRenamePictures: true);
                            if (!string.Equals(result.New.Key, result.Old.Key, StringComparison.Ordinal))
                            {
                                renames.Add((row, result.New));
                                done++;
                            }
                        }
                        catch (Exception)
                        {
                            failed++;
                        }
                    }
                }

                return (Renames: renames, Renamed: done, Failed: failed, Canceled: canceled);
            }, token).ConfigureAwait(true);

            foreach (var (row, handle) in outcome.Renames)
                if (!row.IsDisposed)
                    row.RenameTo(handle);

            ReapplyView();

            if (outcome.Canceled)
            {
                StatusText = Localizer.T("Search.Cancelled");
                Notify(Localizer.T("Notify.RenameTitle"), StatusText, PlatformNotificationSeverity.Warning);
                return;
            }

            StatusText = outcome.Failed > 0
                ? Localizer.F("Status.FileNameConvertedPartial", outcome.Renamed, outcome.Failed)
                : Localizer.F("Status.FileNameConverted", outcome.Renamed);
            Notify(
                Localizer.T("Notify.RenameTitle"),
                StatusText,
                outcome.Failed > 0 ? PlatformNotificationSeverity.Warning : PlatformNotificationSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Search.Cancelled");
        }
        finally
        {
            if (ReferenceEquals(_convertCts, cts))
                _convertCts = null;
            _isConverting = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>
    /// 有界并发执行异步工作项并通过 channel 流式返回结果：
    /// 只保持 parallelism 个任务在途，避免一次性创建 N 个任务和 Task.WhenAny(List) 的 O(N²)。
    /// </summary>
    private static async IAsyncEnumerable<T> RunBoundedAsync<TSource, T>(
        IReadOnlyList<TSource> items,
        int parallelism,
        Func<TSource, CancellationToken, Task<T>> work,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        var queue = new ConcurrentQueue<TSource>(items);
        var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(Math.Max(1, parallelism))
        {
            SingleWriter = false,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        var workerCount = Math.Min(Math.Max(1, parallelism), items.Count);
        var workers = new Task[workerCount];
        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && queue.TryDequeue(out var item))
                {
                    var result = await work(item, token).ConfigureAwait(false);
                    try
                    {
                        await channel.Writer.WriteAsync(result, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            });
        }

        _ = Task.WhenAll(workers).ContinueWith(_ => channel.Writer.TryComplete(), TaskScheduler.Default);
        await foreach (var item in channel.Reader.ReadAllAsync().ConfigureAwait(false))
            yield return item;
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private static IFileHandle? ResolveHandle(TrackRowViewModel row)
    {
        if (row.Source is { } source) return source;
        return Path.IsPathRooted(row.Path) ? new PhysicalFileHandle(row.Path) : null;
    }

    public async Task<string?> RestoreHistoryAsync(TrackRowViewModel row, HistoryEntry entry)
    {
        if (IsBusy)
        {
            StatusText = Localizer.T("Status.Busy");
            return StatusText;
        }

        _isSaving = true;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            var handle = row.Source ?? (IFileHandle)new PhysicalFileHandle(row.Path);

            // 覆盖前先把当前标签存为快照，让用户还能从历史里撤销这次恢复。
            try
            {
                await Task.Run(() => _historyStore.AddSnapshot(row.Key, row.ToTags(includePictures: false)));
            }
            catch
            {
                // 历史是辅助功能：快照失败不阻断恢复。
            }

            await Task.Run(() =>
            {
                try { handle.RefreshMetadata(); } catch { }
                _tagStore.Write(
                    handle,
                    entry.Tags,
                    new TagWriteOptions(Settings.Writing.Id3v2Version, Settings.Writing.KeepModifiedTime, Settings.Writing.WriteLyricsToTag));
                try
                {
                    handle.RefreshMetadata();
                }
                catch
                {
                    // 元数据刷新失败不影响恢复结果。
                }
            });

            var item = await Task.Run(() => _tagStore.Read(handle, includePictures: false));
            item.Status = TrackStatus.Saved;
            row.ApplyFrom(item);
            ReapplyView();
            StatusText = Localizer.F("Status.Restored", entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            return null;
        }
        catch (Exception ex)
        {
            StatusText = Localizer.F("Status.RestoreFailed", ex.Message);
            return ex.Message;
        }
        finally
        {
            _isSaving = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    public void SaveSettings()
    {
        if (!Settings.Ui.NotificationsEnabled)
            DisposePlatformProgress();
        else
            PlatformServices.Notifications?.RequestPermission();
        _settingsStore.Save(Settings);
    }

    private static TagQuery QueryOf(TrackRowViewModel row) => new()
    {
        Title = row.Title,
        Artist = row.Artist,
        Album = row.Album,
        // 文件名回退评分时不带扩展名："晴天.mp3" 与候选 "晴天" 应视为完全一致。
        FileName = Path.GetFileNameWithoutExtension(row.FileName),
        Duration = row.Info?.Duration,
        File = row.Source,
    };

    private static List<TrackRowViewModel> EditableRows(IEnumerable<TrackRowViewModel> rows) =>
        rows.Where(r => r.Status is not (TrackStatus.Failed or TrackStatus.Skipped)).ToList();

    /// <summary>对指定行应用一次批量编辑（只改内存，保存后写入）。返回实际变化的行数。</summary>
    public int ApplyBatchEdit(IEnumerable<TrackRowViewModel> rows, BatchEditOperation operation)
    {
        var changed = 0;
        foreach (var row in EditableRows(rows))
        {
            if (row.SetFieldText(operation.Field, BatchEdit.Apply(row.GetFieldText(operation.Field), operation)))
                changed++;
        }

        ReapplyView();
        StatusText = Localizer.F("Status.BatchEdited", changed);
        return changed;
    }

    /// <summary>按专辑/碟号分组，把组内音轨号重排为 1..N。返回变化的行数。</summary>
    public int RenumberTracks(IEnumerable<TrackRowViewModel> rows)
    {
        var changed = 0;

        var groups = EditableRows(rows)
            .Where(r => !string.IsNullOrWhiteSpace(r.Album))
            .GroupBy(r => TagGroupKeys.AlbumDisc(new TrackTags
            {
                Album = r.Album,
                AlbumArtist = r.AlbumArtist,
                Disc = r.DiscNumber,
            }));

        foreach (var group in groups)
        {
            var ordered = group
                .OrderBy(r => r.TrackNumber ?? uint.MaxValue)
                .ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (var index = 0; index < ordered.Count; index++)
            {
                if (ordered[index].SetFieldText(FieldKey.Track, (index + 1).ToString(CultureInfo.InvariantCulture)))
                    changed++;
            }
        }

        ReapplyView();
        StatusText = Localizer.F("Status.Renumbered", changed);
        return changed;
    }

    /// <summary>直接写入一批字段值（乱码修复用）。返回实际变化的字段数。</summary>
    public int ApplyFieldEdits(IEnumerable<(TrackRowViewModel Row, FieldKey Field, string Value)> edits)
    {
        var changed = 0;
        foreach (var (row, field, value) in edits)
            if (row.SetFieldText(field, value)) changed++;

        ReapplyView();
        StatusText = Localizer.F("Status.FieldsUpdated", changed);
        return changed;
    }

    /// <summary>列出指定行里所有存在乱码重读候选的字段；采用哪一个由用户决定。</summary>
    public IReadOnlyList<MojibakeItemViewModel> ScanMojibake(IEnumerable<TrackRowViewModel> rows) =>
        EditableRows(rows)
            .SelectMany(row => MojibakeRepair.Scan(row.ToTags(includePictures: false))
                .Select(repair => new MojibakeItemViewModel(row, repair)))
            .ToList();

    /// <summary>后台扫描乱码候选，避免大库在 UI 线程同步扫描卡顿。</summary>
    public Task<IReadOnlyList<MojibakeItemViewModel>> ScanMojibakeAsync(
        IEnumerable<TrackRowViewModel> rows, CancellationToken cancellationToken = default)
    {
        var snapshot = EditableRows(rows);
        return Task.Run<IReadOnlyList<MojibakeItemViewModel>>(() =>
        {
            var result = new List<MojibakeItemViewModel>();
            foreach (var row in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var repair in MojibakeRepair.Scan(row.ToTags(includePictures: false)))
                    result.Add(new MojibakeItemViewModel(row, repair));
            }
            return result;
        }, cancellationToken);
    }

    /// <summary>标签体检；<paramref name="checkCoverSize"/> 为 true 时逐首读取封面尺寸（较慢）。</summary>
    public async Task<IReadOnlyList<HealthRowResult>> ScanHealthAsync(
        IEnumerable<TrackRowViewModel> rows,
        bool checkCoverSize = false,
        CancellationToken cancellationToken = default)
    {
        var list = EditableRows(rows);

        return await Task.Run(() =>
        {
            var tracks = new List<HealthTrack>(list.Count);

            foreach (var row in list)
            {
                cancellationToken.ThrowIfCancellationRequested();

                CoverSize? cover = null;
                if (checkCoverSize && row.HasCover)
                {
                    // 只读图片头获取尺寸，不再逐首完整解码/重编码封面。
                    var picture = row.LoadPictures().FirstOrDefault();
                    if (picture is not null &&
                        _covers.GetPixelSize(picture.Data) is { } size)
                        cover = new CoverSize(size.Width, size.Height);
                }

                tracks.Add(new HealthTrack(
                    row.Key,
                    row.FileName,
                    row.ToTags(includePictures: false),
                    row.HasCover,
                    row.Info?.Duration,
                    cover));
            }

            // HealthScanner 按输入顺序返回，逐项配回界面行。
            var reports = HealthScanner.Scan(tracks);
            var results = new List<HealthRowResult>(list.Count);
            for (var i = 0; i < reports.Count; i++)
                results.Add(new HealthRowResult(list[i], reports[i].Issues));

            return results;
        }, cancellationToken);
    }

    /// <summary>为指定行在线搜索封面并写入待保存封面。返回成功的行数。</summary>
    public async Task<int> FetchCoversAsync(IEnumerable<TrackRowViewModel> rows, CancellationToken cancellationToken = default)
    {
        if (IsBusy) return 0;

        var list = EditableRows(rows);
        if (list.Count == 0) return 0;

        IsAutoMatching = true;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _autoMatchCts = cts;
        var token = cts.Token;
        var done = 0;
        StartProgress(Localizer.T("Progress.FetchCoversTitle"), list.Count);

        try
        {
            var parallelism = Math.Clamp(Settings.Search.AutoMatchThreads, 1, 8);
            var processed = 0;
            var canceled = false;

            await foreach (var item in RunBoundedAsync(list, parallelism, FetchCoverAsync, token))
            {
                if (item.Canceled || token.IsCancellationRequested)
                {
                    canceled = true;
                    if (!token.IsCancellationRequested) await cts.CancelAsync();
                    continue;
                }

                processed++;
                StatusText = Localizer.F("Status.FetchingCovers", processed, list.Count, item.Row.FileName);
                try
                {
                    if (item.Row.IsDisposed) continue;

                    if (item.Error is { } error)
                    {
                        item.Row.ErrorText = error.Message;
                        continue;
                    }

                    if (item.Bytes is not null && item.Mime is not null &&
                        item.Row.SetCover(item.Bytes, item.Mime, spoolToDisk: true))
                        done++;
                }
                finally
                {
                    ReportProgress(
                        processed,
                        item.Row.FileName,
                        Localizer.F("Status.CoversFetched", done, list.Count));
                }
            }

            async Task<(TrackRowViewModel Row, byte[]? Bytes, string? Mime, Exception? Error, bool Canceled)> FetchCoverAsync(
                TrackRowViewModel row, CancellationToken ct)
            {
                try
                {
                    var results = await _search.SearchAsync(
                        QueryOf(row), SourceCapability.Cover, Settings.Sources.Pictures,
                        Settings.Search.ItemsPerSource, Settings.Search.Threads, ct).ConfigureAwait(false);
                    var candidate = results.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.CoverUrl));
                    if (candidate is null) return (row, null, null, null, false);
                    var source = _search.Find(candidate.SourceId);
                    if (source is null) return (row, null, null, null, false);
                    var bytes = await source.DownloadCoverAsync(candidate.CoverUrl!, ct).ConfigureAwait(false);
                    if (bytes is null) return (row, null, null, null, false);
                    var normalized = PrepareCover(bytes);
                    return normalized is null
                        ? (row, null, null, null, false)
                        : (row, normalized.Data, normalized.MimeType, null, false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return (row, null, null, null, true);
                }
                catch (Exception ex)
                {
                    return (row, null, null, ex, false);
                }
            }

            ReapplyView();
            StatusText = canceled
                ? Localizer.T("Search.Cancelled")
                : Localizer.F("Status.CoversFetched", done, list.Count);
            Notify(
                Localizer.T("Notify.CoversTitle"),
                StatusText,
                canceled ? PlatformNotificationSeverity.Warning : done > 0 ? PlatformNotificationSeverity.Success : PlatformNotificationSeverity.Info);
            return done;
        }
        finally
        {
            FinishProgress();
            if (ReferenceEquals(_autoMatchCts, cts))
                _autoMatchCts = null;
            IsAutoMatching = false;
        }
    }

    /// <summary>为缺歌词的行在线搜索歌词；已有歌词的行不动。返回成功的行数。</summary>
    public async Task<int> FetchLyricsAsync(IEnumerable<TrackRowViewModel> rows, CancellationToken cancellationToken = default)
    {
        if (IsBusy) return 0;

        var list = EditableRows(rows).Where(r => string.IsNullOrWhiteSpace(r.Lyrics)).ToList();
        if (list.Count == 0) return 0;

        IsAutoMatching = true;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _autoMatchCts = cts;
        var token = cts.Token;
        var done = 0;
        StartProgress(Localizer.T("Progress.FetchLyricsTitle"), list.Count);

        try
        {
            var parallelism = Math.Clamp(Settings.Search.AutoMatchThreads, 1, 8);
            var processed = 0;
            var canceled = false;

            await foreach (var item in RunBoundedAsync(list, parallelism, FetchLyricAsync, token))
            {
                if (item.Canceled || token.IsCancellationRequested)
                {
                    canceled = true;
                    if (!token.IsCancellationRequested) await cts.CancelAsync();
                    continue;
                }

                processed++;
                StatusText = Localizer.F("Status.FetchingLyrics", processed, list.Count, item.Row.FileName);
                try
                {
                    if (item.Row.IsDisposed) continue;

                    if (item.Error is { } error)
                    {
                        item.Row.ErrorText = error.Message;
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(item.Lyrics) && string.IsNullOrWhiteSpace(item.Row.Lyrics))
                    {
                        item.Row.Lyrics = item.Lyrics;
                        done++;
                    }
                }
                finally
                {
                    ReportProgress(
                        processed,
                        item.Row.FileName,
                        Localizer.F("Status.LyricsFetched", done, list.Count));
                }
            }

            async Task<(TrackRowViewModel Row, string? Lyrics, Exception? Error, bool Canceled)> FetchLyricAsync(
                TrackRowViewModel row, CancellationToken ct)
            {
                try
                {
                    var results = await _search.SearchAsync(
                        QueryOf(row), SourceCapability.Lyrics, Settings.Sources.Lyrics,
                        Settings.Search.ItemsPerSource, Settings.Search.Threads, ct).ConfigureAwait(false);
                    var skipInstrumental = Settings.Lyrics.DontDownloadLyricWithInstrumentInTitle;
                    var candidate = results.FirstOrDefault(c =>
                        !string.IsNullOrWhiteSpace(c.LyricsText) &&
                        (!skipInstrumental || !LyricsDialog.IsInstrumentalCandidate(c)));
                    return (row, candidate?.LyricsText, null, false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return (row, null, null, true);
                }
                catch (Exception ex)
                {
                    return (row, null, ex, false);
                }
            }

            ReapplyView();
            StatusText = canceled
                ? Localizer.T("Search.Cancelled")
                : Localizer.F("Status.LyricsFetched", done, list.Count);
            Notify(
                Localizer.T("Notify.LyricsTitle"),
                StatusText,
                canceled ? PlatformNotificationSeverity.Warning : done > 0 ? PlatformNotificationSeverity.Success : PlatformNotificationSeverity.Info);
            return done;
        }
        finally
        {
            FinishProgress();
            if (ReferenceEquals(_autoMatchCts, cts))
                _autoMatchCts = null;
            IsAutoMatching = false;
        }
    }

    /// <summary>用系统默认播放器打开音频（试听）。</summary>
    public async Task OpenExternallyAsync(TrackRowViewModel row)
    {
        if (ResolveHandle(row) is not { } handle)
        {
            StatusText = Localizer.T("Status.OpenFailed");
            return;
        }

        var opened = await _host.OpenExternallyAsync(handle);
        StatusText = Localizer.T(opened ? "Status.Opened" : "Status.OpenFailed");
    }

    private void ReapplyView()
    {
        ApplyFilter();
        SortRefreshRequested?.Invoke();
    }

    /// <summary>过滤/排序改为增量维护 Tracks，避免整表 Clear/Add 丢失选中项和移动端详情。</summary>
    private void ApplyFilter()
    {
        // 过滤词只 Trim 一次，避免每行都重新分配字符串。
        var filter = FilterText?.Trim() ?? "";

        var previous = SelectedTrack;
        var filtered = new List<TrackRowViewModel>(_all.Count);
        foreach (var row in _all)
        {
            if (MatchesFilter(row, filter))
                filtered.Add(row);
        }

        var desired = TrackSorter.Sort(filtered, _sortField, SortDescending);
        var desiredSet = new HashSet<TrackRowViewModel>(desired);

        // 选中行仍保留在列表中时，Move 不应让移动端把详情页当成“选中项被移除”。
        var preserveSelection = previous is not null && desiredSet.Contains(previous);
        if (preserveSelection)
            IsReordering = true;

        try
        {
            for (var i = Tracks.Count - 1; i >= 0; i--)
            {
                if (!desiredSet.Contains(Tracks[i]))
                    Tracks.RemoveAt(i);
            }

            // 用索引表 O(1) 查找目标位置，避免逐行线性扫描 Tracks（原来的 O(N²) 路径）。
            var indices = new Dictionary<TrackRowViewModel, int>(Tracks.Count, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < Tracks.Count; i++)
                indices[Tracks[i]] = i;

            for (var i = 0; i < desired.Count; i++)
            {
                var row = desired[i];
                if (i < Tracks.Count && ReferenceEquals(Tracks[i], row)) continue;

                if (indices.TryGetValue(row, out var current))
                {
                    Tracks.Move(current, i);
                    // Move 后 [i..current]（含新 Tracks[current]）的索引都需要刷新。
                    if (current > i)
                    {
                        for (var k = i; k <= current; k++) indices[Tracks[k]] = k;
                    }
                    else
                    {
                        for (var k = current; k <= i; k++) indices[Tracks[k]] = k;
                    }
                }
                else
                {
                    Tracks.Insert(i, row);
                    indices[row] = i;
                    for (var k = i + 1; k < Tracks.Count; k++) indices[Tracks[k]] = k;
                }
            }

            if (preserveSelection)
            {
                if (!ReferenceEquals(SelectedTrack, previous))
                    SelectedTrack = previous;
            }
            else
            {
                SelectedTrack = Tracks.Count > 0 ? Tracks[0] : null;
            }
        }
        finally
        {
            IsReordering = false;
        }

        UpdateCounts();
    }

    private static bool MatchesFilter(TrackRowViewModel row, string filter) =>
        filter.Length == 0 || Matches(row, filter);

    private static bool Matches(TrackRowViewModel row, string filter) =>
        Contains(row.FileName, filter) || Contains(row.Title, filter) ||
        Contains(row.Artist, filter) || Contains(row.Album, filter) ||
        Contains(row.AlbumArtist, filter) || Contains(row.Genre, filter);

    private static bool Contains(string? value, string filter) =>
        value is not null && value.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<string> EnumerateAudioFiles(string directory, bool recursive)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            // 保持与旧 SearchOption 行为一致：不额外跳过隐藏/系统文件。
            AttributesToSkip = 0,
        };

        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
        {
            // TagLibTagStore 的扩展名集合使用 OrdinalIgnoreCase，无需每个文件额外分配小写副本。
            if (_tagStore.CanHandle(Path.GetExtension(file)))
                yield return file;
        }
    }

    private TrackItem SafeRead(IFileHandle handle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        try
        {
            if (!_tagStore.CanHandle(handle.Extension))
            {
                return new TrackItem
                {
                    Path = handle.DisplayPath,
                    DisplayName = handle.FileName,
                    Status = TrackStatus.Skipped,
                    Error = Localizer.T("Status.UnsupportedFormat"),
                    ModifiedUtc = ModifiedUtcOf(handle),
                    CreatedUtc = handle.CreationTimeUtc,
                    Info = FallbackInfo(handle),
                    Source = handle,
                };
            }

            return _tagStore.Read(handle, includePictures: false);
        }
        catch (Exception ex)
        {
            return new TrackItem
            {
                Path = handle.DisplayPath,
                DisplayName = handle.FileName,
                Status = TrackStatus.Failed,
                Error = ex.Message,
                ModifiedUtc = ModifiedUtcOf(handle),
                CreatedUtc = handle.CreationTimeUtc,
                Info = FallbackInfo(handle),
                Source = handle,
            };
        }
    }

    private static DateTime? ModifiedUtcOf(IFileHandle handle) =>
        handle.LastWriteTimeUtc > DateTime.UnixEpoch ? handle.LastWriteTimeUtc : null;

    private static AudioInfo FallbackInfo(IFileHandle handle) => new(
        Format: string.IsNullOrWhiteSpace(handle.Extension)
            ? null
            : handle.Extension.TrimStart('.').ToUpperInvariant(),
        Duration: TimeSpan.Zero,
        BitrateKbps: null,
        SampleRateHz: null,
        Channels: null,
        SizeBytes: handle.Length);

    private void UpdateCounts() =>
        CountText = _all.Count == Tracks.Count
            ? Localizer.F("Count.Files", _all.Count)
            : Localizer.F("Count.Filtered", Tracks.Count, _all.Count);
}
