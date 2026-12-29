namespace Melotag.Core.Sources;

using System.Buffers;
using System.Text;

/// <summary>
/// 文本源的匹配置信度启发式：在线搜索没有服务端打分时，用查询词与候选字段的
/// 归一化相似度近似。指纹源（AcoustID）自带真实 score，不经过这里。
/// 分数只用于「高置信度自动应用 / 低置信度排队确认」的阈值决策，宁可保守：
/// 带后缀杂质的候选（如 "晴天 (Live)"）应落到确认队列，而不是自动写入。
/// </summary>
public static class MatchScore
{
    /// <summary>
    /// 标题 / 艺术家 / 专辑按 0.5 / 0.3 / 0.2 加权，只用两端都有值的字段；
    /// 完全没有可比对信号时返回 0.5（存疑，而不是 0 或 1 的武断值）。
    /// </summary>
    public static double Evaluate(TagQuery query, TagCandidate candidate)
    {
        var total = 0.0;
        var weight = 0.0;

        // 没有标题时回落到文件名；常见的「歌手 - 歌名」「音轨号 - 歌手 - 歌名」拆开比对，
        // 否则整段文件名和纯歌名做编辑距离会把其实完全匹配的候选压到阈值以下。
        var useFileName = string.IsNullOrWhiteSpace(query.Title);
        var (fileTitle, fileArtist) = useFileName ? SplitFileName(query.FileName) : (null, null);
        var title = useFileName ? fileTitle : query.Title;
        var artist = string.IsNullOrWhiteSpace(query.Artist) ? fileArtist : query.Artist;

        Add(title, candidate.Title, 0.5);
        Add(artist, candidate.Artist, 0.3);
        Add(query.Album, candidate.Album, 0.2);
        return weight == 0 ? 0.5 : total / weight;

        void Add(string? left, string? right, double w)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return;
            total += w * Similarity(left, right);
            weight += w;
        }
    }

    private static (string? Title, string? Artist) SplitFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return (null, null);
        var parts = fileName.Split(
            [" - ", " – ", " — ", "－"],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return (fileName.Trim(), null);

        var title = parts[^1];
        var artist = parts[^2];
        return (title, artist.All(char.IsDigit) ? null : artist);
    }

    /// <summary>
    /// 相似度 0..1：归一化后完全相等为 1，否则取归一化编辑距离比。
    /// 刻意不做「短串被长串包含就算强匹配」的宽容处理：候选标题带 " (Live)"、
    /// " (Remastered 2003)" 这类后缀时必须明显低于 1，才能被阈值排进确认队列。
    /// </summary>
    public static double Similarity(string left, string right)
    {
        var a = Normalize(left);
        var b = Normalize(right);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;

        return 1.0 - Levenshtein(a.AsSpan(), b.AsSpan()) / (double)Math.Max(a.Length, b.Length);
    }

    private static string Normalize(string value)
    {
        try
        {
            return value.Normalize(NormalizationForm.FormC).Trim().ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            // 标签里混入非法 UTF-16 代理项时仍按原文比较，不能让整批评分崩溃。
            return value.Trim().ToLowerInvariant();
        }
    }

    /// <summary>经典两行编辑距离；歌词标题长度有限，O(mn) 足够。</summary>
    private static int Levenshtein(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        // 常见歌名远小于该阈值，用栈上缓冲避免每个候选都分配两个 int[]；
        // 超长文本回落到 ArrayPool，避免大栈帧。
        const int StackThreshold = 256;
        if (b.Length <= StackThreshold)
        {
            Span<int> buffer = stackalloc int[(b.Length + 1) * 2];
            return LevenshteinCore(a, b, buffer);
        }

        var rented = ArrayPool<int>.Shared.Rent((b.Length + 1) * 2);
        try
        {
            return LevenshteinCore(a, b, rented);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rented);
        }
    }

    private static int LevenshteinCore(ReadOnlySpan<char> a, ReadOnlySpan<char> b, Span<int> buffer)
    {
        var width = b.Length + 1;
        var previous = buffer[..width];
        var current = buffer.Slice(width, width);
        for (var j = 0; j <= b.Length; j++) previous[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }
            var swap = previous;
            previous = current;
            current = swap;
        }

        return previous[b.Length];
    }
}
