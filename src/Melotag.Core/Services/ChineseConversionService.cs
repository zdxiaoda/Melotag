namespace Melotag.Core.Services;

using OpenCC;

/// <summary>简繁转换（OpenCC 纯 C# 移植，MIT）。tw2 使用台湾日常用词规则。</summary>
public sealed class ChineseConversionService
{
    private static readonly Lazy<Func<string, string>> ToTraditionalConverter =
        new(() => OpenCC.Converter("cn", "tw2"), isThreadSafe: true);

    private static readonly Lazy<Func<string, string>> ToSimplifiedConverter =
        new(() => OpenCC.Converter("tw2", "cn"), isThreadSafe: true);

    /// <summary>
    /// OpenCC 的转换器是第三方实现，没有公开的线程安全保证（内部词典/缓冲可能被复用）；
    /// 转换器是静态共享的，锁也必须是静态的，否则 Localizer/CoreLocalizer/ViewModel
    /// 各自实例化后会并发进入同一个转换器。
    /// </summary>
    private static readonly Lock Gate = new();

    public string ToTraditional(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        lock (Gate) return ToTraditionalConverter.Value(text);
    }

    public string ToSimplified(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        lock (Gate) return ToSimplifiedConverter.Value(text);
    }
}
