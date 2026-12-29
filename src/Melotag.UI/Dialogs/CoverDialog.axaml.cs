namespace Melotag.UI.Dialogs;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Melotag.Core.Models;
using Melotag.Core.Services;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.Views;
using Melotag.UI.Media;
using Melotag.UI.ViewModels;

public partial class CoverDialog : ModalView
{
    /// <summary>本地封面上限；流式读取，超过后不再继续读入或解码。</summary>
    private const int MaxLocalCoverBytes = 32 * 1024 * 1024;

    private readonly TagSearchService? _search;
    private readonly CoverService _coverService = new();
    private readonly AppSettings? _settings;
    private readonly TrackRowViewModel? _row;
    private readonly List<TagCandidate> _results = [];
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _downloadCts;
    private byte[]? _current;
    private string _mime = "image/jpeg";
    private Bitmap? _previewBitmap;
    private int _previewVersion;
    private int _searchVersion;
    private bool _dirty;
    private bool _initialLoadStarted;
    private bool _detached;

    public CoverDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public CoverDialog(TagSearchService search, AppSettings settings, TrackRowViewModel row)
    {
        _search = search;
        _settings = settings;
        _row = row;

        InitializeComponent();
        HookNarrowMode();

        MaxSizeBox.Value = settings.Pictures.MaxSizeKb;
        MaxSizeBox.IsEnabled = !settings.Pictures.KeepOriginal;
    }

    public byte[]? Result { get; private set; }
    public string ResultMime { get; private set; } = "image/jpeg";
    public bool Removed { get; private set; }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (_initialLoadStarted || _row is null) return;
        _initialLoadStarted = true;
        _ = LoadInitialPreviewAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _detached = true;
        _previewVersion++;
        _cts?.Cancel();
        _cts = null;
        _downloadCts?.Cancel();
        _downloadCts = null;
        DisposePreview();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task LoadInitialPreviewAsync()
    {
        var row = _row;
        if (row is null) return;

        var version = ++_previewVersion;

        IReadOnlyList<TagPicture> pictures;
        try
        {
            pictures = await Task.Run(row.LoadPictures);
        }
        catch (Exception)
        {
            return;
        }

        if (version != _previewVersion || _detached || pictures.Count == 0) return;

        // 初始预览只是展示文件里已有的封面；没有修改时 OK 不应该让调用方重新 SetCover。
        await ApplyPreviewAsync(pictures[0].Data, pictures[0].MimeType, userChange: false, version);
    }

    private Task<int> ApplyWithLimitsAsync(byte[] bytes) => ApplyWithLimitsAsync(bytes, ++_previewVersion);

    private async Task<int> ApplyWithLimitsAsync(byte[] bytes, int version)
    {
        var settings = _settings;
        if (settings is null || _detached) return version;

        var keepOriginal = settings.Pictures.KeepOriginal;
        var maxSizeKb = (int)(MaxSizeBox.Value ?? settings.Pictures.MaxSizeKb);

        var normalized = await Task.Run(() => _coverService.Prepare(
            bytes,
            keepOriginal,
            settings.Pictures.MaxWidth,
            settings.Pictures.MaxHeight,
            maxSizeKb,
            settings.Pictures.AllowedFormats));

        if (version != _previewVersion || _detached) return version;

        if (normalized is null)
        {
            Status.Text = Localizer.T("Cover.Invalid");
            return version;
        }

        await ApplyPreviewAsync(normalized.Data, normalized.MimeType, userChange: true, version);
        return version;
    }

    private async Task<bool> ApplyPreviewAsync(byte[] data, string mime, bool userChange, int version)
    {
        // 大图预览直接按原图尺寸解码；状态栏显示的也是文件里的真实尺寸。
        var (bitmap, sourceSize) = await Task.Run(() =>
            (CoverPreviewDecoder.DecodeOriginal(data),
             CoverPreviewDecoder.GetPixelSize(data)));

        if (version != _previewVersion || _detached)
        {
            bitmap?.Dispose();
            return false;
        }

        if (bitmap is null)
        {
            Status.Text = Localizer.T("Cover.Invalid");
            return false;
        }

        SetPreviewBitmap(bitmap);
        Placeholder.IsVisible = false;
        _current = data;
        _mime = mime;

        if (userChange)
        {
            _dirty = true;
            Removed = false;
        }
        else
        {
            _dirty = false;
        }

        var shown = sourceSize ?? bitmap.PixelSize;
        var size = data.Length < 1024 ? $"{data.Length} B" : $"{data.Length / 1024.0:0.#} KB";
        Status.Text = $"{shown.Width}×{shown.Height} · {size}";
        return true;
    }

