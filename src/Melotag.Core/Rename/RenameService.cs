namespace Melotag.Core.Rename;

using Melotag.Core.Abstractions;
using Melotag.Core.Localization;
using Melotag.Core.Models;

public sealed record RenamePreview(IFileHandle Source, string TargetName, string? Error)
{
    /// <summary>
    /// 有效 = 无错误且文件名确实有变化。用 Ordinal 比较，因此「仅大小写不同」也算有效变化
    /// （大小写不敏感的文件系统上需要两步改名，由 <see cref="IFileHandle.Rename"/> 负责）。
    /// </summary>
    public bool IsValid => Error is null && RenameService.Differs(Source.FileName, TargetName);

    public string SourceName => Source.FileName;
}

public sealed record RenameResult(IFileHandle Old, IFileHandle New, IReadOnlyList<string> RenamedSiblings)
{
    /// <summary>
    /// 连带改名失败的兄弟文件（记录失败时的原文件名）。主文件改名失败仍会抛异常，不会记在这里。
    /// </summary>
    public IReadOnlyList<string> FailedSiblings { get; init; } = [];
}

/// <summary>文件改名：模板渲染、冲突规避、连带改名 .lrc/封面。</summary>
public sealed class RenameService
{
    /// <summary>渲染结果为空时的稳定错误标记，供 UI 本地化。</summary>
    public const string EmptyNameError = "empty-name";

