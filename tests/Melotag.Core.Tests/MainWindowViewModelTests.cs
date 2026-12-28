namespace Melotag.Core.Tests;

using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using Melotag.Core.Services;
using Melotag.Core.Sources;
using Melotag.Storage;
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

    private static (MainWindowViewModel Vm, FakeTagStore Store) CreateVm()
    {
        var store = new FakeTagStore();
        var settings = new AppSettings();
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
}