    private void SetPreviewBitmap(Bitmap bitmap)
    {
        var previous = _previewBitmap;
        _previewBitmap = bitmap;
        Preview.Source = bitmap;
        previous?.Dispose();
    }

    private void DisposePreview()
    {
        Preview.Source = null;
        var previous = _previewBitmap;
        _previewBitmap = null;
        _current = null;
        previous?.Dispose();
    }

    private void InvalidateSearch()
    {
        _searchVersion++;
        _cts?.Cancel();
        _cts = null;
        _downloadCts?.Cancel();
        _downloadCts = null;
        Progress.IsVisible = false;
    }

    private async void OnSearch(object? sender, RoutedEventArgs e)
    {
        if (_detached || _search is null || _settings is null || _row is null) return;

        // 与预览版本号分开：迟到的封面搜索结果不能覆盖新一次搜索的结果。
        var version = ++_searchVersion;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Progress.IsVisible = true;
        Status.Text = Localizer.T("Search.CoverSearching");
        ResultCombo.ItemsSource = null;
        _results.Clear();

        var query = new TagQuery
        {
            Title = _row.Title,
            Artist = _row.Artist,
            Album = _row.Album,
            FileName = _row.FileNameWithoutExtension,
            File = _row.Source,
            Duration = _row.Info?.Duration,
        };

        try
        {
            var results = await _search.SearchAsync(
                query,
                SourceCapability.Cover,
                _settings.Sources.Pictures,
                _settings.Search.ItemsPerSource,
                _settings.Search.Threads,
                token);

            if (version != _searchVersion || _detached) return;

            _results.AddRange(results.Where(r => !string.IsNullOrWhiteSpace(r.CoverUrl)));
            ResultCombo.ItemsSource = _results
                .Select(r => $"{Localizer.SourceName(r.SourceId, r.SourceId)} · {r.Summary}")
                .ToList();
            if (_results.Count > 0) ResultCombo.SelectedIndex = 0;
            var statusText = _results.Count == 0
                ? Localizer.T("Search.NoCoverCandidates")
                : Localizer.F("Search.CandidateCount", _results.Count);
            Status.Text = $"{statusText} · {SourceStatusUi.Describe(_search, SourceCapability.Cover, _settings.Sources.Pictures)}";
        }
        catch (OperationCanceledException)
        {
            if (version == _searchVersion)
                Status.Text = Localizer.T("Search.Cancelled");
        }
        catch (Exception ex)
        {
            if (version == _searchVersion)
                Status.Text = Localizer.F("Search.Failed", ex.Message);
        }
        finally
        {
            if (version == _searchVersion)
                Progress.IsVisible = false;
        }
    }

