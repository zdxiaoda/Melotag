using Android.Content;
using Android.OS;
using Android.Provider;
using Melotag.Core.Abstractions;
using Melotag.Storage;
using AndroidEnvironment = Android.OS.Environment;
using AndroidUri = Android.Net.Uri;

namespace Melotag.Droid;

/// <summary>
/// Android 平台能力：数据目录放应用私有空间；
/// 封面导出走 MediaStore（Android 10+），失败时回退到应用外部目录。
/// </summary>
public sealed class AndroidPlatformHost : IPlatformHost
{
    private readonly Context _context;

    public AndroidPlatformHost(Context context)
    {
        _context = context;

        var dataDir = Path.Combine(context.FilesDir!.AbsolutePath, "data");
        Directory.CreateDirectory(dataDir);
        AppPaths.OverrideDataDirectory = dataDir;
    }

    public string DataDirectory => AppPaths.DataDirectory;

    public Task<string?> ExportCoverAsync(IFileHandle audio, byte[] data, string extension) =>
        Task.Run(() => Export(audio, data, extension));

    public Task<bool> OpenExternallyAsync(IFileHandle audio)
    {
        try
        {
            // SAF 句柄的 Key 就是 content:// URI，交给系统播放器时需要附带读授权。
            var uri = AndroidUri.Parse(audio.Key);
            if (uri is null) return Task.FromResult(false);

            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "audio/*");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            _context.StartActivity(intent);
            return Task.FromResult(true);
        }
        catch (Exception)
        {
            return Task.FromResult(false);
        }
    }

    private string? Export(IFileHandle audio, byte[] data, string extension)
    {
        var mime = extension == ".png" ? "image/png" : "image/jpeg";
        var baseName = audio.FileNameWithoutExtension;
        foreach (var invalid in Path.GetInvalidFileNameChars())
            baseName = baseName.Replace(invalid, '_');
        baseName = baseName.Replace('/', '_').Replace('\\', '_').Trim();
        if (string.IsNullOrWhiteSpace(baseName) || baseName is "." or "..") baseName = "cover";
        if (baseName.Length > 100) baseName = baseName[..100];
        var name = baseName + "-cover" + extension;
        var resolver = _context.ContentResolver!;

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
        {
            Android.Net.Uri? inserted = null;
            try
            {
                var values = new ContentValues();
                values.Put(MediaStore.MediaColumns.DisplayName, name);
                values.Put(MediaStore.MediaColumns.MimeType, mime);
                values.Put(MediaStore.MediaColumns.RelativePath, AndroidEnvironment.DirectoryPictures + "/Melotag");

                var collection = MediaStore.Images.Media.GetContentUri(MediaStore.VolumeExternalPrimary);
                inserted = resolver.Insert(collection, values);
                if (inserted is not null)
                {
                    using var output = resolver.OpenOutputStream(inserted);
                    if (output is null)
                    {
                        resolver.Delete(inserted, null, null);
                        inserted = null;
                    }
                    else
                    {
                        output.Write(data);
                        output.Flush();
                        return "Pictures/Melotag/" + name;
                    }
                }
            }
            catch
            {
                if (inserted is not null)
                {
                    try { resolver.Delete(inserted, null, null); } catch { }
                }
                // 回退到应用外部目录
            }
        }

        try
        {
            var root = _context.GetExternalFilesDir(AndroidEnvironment.DirectoryPictures)?.AbsolutePath
                       ?? _context.FilesDir!.AbsolutePath;
            var dir = Path.Combine(root, "Melotag");
            Directory.CreateDirectory(dir);

            var target = Path.Combine(dir, name);
            File.WriteAllBytes(target, data);
            return target;
        }
        catch
        {
            return null;
        }
    }
}
