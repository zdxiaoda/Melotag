namespace Melotag.Core.Tests;

using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using Melotag.Core.Services;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

public class MainWindowViewModelTests
{
    [Fact]
    public async Task ClearTagsAsync_SingleRow_OnlyClearsThatRow()
    {
        var (vm, _) = CreateVm();
        await vm.AddFilesAsync([new FakeHandle("a.flac"), new FakeHandle("b.flac")]);
        var rows = vm.AllTracks;
        Assert.Equal(2, rows.Count);

        await vm.ClearTagsAsync([rows[0]]);

        Assert.Null(rows[0].Title);
        Assert.Null(rows[0].Artist);
        Assert.Null(rows[0].Album);
        Assert.Null(rows[0].Lyrics);
        Assert.Equal(TrackStatus.Modified, rows[0].Status);
        Assert.Equal("Song 2", rows[1].Title);
        Assert.Equal("Artist", rows[1].Artist);
        Assert.Equal(TrackStatus.Loaded, rows[1].Status);
    }

    [Fact]
    public async Task SetSort_FileNameDescending_ReordersAllRowsCorrectly()
    {
        var (vm, _) = CreateVm();
        await vm.AddFilesAsync([new FakeHandle("a.flac"), new FakeHandle("b.flac"), new FakeHandle("c.flac")]);

        vm.SetSort(TrackSortField.FileName, descending: true);

        Assert.Equal(new[] { "c.flac", "b.flac", "a.flac" }, vm.Tracks.Select(r => r.FileName).ToArray());
    }

    [Fact]
    public async Task Remove_SelectedMiddleRow_SelectsNextRow()
    {
        var (vm, _) = CreateVm();
        await vm.AddFilesAsync([new FakeHandle("a.flac"), new FakeHandle("b.flac"), new FakeHandle("c.flac")]);
        var middle = vm.Tracks[1];
        vm.SelectedTrack = middle;

        vm.Remove(middle);

        Assert.Equal(2, vm.Tracks.Count);
        Assert.Same(vm.Tracks[1], vm.SelectedTrack);
    }