    /// <summary>句柄未获得改名权限时的稳定错误标记，供 UI 本地化。</summary>
    public const string NotRenameableError = "not-renameable";

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp",
    };

    private readonly Dictionary<string, HashSet<string>> _nameCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<IFileHandle>> _siblingsCache = new(StringComparer.Ordinal);

    /// <summary>清空同目录文件名/兄弟句柄缓存。</summary>
    public void Invalidate()
    {
        _nameCache.Clear();
        _siblingsCache.Clear();
    }

    public RenamePreview Preview(IFileHandle file, TrackTags tags, string pattern, ISafeNamePolicy policy)
    {
        var errors = NamePattern.Validate(pattern, PatternDirection.Generate);
        if (errors.Count > 0)
            return new RenamePreview(file, file.FileName, Describe(errors[0]));

        if (!file.CanRename)
            return new RenamePreview(file, file.FileName, NotRenameableError);

        var rendered = NamePattern.Render(pattern, tags);
        var name = policy.Sanitize(rendered);
        if (IsBlankName(name))
            return new RenamePreview(file, file.FileName, EmptyNameError);

        return new RenamePreview(file, MakeUnique(file, name + file.Extension), null);
    }

    /// <summary>渲染 + Sanitize 后为空，或只剩分隔符/括号/空白（如 "-"、" - "、"."、"_"、"()"）。</summary>
    private static bool IsBlankName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;

        foreach (var c in name)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (c is '-' or '_' or '.' or '(' or ')' or '[' or ']') continue;
            return false;
        }

        return true;
    }

    public static string Describe(PatternError error) => error switch
    {
        PatternError.Empty => CoreLocalizer.T("Rename.Pattern.Empty"),
        PatternError.NoPlaceholder => CoreLocalizer.T("Rename.Pattern.NoPlaceholder"),
        PatternError.OnlyUnused => CoreLocalizer.T("Rename.Pattern.OnlyUnused"),
        PatternError.DuplicatePlaceholder => CoreLocalizer.T("Rename.Pattern.DuplicatePlaceholder"),
        PatternError.AdjacentPlaceholders => CoreLocalizer.T("Rename.Pattern.AdjacentPlaceholders"),
        PatternError.UnknownPlaceholder => CoreLocalizer.T("Rename.Pattern.UnknownPlaceholder"),
        _ => CoreLocalizer.T("Rename.Pattern.Unknown"),
    };

    public RenameResult Apply(RenamePreview preview, bool alsoRenameLyrics, bool alsoRenamePictures)
    {
        if (!preview.IsValid) throw new InvalidOperationException(preview.Error ?? CoreLocalizer.T("Rename.NoChanges"));

        var source = preview.Source;
        var oldBase = source.FileNameWithoutExtension;
        var newBase = Path.GetFileNameWithoutExtension(preview.TargetName);
        var renamed = new List<string>();
        var failed = new List<string>();
        var cacheChanges = new List<(string OldName, string NewName)>();
        var directoryKey = source.DirectoryKey;
        var completed = false;

        try
        {
            var siblings = GetSiblingsCached(source);
            var snapshot = siblings.ToList();
            var oldSourceKey = source.Key;
            var renamedFile = source.Rename(preview.TargetName);
            ReplaceCachedHandle(siblings, oldSourceKey, renamedFile);
            cacheChanges.Add((source.FileName, preview.TargetName));

            foreach (var sibling in snapshot)
            {
                if (string.Equals(sibling.Key, source.Key, StringComparison.Ordinal)) continue;

                var name = sibling.FileName;
                var ext = sibling.Extension;
                if (!name.StartsWith(oldBase, StringComparison.OrdinalIgnoreCase)) continue;

                var isLyrics = ext.Equals(".lrc", StringComparison.OrdinalIgnoreCase);
                var isImage = ImageExtensions.Contains(ext);
                if ((isLyrics && !alsoRenameLyrics) || (isImage && !alsoRenamePictures) || (!isLyrics && !isImage)) continue;

                var suffix = name[oldBase.Length..];
                var isCompanion = suffix.Length == 0
                    || suffix[0] == '.'
                    || suffix.StartsWith(" (", StringComparison.Ordinal)
                    || suffix.StartsWith("-cover", StringComparison.OrdinalIgnoreCase)
                    || suffix.StartsWith("_cover", StringComparison.OrdinalIgnoreCase);
                if (!isCompanion) continue;

                var target = newBase + suffix;
                if (siblings.Any(s =>
                        !string.Equals(s.Key, sibling.Key, StringComparison.Ordinal) &&
                        string.Equals(s.FileName, target, StringComparison.OrdinalIgnoreCase))) continue;
                if (!sibling.CanRename)
                {
                    failed.Add(name);
                    continue;
                }

                try
                {
                    var oldSiblingKey = sibling.Key;
                    var renamedSibling = sibling.Rename(target);
                    ReplaceCachedHandle(siblings, oldSiblingKey, renamedSibling);
                    renamed.Add(target);
                    cacheChanges.Add((name, target));
                }
                catch (IOException)
                {
                    // 单个兄弟文件失败不影响主文件，但要回传给调用方而不是静默吞掉
                    failed.Add(name);
                }
                catch (UnauthorizedAccessException)
                {
                    failed.Add(name);
                }
                catch (InvalidOperationException)
                {
                    failed.Add(name);
                }
            }

            completed = true;
            return new RenameResult(source, renamedFile, renamed) { FailedSiblings = failed };
        }
        finally
        {
            // 成功时只增量更新缓存（批量改名不再 O(N²) 重扫目录）；失败时保守失效。
            if (completed && directoryKey is not null &&
                _nameCache.TryGetValue(directoryKey, out var cached))
            {
                foreach (var (oldName, newName) in cacheChanges)
                {
                    cached.Remove(oldName);
                    cached.Add(newName);
                }
            }
            else
            {
                Invalidate();
            }
        }
    }

    /// <summary>文件名是否有变化：Ordinal 比较，因此仅大小写不同也算变化。</summary>
    internal static bool Differs(string currentName, string newName) =>
        !string.Equals(currentName, newName, StringComparison.Ordinal);

    /// <summary>按显式文件名（不含扩展名）改名，用于简繁转换等场景。</summary>
    public RenameResult ApplyExact(IFileHandle file, string newBaseName, ISafeNamePolicy policy, bool alsoRenameLyrics, bool alsoRenamePictures)
    {
        if (!file.CanRename) throw new InvalidOperationException(NotRenameableError);

        var name = policy.Sanitize(newBaseName);
        if (IsBlankName(name)) throw new InvalidOperationException(CoreLocalizer.T("Rename.EmptyNewFileName"));

        var target = MakeUnique(file, name + file.Extension);
        if (!Differs(file.FileName, target))
            return new RenameResult(file, file, []);

        return Apply(new RenamePreview(file, target, null), alsoRenameLyrics, alsoRenamePictures);
    }

    private string MakeUnique(IFileHandle file, string targetName)
    {
        if (string.Equals(file.FileName, targetName, StringComparison.OrdinalIgnoreCase))
            return targetName;

        var names = Names(file);
        if (names.Count == 0 || !names.Contains(targetName)) return targetName;

        var stem = Path.GetFileNameWithoutExtension(targetName);
        var ext = Path.GetExtension(targetName);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!names.Contains(candidate)) return candidate;
        }

        return targetName;
    }

    private List<IFileHandle> GetSiblingsCached(IFileHandle file)
    {
        var key = file.DirectoryKey;
        if (key is null) return file.GetSiblings().ToList();

        if (_siblingsCache.TryGetValue(key, out var cached)) return cached;
        var siblings = file.GetSiblings().ToList();
        _siblingsCache[key] = siblings;
        return siblings;
    }

    private static void ReplaceCachedHandle(List<IFileHandle> siblings, string oldKey, IFileHandle replacement)
    {
        for (var i = 0; i < siblings.Count; i++)
        {
            if (!string.Equals(siblings[i].Key, oldKey, StringComparison.Ordinal)) continue;
            siblings[i] = replacement;
            return;
        }
        siblings.Add(replacement);
    }

    private HashSet<string> Names(IFileHandle file)
    {
        var key = file.DirectoryKey;
        if (key is null) return [];

        if (_nameCache.TryGetValue(key, out var cached)) return cached;

        var names = new HashSet<string>(GetSiblingsCached(file).Select(s => s.FileName), StringComparer.OrdinalIgnoreCase);
        _nameCache[key] = names;
        return names;
    }
}