    private async void OnResultChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_detached) return;

        var index = ResultCombo.SelectedIndex;
        if (index < 0 || index >= _results.Count || _search is null) return;

        var candidate = _results[index];
        if (string.IsNullOrWhiteSpace(candidate.CoverUrl)) return;

        var version = ++_previewVersion;
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        var token = _downloadCts.Token;
        Progress.IsVisible = true;
        Status.Text = Localizer.T("Search.CoverDownloading");
        try
        {
            var source = _search.Find(candidate.SourceId);
            var bytes = source is null ? null : await source.DownloadCoverAsync(candidate.CoverUrl, token);
            if (token.IsCancellationRequested || version != _previewVersion || _detached) return;
            if (bytes is null)
            {
                Status.Text = Localizer.T("Search.CoverDownloadFailed");
                return;
            }

            await ApplyWithLimitsAsync(bytes, version);
        }
        catch (OperationCanceledException)
        {
            // 切换结果或关闭对话框，忽略旧下载。
        }
        catch (Exception ex)
        {
            if (version == _previewVersion && !_detached)
                Status.Text = Localizer.F("Search.Failed", ex.Message);
        }
        finally
        {
            if (version == _previewVersion)
                Progress.IsVisible = false;
        }
    }

    private async void OnPickLocal(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { } storage) return;
        InvalidateSearch();

        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localizer.T("Cover.PickTitle"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Localizer.T("Cover.ImageType")) { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.gif", "*.webp"] },
                ],
            });

            if (files.Count == 0) return;

            await using var stream = await files[0].OpenReadAsync();
            using var buffer = new MemoryStream();
            if (!await CopyWithLimitAsync(stream, buffer, MaxLocalCoverBytes))
            {
                Status.Text = Localizer.T("Cover.Invalid");
                return;
            }

            if (_detached) return;
            // 用户在系统选择器停留期间完成的旧搜索下载不能让刚选好的本地图失效。
            _downloadCts?.Cancel();
            Progress.IsVisible = false;
            var version = ++_previewVersion;
            await ApplyWithLimitsAsync(buffer.ToArray(), version);
        }
        catch (Exception ex)
        {
            if (!_detached)
                Status.Text = Localizer.F("Cover.ImportFailed", ex.Message);
        }
    }

    private static async Task<bool> CopyWithLimitAsync(Stream source, Stream destination, int maxBytes)
    {
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, 0, buffer.Length);
            if (read <= 0) return true;

            total += read;
            if (total > maxBytes) return false;

            await destination.WriteAsync(buffer.AsMemory(0, read));
        }
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            Status.Text = Localizer.T("Cover.NoExport");
            return;
        }

        if (Storage is not { } storage) return;

        try
        {
            var exportData = _current;
            var exportMime = _mime;
            if (!exportMime.Contains("jpeg", StringComparison.OrdinalIgnoreCase) &&
                !exportMime.Contains("jpg", StringComparison.OrdinalIgnoreCase) &&
                !exportMime.Contains("png", StringComparison.OrdinalIgnoreCase))
            {
                var converted = await Task.Run(() => _coverService.Normalize(exportData, 4096, 4096, 4096, ["jpg", "png"]));
                if (converted is not null)
                {
                    exportData = converted.Data;
                    exportMime = converted.MimeType;
                }
            }

            var ext = exportMime.Contains("png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpg";
            var baseName = _row?.FileNameWithoutExtension ?? "cover";
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Localizer.T("Cover.ExportTitle"),
                SuggestedFileName = baseName + "." + ext,
                DefaultExtension = ext,
                FileTypeChoices = [new FilePickerFileType(Localizer.T("Cover.ImageType")) { Patterns = [$"*.{ext}"] }],
            });

            if (file is null) return;

            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(exportData);
            Status.Text = Localizer.F("Cover.Exported", file.Name);
        }
        catch (Exception ex)
        {
            Status.Text = Localizer.F("Cover.ExportFailed", ex.Message);
        }
    }

    private void OnRemove(object? sender, RoutedEventArgs e)
    {
        InvalidateSearch();
        _previewVersion++;
        DisposePreview();
        Placeholder.IsVisible = true;
        _dirty = true;
        Removed = true;
        Result = null;
        Status.Text = Localizer.T("Cover.RemoveOnSave");
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        InvalidateSearch();
        // 只有在用户确实改过封面时才把数据交回调用方；未修改时返回 null，避免无意义的 SetCover。
        Result = _dirty && !Removed ? _current : null;
        ResultMime = _mime;
        Close(true);
        SchedulePreviewDispose();
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        InvalidateSearch();
        Close(false);
        SchedulePreviewDispose();
    }

    /// <summary>桌面窗口关闭/Android 浮层移除时兜底释放预览位图。</summary>
    private void SchedulePreviewDispose()
    {
        _detached = true;
        _previewVersion++;

        // 等待浮层退场动画结束（跟随系统动画缩放，最长 3x），再释放位图，避免渲染线程读到已释放图像。
        var scale = PlatformServices.AnimationScale;
        var closeMs = double.IsFinite(scale) && scale > 0 ? 180 * Math.Clamp(scale, 0, 3) : 180;
        DispatcherTimer.RunOnce(DisposePreview, TimeSpan.FromMilliseconds(Math.Max(240, closeMs + 60)));
    }
}
