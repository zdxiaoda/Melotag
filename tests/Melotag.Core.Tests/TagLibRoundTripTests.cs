namespace Melotag.Core.Tests;

using Melotag.Core.Abstractions;
using Melotag.Core.Files;
using Melotag.Core.Models;
using Melotag.Tags;
using TL = TagLib;

public class TagLibRoundTripTests
{
    [FfmpegTheory]
    [InlineData(".mp3")]
    [InlineData(".flac")]
    [InlineData(".ogg")]
    public void WriteThenRead_RoundTripsAllMappedFields(string extension)
    {
        var dir = Directory.CreateTempSubdirectory("musictag-tags-").FullName;
        var file = Path.Combine(dir, "sample" + extension);
        Assert.True(Ffmpeg.TryCreateSample(file, extension), "ffmpeg 生成测试样本失败");

        var store = new TagLibTagStore();
        var handle = new PhysicalFileHandle(file);

        var initial = store.Read(handle);
        Assert.Equal(TrackStatus.Loaded, initial.Status);
        Assert.False(string.IsNullOrWhiteSpace(initial.Info?.Format));

        var tags = new TrackTags
        {
            Title = "标题",
            Artist = "艺术家",
            Album = "专辑",
            AlbumArtist = "合辑艺术家",
            Year = 2024,
            Track = 7,
            Disc = 1,
            Genre = "Rock",
            Comment = "备注",
            Composer = "作曲",
            Lyricist = "作词",
            Lyrics = "[00:01.00]hello",
        };

        store.Write(handle, tags, new TagWriteOptions("2.3", KeepModifiedTime: true, WriteLyricsToTag: true));

        var actual = store.Read(new PhysicalFileHandle(file)).Tags;

        Assert.Equal(tags.Title, actual.Title);
        Assert.Equal(tags.Artist, actual.Artist);
        Assert.Equal(tags.Album, actual.Album);
        Assert.Equal(tags.AlbumArtist, actual.AlbumArtist);
        Assert.Equal(tags.Year, actual.Year);
        Assert.Equal(tags.Track, actual.Track);
        Assert.Equal(tags.Disc, actual.Disc);
        Assert.Equal(tags.Genre, actual.Genre);
        Assert.Equal(tags.Comment, actual.Comment);
        Assert.Equal(tags.Composer, actual.Composer);
        Assert.Equal(tags.Lyricist, actual.Lyricist);
        Assert.Equal(tags.Lyrics, actual.Lyrics);
    }

