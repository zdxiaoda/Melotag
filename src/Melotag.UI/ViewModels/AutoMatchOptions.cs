namespace Melotag.UI.ViewModels;

using Melotag.Core.Merge;
using Melotag.Core.Models;

/// <summary>批量自动匹配的用户选择：覆盖方式、字段、封面开关、在线源顺序与置信度策略。</summary>
public sealed record AutoMatchOptions(
    OverwriteRule Rule,
    IReadOnlySet<FieldKey> Fields,
    bool IncludeCover,
    IReadOnlyList<string> SourceOrder,
    /// <summary>置信度达到该值的候选直接应用，其余进确认队列。</summary>
    double Threshold = 0.85,
    /// <summary>关闭时所有候选都进确认队列，由用户逐条决定。</summary>
    bool AutoApply = true,
    /// <summary>只用指纹查询：源顺序里 AcoustID 置首，查询不带文件名与已有标签，避免杂乱文件名把文本源带偏。</summary>
    bool FingerprintFirst = false);
