namespace Melotag.Storage;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

public interface ISettingsStore
{
    string SettingsPath { get; }
    AppSettings Load();
    void Save(AppSettings settings);
}

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>保证同一实例的写入串行化（读-改-写设置时不会互相覆盖半写文件）。</summary>
    private readonly object _saveLock = new();

    public JsonSettingsStore(string? path = null)
    {
        SettingsPath = path ?? Path.Combine(AppPaths.ConfigDirectory, "settings.json");
    }

    public string SettingsPath { get; }

    /// <summary>Load 因暂时性 IO/权限错误降级为默认配置；此状态下禁止 Save 覆盖原文件。</summary>
    public bool LoadDegraded { get; private set; }

    public AppSettings Load()
    {
        LoadDegraded = false;
        try
        {
            if (!File.Exists(SettingsPath))
                return CreateDefault();

            string json;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    json = File.ReadAllText(SettingsPath);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 2)
                {
                    Thread.Sleep(50);
                }
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            settings.Migrate();
            return settings;
        }
        catch (JsonException)
        {
            // 只有内容损坏才隔离；暂时性 IO/权限错误不能把有效配置改名丢掉。
            return RecoverFromBrokenFile();
        }
        catch (IOException)
        {
            LoadDegraded = true;
            return CreateDefault();
        }
        catch (UnauthorizedAccessException)
        {
            LoadDegraded = true;
            return CreateDefault();
        }
    }

    public void Save(AppSettings settings)
    {
        if (LoadDegraded) return;
        lock (_saveLock)
        {
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    var existed = Directory.Exists(dir);
                    Directory.CreateDirectory(dir);
                    if (!existed) StoragePermissions.EnsureDirectory(dir);
                }

                // 临时文件名带进程号 + GUID：多进程/多实例共用同一 settings.json 时不会撞同一个 tmp。
                var tmp = SettingsPath + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
                StoragePermissions.EnsureFile(tmp);
                File.Move(tmp, SettingsPath, overwrite: true);
                StoragePermissions.EnsureFile(SettingsPath);
            }
            catch (IOException)
            {
                // 磁盘满/只读时不能因为保存设置而让 UI 事件崩溃。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>默认配置也要走一次迁移，避免 SettingsVersion 一直是 0、每次启动重复迁移。</summary>
    private static AppSettings CreateDefault()
    {
        var fresh = new AppSettings();
        fresh.Migrate();
        return fresh;
    }

    private AppSettings RecoverFromBrokenFile()
    {
        QuarantineBrokenFile();
        return CreateDefault();
    }

    /// <summary>把损坏的 settings.json 改名/复制成 settings.json.bad-&lt;时间戳&gt;，便于事后排查。</summary>
    private void PruneBrokenFiles()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var name = Path.GetFileName(SettingsPath);
            var files = Directory.GetFiles(dir, name + ".bad-*")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(5)
                .ToList();
            foreach (var file in files)
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch
        {
        }
    }

    private void QuarantineBrokenFile()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var badPath = SettingsPath + ".bad-" + stamp;
            for (var index = 1; File.Exists(badPath); index++)
                badPath = SettingsPath + ".bad-" + stamp + "-" + index.ToString(CultureInfo.InvariantCulture);

            try
            {
                File.Move(SettingsPath, badPath);
                StoragePermissions.EnsureFile(badPath);
                PruneBrokenFiles();
                return;
            }
            catch (IOException)
            {
                // 文件被占用时退化为复制（下次启动还能再试一次改名）
                File.Copy(SettingsPath, badPath);
                StoragePermissions.EnsureFile(badPath);
            }
        }
        catch (IOException)
        {
            // 隔离失败不影响启动
        }
        catch (UnauthorizedAccessException)
        {
            // 隔离失败不影响启动
        }
    }
}

internal static class StoragePermissions
{
    public static void EnsureDirectory(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch
        {
        }
    }

    public static void EnsureFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
        }
    }
}

public static class AppPaths
{
    /// <summary>平台头（Android）在启动最早期设置，优先于环境变量，统一覆盖配置/数据/缓存目录。</summary>
    public static string? OverrideDataDirectory { get; set; }

    /// <summary>配置目录（settings.json）：Linux 遵循 XDG_CONFIG_HOME，Windows/macOS 用 ApplicationData。</summary>
    public static string ConfigDirectory => Resolve("MELOTAG_CONFIG_DIR", () =>
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(root, "Melotag");
    });

    /// <summary>持久数据目录（history.db）：Linux 遵循 XDG_DATA_HOME，Windows 用 LocalApplicationData。</summary>
    public static string DataDirectory => Resolve("MELOTAG_DATA_DIR", () =>
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local)) return Path.Combine(local, "Melotag");
        }
        if (OperatingSystem.IsMacOS())
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "Library", "Application Support", "Melotag");
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var dataRoot = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(dataRoot, "Melotag");
    });

    /// <summary>可重建缓存目录（cover-spool）：Linux 遵循 XDG_CACHE_HOME，Windows/macOS 用系统缓存目录。</summary>
    public static string CacheDirectory => Resolve("MELOTAG_CACHE_DIR", () =>
    {
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            var cacheRoot = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            return Path.Combine(cacheRoot, "Melotag");
        }
        if (OperatingSystem.IsMacOS())
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "Library", "Caches", "Melotag");
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            local = Path.GetTempPath();
        return Path.Combine(local, "Melotag", "cache");
    });

    private static string Resolve(string environmentVariable, Func<string> fallback)
    {
        if (!string.IsNullOrWhiteSpace(OverrideDataDirectory)) return OverrideDataDirectory;
        var explicitDir = Environment.GetEnvironmentVariable("MELOTAG_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir)) return explicitDir;
        var explicitSpecific = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(explicitSpecific)) return explicitSpecific;
        return fallback();
    }
}
