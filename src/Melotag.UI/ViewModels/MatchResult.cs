namespace Melotag.UI.ViewModels;

using Melotag.Core.Merge;
using Melotag.Core.Sources;

/// <summary>
/// 低置信度候选：等用户在确认队列里逐条决定采纳还是跳过。仅内存态，窗口关闭即丢弃。
/// 携带入队时的覆盖选项与封面开关：确认应用必须与批量匹配时勾选的字段一致，
/// 不能因为进了队列就把没勾选的字段或封面一起写进去。
/// </summary>
public sealed record MatchResult(
    TrackRowViewModel Row,
    TagCandidate Candidate,
    double Score,
    /// <summary>入队时批量匹配的覆盖选项（含未勾选字段的 Ignore 规则）。</summary>
    OverwriteOptions Overwrite,
    /// <summary>入队时批量匹配是否勾选了封面。</summary>
    bool IncludeCover);