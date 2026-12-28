namespace Melotag.UI.Platform;

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Melotag.Core.Abstractions;
using Melotag.Core.Files;
using Melotag.UI.Localization;

/// <summary>桌面 / 浏览器实现：Avalonia StorageProvider + 本地路径。</summary>
public sealed class StorageProviderFilePicker : IFilePickerPlatform
{
    private static FilePickerFileType CreateAudioFileType() => new(Localizer.T("FileType.Audio"))
    {
        Patterns =
        [
            "*.mp3", "*.flac", "*.ape", "*.wv", "*.tta", "*.mpc",
            "*.ogg", "*.opus", "*.m4a", "*.mp4", "*.wav", "*.aif", "*.aiff",
            "*.wma", "*.dsf", "*.dff",
        ],
    };

    public bool SupportsFolderPick => true;

    public async Task<IReadOnlyList<IFileHandle>> PickFilesAsync(TopLevel top)
    {
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localizer.T("FileType.PickAudio"),
                AllowMultiple = true,
                FileTypeFilter = [CreateAudioFileType(), FilePickerFileTypes.All],
            });

            return files
                .Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => (IFileHandle)new PhysicalFileHandle(p!))
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<IFileHandle>> PickFolderAsync(TopLevel top, Func<string, bool>? filter = null)
    {
        try
        {
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Localizer.T("FileType.PickFolder"),
                AllowMultiple = false,
            });

            var paths = folders
                .Select(f => f.TryGetLocalPath())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .ToList();

            // 大目录的递归枚举会卡住 UI 线程，放到后台执行；与拖放/命令行统一不额外跳过隐藏/系统文件。
            return await Task.Run(() =>
            {
                var result = new List<IFileHandle>();
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                };
                foreach (var path in paths)
                {
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(path, "*", options))
                        {
                            if (filter is not null && !filter(Path.GetExtension(file))) continue;
                            try { result.Add(new PhysicalFileHandle(file)); }
                            catch { /* 单个文件元数据读取失败不阻断整批 */ }
                        }
                    }
                    catch (Exception)
                    {
                        // 目录在枚举前被删除/无权限等：跳过该目录。
                    }
                }

                return (IReadOnlyList<IFileHandle>)result;
            });
        }
        catch (Exception)
        {
            return [];
        }
    }
}
