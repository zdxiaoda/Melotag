namespace Melotag.Tags;

using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using TL = TagLib;

/// <summary>TagLib# 后端。原程序的引擎就是 TagLib C++ 的改名分支，语义最接近。</summary>
public sealed class TagLibTagStore : ITagStore
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // .tta / .dff: TagLib# 2.3 未实现，实测 Create 直接抛 UnsupportedFormatException
        ".mp3", ".flac", ".ape", ".wv", ".mpc",
        ".ogg", ".opus", ".m4a", ".mp4", ".wav", ".aif", ".aiff",
        ".wma", ".dsf",
    };

    /// <summary>Id3v2 的默认版本是全局静态状态，多线程同时写会互相污染，必须串行化。</summary>
    private static readonly object Id3v2VersionGate = new();

    public bool CanHandle(string extension) => SupportedExtensions.Contains(extension);

    public TrackItem Read(IFileHandle file, bool includePictures = true)
    {
        using var tl = TL.File.Create(new HandleAbstraction(file));
        var tag = tl.Tag;
        var properties = tl.Properties;

        var tags = new TrackTags
        {
            Title = TrackTags.Normalize(tag.Title),
            Artist = TrackTags.Normalize(tag.FirstPerformer),
            Album = TrackTags.Normalize(tag.Album),
            AlbumArtist = TrackTags.Normalize(tag.FirstAlbumArtist),
            Year = tag.Year == 0 ? null : tag.Year,
            Track = tag.Track == 0 ? null : tag.Track,
            Disc = tag.Disc == 0 ? null : tag.Disc,
            Genre = TrackTags.Normalize(tag.FirstGenre),
            Comment = TrackTags.Normalize(tag.Comment),
            Composer = TrackTags.Normalize(tag.FirstComposer),
            Lyricist = TrackTags.Normalize(ReadLyricist(tl)),
            Lyrics = TrackTags.Normalize(tag.Lyrics),
        };

        var pictures = tag.Pictures;
        if (includePictures)
            CopyPictures(pictures, tags.Pictures);
        var hasCover = pictures.Any(p => p.Data is { Count: > 0 and <= MaxPictureBytes });

        return new TrackItem
        {
            Path = file.DisplayPath,
            DisplayName = file.FileName,
            HasCover = hasCover,
            ModifiedUtc = file.LastWriteTimeUtc > DateTime.UnixEpoch ? file.LastWriteTimeUtc : null,
            CreatedUtc = file.CreationTimeUtc,
            Tags = tags,
            // 展示用容器格式（"FLAC"），不要用 MIME（taglib/flac 对用户没有意义）
            Info = new AudioInfo(
                Format: FormatName(file.Extension),
                Duration: properties?.Duration ?? TimeSpan.Zero,
                BitrateKbps: properties?.AudioBitrate is > 0 ? properties.AudioBitrate : null,
                SampleRateHz: properties?.AudioSampleRate is > 0 ? properties.AudioSampleRate : null,
                Channels: properties?.AudioChannels is > 0 ? properties.AudioChannels : null,
                SizeBytes: file.Length),
            Status = TrackStatus.Loaded,
            Source = file,
        };
    }

    public IReadOnlyList<TagPicture> ReadPictures(IFileHandle file)
    {
        using var tl = TL.File.Create(new HandleAbstraction(file));
        var result = new List<TagPicture>();
        CopyPictures(tl.Tag.Pictures, result);
        return result;
    }

    private const int MaxPictureBytes = 32 * 1024 * 1024;
    private const int MaxPictureCount = 20;

    private static void CopyPictures(IEnumerable<TL.IPicture> pictures, List<TagPicture> target)
    {
        long totalBytes = 0;
        foreach (var picture in pictures)
        {
            if (target.Count >= MaxPictureCount) break;
            if (picture.Data is null || picture.Data.Count == 0) continue;
            if (picture.Data.Count > MaxPictureBytes) continue;
            totalBytes += picture.Data.Count;
            if (totalBytes > MaxPictureBytes * 2) break;
            var mime = string.IsNullOrWhiteSpace(picture.MimeType)
                ? GuessMime(picture.Data.Data)
                : picture.MimeType;
            target.Add(new TagPicture(
                picture.Data.Data,
                mime,
                ToPictureKind(picture.Type),
                picture.Description));
        }
    }

    /// <summary>只有 FrontCover / BackCover 有意义，其余（Artist 等各种编号）统一归为 Other。</summary>
    private static PictureKind ToPictureKind(TL.PictureType type) => type switch
    {
        TL.PictureType.FrontCover => PictureKind.FrontCover,
        TL.PictureType.BackCover => PictureKind.BackCover,
        _ => PictureKind.Other,
    };

    public void Write(IFileHandle file, TrackTags tags, TagWriteOptions options)
    {
        var originalWriteTime = file.LastWriteTimeUtc;
        var isId3v2 = file.Extension.ToLowerInvariant() is ".mp3" or ".wav" or ".aif" or ".aiff" or ".dsf";

        if (isId3v2) WriteId3v2(file, tags, options);
        else WriteCore(file, tags, options);

        if (options.KeepModifiedTime) file.SetLastWriteTimeUtc(originalWriteTime);
    }

    private static void WriteId3v2(IFileHandle file, TrackTags tags, TagWriteOptions options)
    {
        lock (Id3v2VersionGate)
        {
            var previousVersion = TL.Id3v2.Tag.DefaultVersion;
            var previousForce = TL.Id3v2.Tag.ForceDefaultVersion;
            try
            {
                // Id3v2Version 允许为 null（旧配置 / JSON 里显式 null），不能用 ! 或直接解引用
                TL.Id3v2.Tag.DefaultVersion =
                    options.Id3v2Version?.StartsWith("2.4", StringComparison.Ordinal) == true ? (byte)4 : (byte)3;
                TL.Id3v2.Tag.ForceDefaultVersion = true;

                WriteCore(file, tags, options);
            }
            finally
            {
                TL.Id3v2.Tag.DefaultVersion = previousVersion;
                TL.Id3v2.Tag.ForceDefaultVersion = previousForce;
            }
        }
    }

    private static void WriteCore(IFileHandle file, TrackTags tags, TagWriteOptions options)
    {
        using var tl = TL.File.Create(new HandleAbstraction(file));
        var tag = tl.Tag;

        tag.Title = tags.Title ?? string.Empty;
        tag.Album = tags.Album ?? string.Empty;
        tag.Comment = tags.Comment ?? string.Empty;

        var year = tags.Year ?? 0;
        if (tag.Year != year) tag.Year = year;

        tag.Track = tags.Track ?? 0;
        tag.Disc = tags.Disc ?? 0;

        // 差分写入：首值相同时保持磁盘上的多值数组不动，
        // 否则「只改标题」会把 "A; B" 这类多值字段压平成单值。
        ApplyMultiValue(tag.Genres, tags.Genre, value => tag.Genres = value);
        ApplyMultiValue(tag.Performers, tags.Artist, value => tag.Performers = value);
        ApplyMultiValue(tag.AlbumArtists, tags.AlbumArtist, value => tag.AlbumArtists = value);
        ApplyMultiValue(tag.Composers, tags.Composer, value => tag.Composers = value);

        if (options.WriteLyricsToTag)
            tag.Lyrics = tags.Lyrics ?? string.Empty;

        WriteLyricist(tl, file.Extension, tags.Lyricist);

        if (options.ReplacePictures)
        {
            tag.Pictures = tags.Pictures
                .Select(p => (TL.IPicture)new TL.Picture(new TL.ByteVector(p.Data))
                {
                    MimeType = p.MimeType,
                    Type = (TL.PictureType)(int)p.Kind,
                    Description = p.Description,
                })
                .ToArray();
        }

        tl.Save();
    }

    private static void ApplyMultiValue(string[]? current, string? incoming, Action<string[]> apply)
    {
        var existing = current ?? Array.Empty<string>();
        var next = string.IsNullOrWhiteSpace(incoming) ? Array.Empty<string>() : new[] { incoming };

        // 首值相同：磁盘上可能还有更多值，保持原数组，别压平
        if (existing.Length > 0 && next.Length > 0 && string.Equals(existing[0], next[0], StringComparison.Ordinal))
            return;

        // 磁盘上本来就空、也不打算写：什么都不做
        if (existing.Length == 0 && next.Length == 0) return;

        apply(next);
    }

    // TagLib# 2.3 没有暴露 Lyricist，按容器直接读写对应帧 / 字段。
    private const string Id3v2LyricistFrame = "TEXT";
    private const string XiphLyricistField = "LYRICIST";
    private const string ApeLyricistItem = "Lyricist";

    private static readonly TL.TagTypes[] LyricistContainers =
        [TL.TagTypes.Id3v2, TL.TagTypes.Xiph, TL.TagTypes.Ape];

    private static string? ReadLyricist(TL.File file)
    {
        if (file.GetTag(TL.TagTypes.Id3v2) is TL.Id3v2.Tag id3v2 &&
            ReadId3v2Lyricist(id3v2) is { } fromId3v2) return fromId3v2;

        if (file.GetTag(TL.TagTypes.Xiph) is TL.Ogg.XiphComment xiph &&
            ReadXiphLyricist(xiph) is { } fromXiph) return fromXiph;

        if (file.GetTag(TL.TagTypes.Ape) is TL.Ape.Tag ape &&
            ReadApeLyricist(ape) is { } fromApe) return fromApe;

        return null;
    }

    private static string? ReadId3v2Lyricist(TL.Id3v2.Tag tag) =>
        tag.GetFrames(new TL.ByteVector(Id3v2LyricistFrame))
            .OfType<TL.Id3v2.TextInformationFrame>()
            .SelectMany(frame => frame.Text ?? [])
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim();

    private static string? ReadXiphLyricist(TL.Ogg.XiphComment tag) =>
        tag.GetField(XiphLyricistField)?
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim();

    private static string? ReadApeLyricist(TL.Ape.Tag tag) =>
        tag.GetItem(ApeLyricistItem)?
            .ToStringArray()?
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim();

    /// <summary>
    /// 写入作词：已存在的容器全部同步（与 <c>tl.Tag</c> 写其他字段的方式一致），
    /// 没有任何容器时才按扩展名建主容器——避免给 FLAC 塞 ID3v2、给 MP3 塞 APE。
    /// 清空（null）会移除帧 / 字段，让「清空作词」能真正写穿。
    /// </summary>
    private static void WriteLyricist(TL.File file, string extension, string? value)
    {
        var primary = PrimaryLyricistContainer(extension);
        // 真实不支持作词的容器（AIFF/MP4/WMA 等）必须直接跳过：
        // 它们的 File.Tag 可能是 ID3v2.2/其他容器，不能通过 Apply(file.Tag) 误写 TEXT 帧。
        if (primary is null) return;

        var next = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var seen = new List<TL.Tag>();

        void Apply(TL.Tag? tag)
        {
            if (tag is null) return;
            var type = ContainerTypeOf(tag);
            if (type is null || seen.Any(existing => ContainerTypeOf(existing) == type)) return;
            seen.Add(tag);

            switch (tag)
            {
                case TL.Id3v2.Tag id3v2: WriteId3v2Lyricist(id3v2, next); break;
                case TL.Ogg.XiphComment xiph: WriteXiphLyricist(xiph, next); break;
                case TL.Ape.Tag ape: WriteApeLyricist(ape, next); break;
            }
        }

        // 先处理 File.Tag 本身：Aiff 等容器的 Tag 就是 ID3v2，必须直接改它才会被 Save 持久化；
        // 对其调用 GetTag(type, create:true) 可能拿到未挂入保存流程的新实例，帧会丢失。
        Apply(file.Tag);

        foreach (var type in LyricistContainers)
        {
            if (seen.Any(existing => ContainerTypeOf(existing) == type)) continue;

            var tag = file.GetTag(type);
            if (tag is null && next is not null && type == primary)
            {
                tag = file.Tag is { } own && ContainerTypeOf(own) == type
                    ? own
                    : file.GetTag(type, create: true);
            }

            Apply(tag);
        }
    }

    private static TL.TagTypes? ContainerTypeOf(TL.Tag tag) => tag switch
    {
        TL.Id3v2.Tag => TL.TagTypes.Id3v2,
        TL.Ogg.XiphComment => TL.TagTypes.Xiph,
        TL.Ape.Tag => TL.TagTypes.Ape,
        _ => null,
    };

    /// <summary>
    /// MP4（©wrt）与 WMA（WM/Writer）的作词语义存疑，不在支持范围；
    /// AIFF 在 TagLib# 中强制为 ID3v2.2（帧 ID 只有 3 字符，没有 TEXT 帧），也无法写入作词。
    /// </summary>
    private static TL.TagTypes? PrimaryLyricistContainer(string extension) => extension.ToLowerInvariant() switch
    {
        ".mp3" or ".wav" or ".dsf" => TL.TagTypes.Id3v2,
        ".flac" or ".ogg" or ".opus" => TL.TagTypes.Xiph,
        ".ape" or ".wv" or ".mpc" => TL.TagTypes.Ape,
        _ => null,
    };

    // 三个容器都遵循同样的差分写入：首值相同时不动磁盘上的多值数组。

    private static void WriteId3v2Lyricist(TL.Id3v2.Tag tag, string? value)
    {
        if (string.Equals(ReadId3v2Lyricist(tag), value, StringComparison.Ordinal)) return;

        tag.RemoveFrames(new TL.ByteVector(Id3v2LyricistFrame));
        if (value is null) return;

        // ID3v2.3 只认 ISO-8859-1 / UTF-16，UTF-8 要到 2.4 才允许。
        // 看标签自身的版本而不是全局 DefaultVersion：只有 .mp3 走 WriteId3v2 的版本锁，
        // .wav/.aif/.dsf 等容器不设置全局状态，读全局会拿到与该标签无关的版本。
        var encoding = tag.Version >= 4 ? TL.StringType.UTF8 : TL.StringType.UTF16;
        tag.AddFrame(new TL.Id3v2.TextInformationFrame(new TL.ByteVector(Id3v2LyricistFrame), encoding)
        {
            Text = [value],
        });
    }

    private static void WriteXiphLyricist(TL.Ogg.XiphComment tag, string? value)
    {
        if (string.Equals(ReadXiphLyricist(tag), value, StringComparison.Ordinal)) return;

        if (value is null) tag.RemoveField(XiphLyricistField);
        else tag.SetField(XiphLyricistField, [value]);
    }

    private static void WriteApeLyricist(TL.Ape.Tag tag, string? value)
    {
        if (string.Equals(ReadApeLyricist(tag), value, StringComparison.Ordinal)) return;

        if (value is null) tag.RemoveItem(ApeLyricistItem);
        else tag.SetItem(new TL.Ape.Item(ApeLyricistItem, value));
    }

    private static string? FormatName(string extension)
    {
        var name = extension.TrimStart('.');
        return name.Length == 0 ? null : name.ToUpperInvariant();
    }

    private static string GuessMime(byte[] data)
    {
        if (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8) return "image/jpeg";
        if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "image/png";
        if (data.Length > 2 && data[0] == 0x42 && data[1] == 0x4D) return "image/bmp";
        if (data.Length > 3 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46) return "image/gif";
        if (data.Length > 12 &&
            data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            return "image/webp";

        // 认不出来时不要谎报成 jpeg
        return "application/octet-stream";
    }

    private sealed class HandleAbstraction : TL.File.IFileAbstraction
    {
        private readonly IFileHandle _handle;

        public HandleAbstraction(IFileHandle handle) => _handle = handle;

        // TagLib 用 Name 推断扩展名 / 拼临时文件路径，必须是带扩展名的文件名，而不是展示路径
        public string Name => _handle.FileName;
        public Stream ReadStream => _handle.OpenRead();
        public Stream WriteStream => _handle.OpenReadWrite();
        public void CloseStream(Stream stream) => stream.Dispose();
    }
}