    [Fact]
    public async Task SaveFailure_RemainsUnsavedAndCanBeRetried()
    {
        var (vm, store) = CreateVm();
        await vm.AddFilesAsync([new FakeHandle("a.flac")]);
        var row = vm.AllTracks[0];
        vm.SelectedTrack = row;
        row.Title = "Edited";
        Assert.True(vm.HasUnsavedChanges);

        store.FailWrites = true;
        await vm.SaveSelectedCommand.ExecuteAsync(null);

        Assert.True(row.SaveFailed);
        Assert.Equal(TrackStatus.Failed, row.Status);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains(row, vm.UnsavedRows);

        store.FailWrites = false;
        await vm.SaveUnsavedAsync();

        Assert.False(row.SaveFailed);
        Assert.Equal(TrackStatus.Saved, row.Status);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public void Notify_UsesPlatformSystemNotification()
    {
        var (vm, _) = CreateVm();
        var fake = new FakeNotifications();
        var previous = PlatformServices.Notifications;
        PlatformServices.Notifications = fake;
        try
        {
            vm.Notify("title", "message", PlatformNotificationSeverity.Warning);

            Assert.Equal("title", fake.LastTitle);
            Assert.Equal("message", fake.LastMessage);
            Assert.Equal(PlatformNotificationSeverity.Warning, fake.LastSeverity);
        }
        finally
        {
            PlatformServices.Notifications = previous;
            vm.Dispose();
        }
    }

    [Fact]
    public void Notify_Disabled_DoesNotSendSystemNotification_AndKeepsStatusBarText()
    {
        var (vm, _) = CreateVm(settings => settings.Ui.NotificationsEnabled = false);
        var fake = new FakeNotifications();
        var previous = PlatformServices.Notifications;
        PlatformServices.Notifications = fake;
        try
        {
            vm.StatusText = "已保存 2 个文件";
            vm.Notify("title", vm.StatusText, PlatformNotificationSeverity.Success);

            Assert.Null(fake.LastTitle);
            Assert.True(vm.HasStatusBarText);
            Assert.Equal("已保存 2 个文件", vm.StatusBarText);
        }
        finally
        {
            PlatformServices.Notifications = previous;
            vm.Dispose();
        }
    }

    [Fact]
    public void Notify_EnabledByDefault()
    {
        Assert.True(new AppSettings().Ui.NotificationsEnabled);
    }

    [Fact]
    public void Notify_WithoutPlatformNotification_IsNoOp()
    {
        var (vm, _) = CreateVm();
        var previous = PlatformServices.Notifications;
        PlatformServices.Notifications = null;
        try
        {
            vm.Notify("title", "message");
        }
        finally
        {
            PlatformServices.Notifications = previous;
            vm.Dispose();
        }
    }

    [Fact]
    public void StatusBarText_HidesReadyAndNotifiedStatus_ButKeepsUncoveredHints()
    {
        var (vm, _) = CreateVm();
        var fake = new FakeNotifications();
        var previous = PlatformServices.Notifications;
        PlatformServices.Notifications = fake;
        try
        {
            Assert.False(vm.HasStatusBarText);

            vm.StatusText = "请先选择文件";
            Assert.True(vm.HasStatusBarText);
            Assert.Equal("请先选择文件", vm.StatusBarText);

            vm.Notify("title", "请先选择文件");
            Assert.False(vm.HasStatusBarText);
        }
        finally
        {
            PlatformServices.Notifications = previous;
            vm.Dispose();
        }
    }

    [Fact]
    public void StatusBarText_KeptWhenSystemNotificationFails()
    {
        var (vm, _) = CreateVm();
        var fake = new FakeNotifications { Result = false };
        var previous = PlatformServices.Notifications;
        PlatformServices.Notifications = fake;
        try
        {
            vm.StatusText = "保存失败";
            vm.Notify("title", "保存失败", PlatformNotificationSeverity.Error);

            Assert.True(vm.HasStatusBarText);
            Assert.Equal("保存失败", vm.StatusBarText);
        }
        finally
        {
            PlatformServices.Notifications = previous;
            vm.Dispose();
        }
    }

    [Fact]
    public void StatusBarText_HiddenWhileProgressIsActive()
    {
        var (vm, _) = CreateVm();
        vm.Progress.Start("title", 2, () => { });
        vm.StatusText = "加载中";

        Assert.False(vm.HasStatusBarText);

        vm.Progress.Finish();
        Assert.True(vm.HasStatusBarText);
        Assert.Equal("加载中", vm.StatusBarText);
        vm.Dispose();
    }

    [Fact]
    public void Progress_TracksCountsAndBackgroundPill()
    {
        var progress = new OperationProgressViewModel();
        progress.Start("Auto-match", 4, () => { });

        Assert.True(progress.IsActive);
        Assert.True(progress.ShowPill);
        Assert.Equal(0, progress.Percent);

        progress.IsDialogOpen = true;
        Assert.False(progress.ShowPill);

        progress.Report(1, "a.flac");
        Assert.Equal(25d, progress.Percent);
        Assert.Equal(1, progress.Completed);
        Assert.Equal(4, progress.Total);

        progress.IsDialogOpen = false;
        Assert.True(progress.ShowPill);

        progress.Finish();
        Assert.False(progress.IsActive);
        Assert.False(progress.ShowPill);
        Assert.False(progress.CanCancel);
    }

    private static (MainWindowViewModel Vm, FakeTagStore Store) CreateVm(Action<AppSettings>? configure = null)
    {
        var store = new FakeTagStore();
        var settings = new AppSettings();
        configure?.Invoke(settings);
        var vm = new MainWindowViewModel(
            store,
            new TagSearchService([]),
            new CoverService(),
            new NullHistoryStore(),
            new NullSettingsStore(),
            settings);
        return (vm, store);
    }

    private sealed class FakeHandle(string fileName) : IFileHandle
    {
        private string _name = fileName;
        public string DisplayPath => "/music/" + _name;
        public string FileName => _name;
        public string FileNameWithoutExtension => Path.GetFileNameWithoutExtension(_name);
        public string Extension => Path.GetExtension(_name).ToLowerInvariant();
        public long Length => 0;
        public DateTime LastWriteTimeUtc => DateTime.UnixEpoch;
        public DateTime? CreationTimeUtc => null;
        public string Key => DisplayPath;
        public bool IsWritable => true;
        public bool CanRename => true;
        public string? DirectoryKey => null;
        public Stream OpenRead() => new MemoryStream();
        public Stream OpenReadWrite() => new MemoryStream();
        public IReadOnlyList<IFileHandle> GetSiblings() => [this];
        public IFileHandle Rename(string newFileName) => new FakeHandle(newFileName);
        public void SetLastWriteTimeUtc(DateTime utc) { }
    }

    private sealed class FakeTagStore : ITagStore
    {
        private readonly Dictionary<string, TrackTags> _tags = new(StringComparer.Ordinal);
        public bool FailWrites { get; set; }

        public bool CanHandle(string extension) => extension is ".flac" or ".mp3";

        public TrackItem Read(IFileHandle file, bool includePictures = true)
        {
            if (!_tags.TryGetValue(file.Key, out var tags))
            {
                var number = file.FileNameWithoutExtension.Length;
                tags = new TrackTags
                {
                    Title = "Song " + (number % 9 + 1),
                    Artist = "Artist",
                    Album = "Album",
                    Lyrics = "lyrics",
                };
                _tags[file.Key] = tags;
            }

            return new TrackItem
            {
                Path = file.DisplayPath,
                DisplayName = file.FileName,
                Tags = tags.Clone(),
                Info = new AudioInfo("FLAC", TimeSpan.FromMinutes(3), null, 44100, 2, 0),
                Status = TrackStatus.Loaded,
                Source = file,
            };
        }

        public IReadOnlyList<TagPicture> ReadPictures(IFileHandle file) => [];

        public void Write(IFileHandle file, TrackTags tags, TagWriteOptions options)
        {
            if (FailWrites) throw new IOException("disk full");
            _tags[file.Key] = tags.Clone();
        }
    }

    private sealed class NullSettingsStore : ISettingsStore
    {
        public string SettingsPath => "";
        public AppSettings Load() => new();
        public void Save(AppSettings settings) { }
    }

    private sealed class FakeNotifications : IPlatformNotifications
    {
        public string? LastTitle { get; private set; }
        public string? LastMessage { get; private set; }
        public PlatformNotificationSeverity LastSeverity { get; private set; }
        public bool Result { get; init; } = true;

        public Task<bool> ShowAsync(string title, string message,
            PlatformNotificationSeverity severity = PlatformNotificationSeverity.Info)
        {
            LastTitle = title;
            LastMessage = message;
            LastSeverity = severity;
            return Task.FromResult(Result);
        }
    }
}