    /// <summary>作词按容器直写：ID3v2 走 TEXT 帧（2.3 / 2.4 编码不同），Xiph 走 LYRICIST 字段。</summary>
    [FfmpegTheory]
    [InlineData(".mp3", "2.3")]
    [InlineData(".mp3", "2.4")]
    [InlineData(".flac", "2.3")]
    [InlineData(".ogg", "2.3")]
    [InlineData(".wav", "2.3")]
    public void Write_Lyricist_RoundTripsAndClears(string extension, string id3v2Version)
    {
        var dir = Directory.CreateTempSubdirectory("musictag-lyricist-").FullName;
        try
        {
            var file = Path.Combine(dir, "sample" + extension);
            Assert.True(Ffmpeg.TryCreateSample(file, extension), "ffmpeg 生成测试样本失败");

            var store = new TagLibTagStore();
            var options = new TagWriteOptions(id3v2Version);

            store.Write(new PhysicalFileHandle(file), new TrackTags { Title = "t", Lyricist = "方文山" }, options);

            Assert.Equal("方文山", store.Read(new PhysicalFileHandle(file)).Tags.Lyricist);
            AssertLyricistOnDisk(file, extension, "方文山");

            // 清空作词必须真正写穿，而不是留着旧帧
            store.Write(new PhysicalFileHandle(file), new TrackTags { Title = "t" }, options);

            Assert.Null(store.Read(new PhysicalFileHandle(file)).Tags.Lyricist);
            AssertLyricistOnDisk(file, extension, null);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>首值没变时不动磁盘上的多值帧，与其他多值字段的差分写入保持一致。</summary>
    [FfmpegFact]
    public void Write_Lyricist_UnchangedFirstValue_KeepsMultiValueFrame()
    {
        var dir = Directory.CreateTempSubdirectory("musictag-lyricist-multi-").FullName;
        try
        {
            var file = Path.Combine(dir, "sample.mp3");
            Assert.True(Ffmpeg.TryCreateSample(file, ".mp3"), "ffmpeg 生成测试样本失败");

            using (var tl = TL.File.Create(file))
            {
                var tag = (TL.Id3v2.Tag)tl.GetTag(TL.TagTypes.Id3v2, true)!;
                tag.AddFrame(new TL.Id3v2.TextInformationFrame(new TL.ByteVector("TEXT"), TL.StringType.UTF8)
                {
                    Text = ["作词 A", "作词 B"],
                });
                tl.Save();
            }

            var store = new TagLibTagStore();
            store.Write(new PhysicalFileHandle(file), new TrackTags { Lyricist = "作词 A" }, new TagWriteOptions("2.4"));

            using (var tl = TL.File.Create(file))
            {
                var frames = ((TL.Id3v2.Tag)tl.GetTag(TL.TagTypes.Id3v2)!)
                    .GetFrames(new TL.ByteVector("TEXT"))
                    .OfType<TL.Id3v2.TextInformationFrame>()
                    .ToList();

                Assert.Equal(new[] { "作词 A", "作词 B" }, Assert.Single(frames).Text);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    private static void AssertLyricistOnDisk(string file, string extension, string? expected)
    {
        using var tl = TL.File.Create(file);

        if (tl.GetTag(TL.TagTypes.Id3v2) is TL.Id3v2.Tag id3v2)
        {
            var frames = id3v2.GetFrames(new TL.ByteVector("TEXT"))
                .OfType<TL.Id3v2.TextInformationFrame>()
                .ToList();

            if (expected is null) Assert.Empty(frames);
            else Assert.Equal(expected, Assert.Single(frames).Text[0]);
        }

        if (tl.GetTag(TL.TagTypes.Xiph) is TL.Ogg.XiphComment xiph)
        {
            if (expected is null) Assert.Empty(xiph.GetField("LYRICIST"));
            else Assert.Equal(expected, Assert.Single(xiph.GetField("LYRICIST")));
        }

        // 容器不能因为写作词被塞进多余的标签：FLAC 不该出现 ID3v2，MP3 不该出现 APE
        if (extension == ".flac") Assert.Null(tl.GetTag(TL.TagTypes.Id3v2));
        if (extension == ".mp3") Assert.Null(tl.GetTag(TL.TagTypes.Ape));
    }

    [FfmpegFact]
    public void Write_KeepModifiedTime_PreservesTimestamp()
    {
        var dir = Directory.CreateTempSubdirectory("musictag-mtime-").FullName;
        var file = Path.Combine(dir, "sample.flac");
        Assert.True(Ffmpeg.TryCreateSample(file, ".flac"), "ffmpeg 生成测试样本失败");

        var store = new TagLibTagStore();
        var handle = new PhysicalFileHandle(file);
        var original = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, original);
        handle.RefreshMetadata();
        var before = handle.LastWriteTimeUtc;

        store.Write(handle, new TrackTags { Title = "x" }, new TagWriteOptions(KeepModifiedTime: true));

        var after = new PhysicalFileHandle(file).LastWriteTimeUtc;
        Assert.Equal(before, after);
    }

    [FfmpegFact]
    public void Write_CoverPicture_RoundTrips()
    {
        var dir = Directory.CreateTempSubdirectory("musictag-cover-").FullName;
        var file = Path.Combine(dir, "sample.mp3");
        Assert.True(Ffmpeg.TryCreateSample(file, ".mp3"), "ffmpeg 生成测试样本失败");

        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9 };
        var store = new TagLibTagStore();
        store.Write(new PhysicalFileHandle(file), new TrackTags
        {
            Title = "cover",
            Pictures = [new TagPicture(jpeg, "image/jpeg", PictureKind.FrontCover, "front")],
        }, new TagWriteOptions(ReplacePictures: true));

        var tags = store.Read(new PhysicalFileHandle(file)).Tags;

        Assert.Single(tags.Pictures);
        Assert.Equal("image/jpeg", tags.Pictures[0].MimeType);
        Assert.Equal(jpeg, tags.Pictures[0].Data);

        var withoutPictures = store.Read(new PhysicalFileHandle(file), includePictures: false);
        Assert.True(withoutPictures.HasCover);
        Assert.Empty(withoutPictures.Tags.Pictures);
        Assert.NotNull(withoutPictures.ModifiedUtc);

        var pictures = store.ReadPictures(new PhysicalFileHandle(file));
        Assert.Single(pictures);
        Assert.Equal(jpeg, pictures[0].Data);
    }

    [FfmpegFact]
    public void Read_EmptyPictureFrame_DoesNotReportCover()
    {
        var dir = Directory.CreateTempSubdirectory("musictag-cover-empty-").FullName;
        var file = Path.Combine(dir, "sample.mp3");
        Assert.True(Ffmpeg.TryCreateSample(file, ".mp3"), "ffmpeg 生成测试样本失败");

        var store = new TagLibTagStore();
        store.Write(new PhysicalFileHandle(file), new TrackTags
        {
            Pictures = [new TagPicture([], "image/jpeg")],
        }, new TagWriteOptions(ReplacePictures: true));

        var result = store.Read(new PhysicalFileHandle(file), includePictures: false);

        Assert.False(result.HasCover);
        Assert.Empty(store.ReadPictures(new PhysicalFileHandle(file)));
    }

    [FfmpegFact]
    public void Write_WithoutReplacingPictures_KeepsExistingCover()
    {
        var dir = Directory.CreateTempSubdirectory("musictag-cover-keep-").FullName;
        var file = Path.Combine(dir, "sample.mp3");
        Assert.True(Ffmpeg.TryCreateSample(file, ".mp3"), "ffmpeg 生成测试样本失败");

        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9 };
        var store = new TagLibTagStore();
        store.Write(new PhysicalFileHandle(file), new TrackTags
        {
            Title = "before",
            Pictures = [new TagPicture(jpeg, "image/jpeg", PictureKind.FrontCover, "front")],
        }, new TagWriteOptions(ReplacePictures: true));

        // 模拟「没改封面直接保存」：标签里不带图片，且 ReplacePictures = false。
        var tags = new TrackTags { Title = "after" };
        store.Write(new PhysicalFileHandle(file), tags, new TagWriteOptions(ReplacePictures: false));

        var result = store.Read(new PhysicalFileHandle(file));
        Assert.Equal("after", result.Tags.Title);
        Assert.True(result.HasCover);
        Assert.Single(result.Tags.Pictures);
        Assert.Equal(jpeg, result.Tags.Pictures[0].Data);
    }
}
