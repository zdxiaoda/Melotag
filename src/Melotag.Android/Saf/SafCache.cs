namespace Melotag.Droid;

using System.Security.Cryptography;
using System.Text;
using Android.Content;
using AndroidUri = Android.Net.Uri;

/// <summary>SAF 文档在应用私有目录中的缓存路径。</summary>
internal static class SafCache
{
    public static string PathFor(Context context, string uriKey, string displayName, long size = 0, long modifiedMs = 0) =>
        Path.Combine(context.FilesDir!.AbsolutePath, "mediacache",
            StableHash($"{uriKey}|{size}|{modifiedMs}"), Sanitize(displayName));

    public static string PathFor(Context context, AndroidUri uri, string displayName, long size = 0, long modifiedMs = 0) =>
        PathFor(context, uri.ToString()!, displayName, size, modifiedMs);

    private static string StableHash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    private static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") return "audio";

        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Replace('/', '_').Replace('\\', '_').Trim();
        if (name is "" or "." or "..") return "audio";

        if (name.Length > 120)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 16) ext = "";
            name = name[..(120 - ext.Length)] + ext;
        }

        return name;
    }

    public static void CleanupOld(Context context, TimeSpan maxAge)
    {
        try
        {
            var root = Path.Combine(context.FilesDir!.AbsolutePath, "mediacache");
            if (!Directory.Exists(root)) return;
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // 忽略单个缓存文件清理失败。
                }
            }
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
                catch { }
            }
        }
        catch
        {
            // 清理失败不影响启动。
        }
    }
}
