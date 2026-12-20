namespace Melotag.UI.Views;

using Melotag.Core.Sources;
using Melotag.UI.Localization;

/// <summary>把本次搜索中各在线源的失败原因按国内/国际分组展示。</summary>
internal static class SourceStatusUi
{
    public static string Describe(
        TagSearchService search,
        SourceCapability capability,
        IReadOnlyList<string> sourceOrder,
        bool alwaysShow = true)
    {
        var enabled = search.Sources
            .Where(s => (s.Capabilities & capability) != 0)
            .Where(s => s.IsConfigured)
            .Where(s => sourceOrder.Contains(s.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var hasFailure = enabled.Any(s => !string.IsNullOrWhiteSpace(s.LastError) || !string.IsNullOrWhiteSpace(s.Warning));
        if (!alwaysShow && !hasFailure) return "";

        var groups = new List<string>();
        if (DescribeGroup(enabled, domestic: true) is { } domestic)
            groups.Add(Localizer.F("SourceStatus.Group", Localizer.T("SourceStatus.Domestic"), domestic));
        if (DescribeGroup(enabled, domestic: false) is { } international)
            groups.Add(Localizer.F("SourceStatus.Group", Localizer.T("SourceStatus.International"), international));

        if (groups.Count == 0)
            return alwaysShow ? Localizer.T("SourceStatus.Ok") : "";
        return string.Join(Localizer.T("SourceStatus.GroupSeparator"), groups);
    }

    private static string? DescribeGroup(IReadOnlyList<ITagSource> sources, bool domestic)
    {
        var group = sources.Where(s => TagSearchService.IsDomestic(s.Id) == domestic).ToList();
        if (group.Count == 0) return null;

        var problems = group
            .Select(s => (Source: s, Message: string.IsNullOrWhiteSpace(s.LastError) ? s.Warning : s.LastError))
            .Where(item => !string.IsNullOrWhiteSpace(item.Message))
            .ToList();
        if (problems.Count == 0) return Localizer.T("SourceStatus.Ok");

        return string.Join(
            Localizer.T("SourceStatus.ListSeparator"),
            problems.Select(item => Localizer.F(
                "SourceStatus.Failure",
                Localizer.SourceName(item.Source.Id, item.Source.DisplayName),
                item.Message!.Trim())));
    }
}
