namespace Melotag.Core.Lyrics;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

public sealed class LrcLine
{
    public List<TimeSpan> Times { get; } = [];
    public string Text { get; set; } = string.Empty;
    public bool HasTime => Times.Count > 0;
}

/// <summary>LRC 解析与处理：重排/移除/偏移时间标签、去空行、去头部标签、合并译文。</summary>
public sealed partial class LrcDocument
{
    /// <summary>时间戳的匹配模式；歌词编辑器的着色层共用同一份，避免两边各写一份而出现「解析得出但高亮不出」的缝隙。</summary>
    public const string TimeTokenPattern = @"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]";

    [GeneratedRegex(TimeTokenPattern)]
    private static partial Regex TimeToken();

    [GeneratedRegex(@"^\[[A-Za-z][A-Za-z0-9_-]*:[^\]]*\]$")]
    private static partial Regex HeadTag();

    /// <summary>[offset:±毫秒] 头部标签，用于整体平移时间轴。</summary>
    [GeneratedRegex(@"^\[\s*offset\s*:\s*([+-]?\d+)\s*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetTag();

    public List<LrcLine> Lines { get; } = [];

    public static LrcDocument Parse(string text)
    {
        var doc = new LrcDocument();

        // 行首可能有被当作正文的 BOM（从网络/子串拼接来的歌词常见）
        var body = text.Length > 0 && text[0] == '\uFEFF' ? text.AsSpan(1) : text.AsSpan();
        var offsetMs = 0;
        var pos = 0;

        // 逐行扫描，避免 Replace 两份整串拷贝与 Split 的 string[] 分配。
        while (true)
        {
            var end = pos;
            while (end < body.Length && body[end] is not ('\r' or '\n')) end++;

            var raw = body[pos..end].ToString();
            var line = new LrcLine();
            var consumed = ParseTimeTags(raw, line);
            line.Text = consumed > 0 ? raw[consumed..] : raw;

            // [offset:] 只作为时间轴平移指令消费，不再保留在正文里，
            // 否则保存后再次解析会重复叠加偏移。
            var offsetValue = 0;
            var isOffset = !line.HasTime &&
                OffsetTag().Match(line.Text.Trim()) is { Success: true } offset &&
                int.TryParse(offset.Groups[1].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out offsetValue);
            if (isOffset)
            {
                offsetMs += offsetValue;
            }
            else
            {
                doc.Lines.Add(line);
            }

            if (end >= body.Length) break;
            if (body[end] == '\r' && end + 1 < body.Length && body[end + 1] == '\n') end++;
            pos = end + 1;
        }

        // 整体应用 [offset:]，而不是留在正文里由调用方自行处理
        if (offsetMs != 0) doc.Shift(TimeSpan.FromMilliseconds(offsetMs));

        return doc;
    }

    /// <summary>解析行首的时间标签，返回已消费的字符数。</summary>
    private static int ParseTimeTags(string raw, LrcLine line)
    {
        var consumed = 0;

        while (true)
        {
            var m = TimeToken().Match(raw, consumed);
            if (!m.Success || m.Index != consumed) break;

            line.Times.Add(ToTimeSpan(m));
            consumed += m.Length;

            // 时间标签之间可能用空格/制表符分隔（"[00:01.00] [00:02.00]hello"）。
            // 先探测：只有确认后面还有时间标签才提交这些空白，
            // 否则 "[00:01.00] hello" 的正文前导空格会被吃掉。
            var probe = consumed;
            while (probe < raw.Length && raw[probe] is ' ' or '\t') probe++;

            if (probe == consumed) continue;   // 紧邻下一个标签，交给下一轮直接匹配
            if (probe >= raw.Length) break;

            var next = TimeToken().Match(raw, probe);
            if (!next.Success || next.Index != probe) break;

            consumed = probe;
        }

        return consumed;
    }

    private static TimeSpan ToTimeSpan(Match m)
    {
        var minutes = int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
        var seconds = int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
        var fraction = m.Groups[3].Success ? m.Groups[3].ValueSpan : ReadOnlySpan<char>.Empty;
        var ms = fraction.Length switch
        {
            0 => 0,
            1 => int.Parse(fraction, CultureInfo.InvariantCulture) * 100,
            2 => int.Parse(fraction, CultureInfo.InvariantCulture) * 10,
            _ => int.Parse(fraction[..3], CultureInfo.InvariantCulture),
        };
        return new TimeSpan(0, 0, minutes, seconds, ms);
    }

    private static string FormatTime(TimeSpan t)
    {
        var totalMinutes = (int)t.TotalMinutes;
        var hundredths = t.Milliseconds / 10;
        return $"[{totalMinutes:00}:{t.Seconds:00}.{hundredths:00}]";
    }

    /// <summary>把「一行多时间戳」拆成逐行，并按时间升序（无时间的元信息行排在末尾）。</summary>
    public void ReformatTimeTags()
    {
        var expanded = new List<LrcLine>(Lines.Count);
        foreach (var line in Lines)
        {
            if (line.Times.Count <= 1)
            {
                expanded.Add(line);
                continue;
            }

            foreach (var time in line.Times)
            {
                var copy = new LrcLine { Text = line.Text };
                copy.Times.Add(time);
                expanded.Add(copy);
            }
        }

        var timed = expanded.Where(l => l.HasTime).OrderBy(l => l.Times[0]).ToList();
        var untimed = expanded.Where(l => !l.HasTime).ToList();
        timed.AddRange(untimed);

        Lines.Clear();
        Lines.AddRange(timed);
    }

    public void RemoveTimeTags()
    {
        foreach (var line in Lines) line.Times.Clear();
    }

    /// <summary>
    /// 把文本里的时间戳全部重写成 <c>[mm:ss.cc]</c> 固定宽度，配合等宽字体即实现时间列对齐。
    /// 与 <see cref="Parse"/>/<see cref="ToLrcText"/> 往返不同：不应用 [offset:] 头、
    /// 不拆多时间戳行、不排序、不改动时间戳以外的任何字符（含正文与空白）。
    /// 时间精度与 <see cref="ToLrcText"/> 一致：三位小数的毫秒会被截到百分之一秒。
    /// </summary>
    public static string NormalizeTimeTagWidths(string text) =>
        TimeToken().Replace(text, match => FormatTime(ToTimeSpan(match)));

    /// <summary>
    /// 整体平移时间轴。若平移会让最早的一行低于 0，则统一按最早时间截断（等价于把最早一行挪到 0），
    /// 保留行间相对间隔；逐行 clamp 会把前几行压成同一时间点。
    /// </summary>
    public void Shift(TimeSpan delta)
    {
        var earliest = TimeSpan.MaxValue;
        foreach (var line in Lines)
        {
            foreach (var time in line.Times)
            {
                if (time < earliest) earliest = time;
            }
        }

        if (earliest == TimeSpan.MaxValue) return;   // 没有任何时间轴

        if (earliest + delta < TimeSpan.Zero) delta = -earliest;

        foreach (var line in Lines)
        {
            for (var i = 0; i < line.Times.Count; i++)
            {
                line.Times[i] += delta;
            }
        }
    }

    public void RemoveBlankLines() => Lines.RemoveAll(l => string.IsNullOrWhiteSpace(l.Text));

    /// <summary>删除 [ti:]、[ar:]、[offset:] 这类头部元信息行，保留正文时间轴。</summary>
    public void RemoveHeadTags() => Lines.RemoveAll(l => !l.HasTime && HeadTag().IsMatch(l.Text.AsSpan().Trim()));

    /// <summary>把译文按相同时间戳合并到原文行尾（原文 + 连接符 + 译文）。</summary>
    public void MergeTranslation(LrcDocument translated, string connector)
    {
        var byTime = new Dictionary<TimeSpan, string>();
        var untimedTexts = new List<string>();

        foreach (var line in translated.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;

            var text = line.Text.Trim();
            if (!line.HasTime)
            {
                if (HeadTag().IsMatch(text)) continue;
                untimedTexts.Add(text);
                continue;
            }

            foreach (var time in line.Times)
            {
                // 译文重复同一时间戳时追加，不要后者覆盖前者
                byTime[time] = byTime.TryGetValue(time, out var existing)
                    ? existing + connector + text
                    : text;
            }
        }

        var untimedIndex = 0;
        foreach (var line in Lines)
        {
            if (!line.HasTime)
            {
                // 无时间轴的原文行按行序回退匹配
                if (string.IsNullOrWhiteSpace(line.Text) || HeadTag().IsMatch(line.Text.AsSpan().Trim())) continue;
                if (untimedIndex >= untimedTexts.Count) continue;

                AppendTranslation(line, untimedTexts[untimedIndex++], connector);
                continue;
            }

            // 一行多个时间戳时，命中任意一个就把译文合并到该行（ToLrcText 会为每个时间戳输出）
            foreach (var time in line.Times)
            {
                if (!byTime.TryGetValue(time, out var text)) continue;

                AppendTranslation(line, text, connector);
                break;
            }
        }
    }

    private static void AppendTranslation(LrcLine line, string text, string connector) =>
        line.Text = string.IsNullOrWhiteSpace(line.Text) ? text : line.Text.TrimEnd() + connector + text;

    public string ToLrcText()
    {
        var sb = new StringBuilder();
        foreach (var line in Lines)
        {
            if (line.Times.Count == 0)
            {
                sb.Append(line.Text).Append('\n');
                continue;
            }

            foreach (var time in line.Times)
                sb.Append(FormatTime(time)).Append(line.Text).Append('\n');
        }

        return sb.ToString().TrimEnd();
    }

    public string ToPlainText() =>
        string.Join(Environment.NewLine, Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l => l.Text.TrimEnd()));
}
