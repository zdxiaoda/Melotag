namespace Melotag.UI.Dialogs;

using System.Globalization;

internal sealed record ITunesRegionOption(string Code, string Display);

/// <summary>
/// iTunes 商店地区下拉选项。名称固定取 <see cref="RegionInfo.EnglishName"/>：
/// 它不受当前界面语言/ICU 数据影响，也避免 NativeName/DisplayName 在缺字体系统上出现生僻字乱码。
/// 显示格式固定为「代码 — 英文名」，例如「CN — China」。
/// </summary>
internal static class ITunesRegionOptions
{
    public static List<ITunesRegionOption> Create(string currentCode)
    {
        var code = string.IsNullOrWhiteSpace(currentCode) ? "CN" : currentCode.Trim().ToUpperInvariant();
        var options = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(culture =>
            {
                try
                {
                    return new RegionInfo(culture.Name);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            })
            .Where(region => region is not null && region.TwoLetterISORegionName.Length == 2)
            .GroupBy(region => region!.TwoLetterISORegionName, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First()!;
                var name = string.IsNullOrWhiteSpace(first.EnglishName)
                    ? group.Key
                    : first.EnglishName;
                return new ITunesRegionOption(group.Key.ToUpperInvariant(), $"{group.Key.ToUpperInvariant()} — {name}");
            })
            .OrderBy(option => option.Code, StringComparer.Ordinal)
            .ToList();

        if (options.All(option =>
                !string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase)))
            options.Insert(0, new ITunesRegionOption(code, code));

        return options;
    }
}
