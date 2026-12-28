namespace Melotag.Core.Tests;

using System.Globalization;
using Melotag.UI.Dialogs;

public class ITunesRegionOptionsTests
{
    [Fact]
    public void Create_UsesStableEnglishNames_NotLocalizedOrNativeNames()
    {
        var options = ITunesRegionOptions.Create("CN");

        Assert.Equal("CN — China", options.Single(o => o.Code == "CN").Display);
        Assert.Equal("US — United States", options.Single(o => o.Code == "US").Display);
        Assert.Equal("JP — Japan", options.Single(o => o.Code == "JP").Display);

        // 所有选项都来自英文字段，不含汉字等会因缺字体而乱码的本地化名称。
        Assert.All(options, option =>
        {
            Assert.StartsWith(option.Code + " — ", option.Display, StringComparison.Ordinal);
            Assert.DoesNotContain(option.Display, c => c is >= '\u2E80' and <= '\u9FFF');
        });
    }

    [Fact]
    public void Create_IsSortedByCode_AndContainsNoDuplicateCodes()
    {
        var options = ITunesRegionOptions.Create("CN");

        Assert.Equal(options.Count, options.Select(o => o.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(options.Select(o => o.Code).OrderBy(c => c, StringComparer.Ordinal), options.Select(o => o.Code));
    }

    [Fact]
    public void Create_InsertsUnknownConfiguredCode()
    {
        var options = ITunesRegionOptions.Create("xx");

        var option = Assert.Single(options, o => o.Code == "XX");
        Assert.Equal("XX", option.Display);
        Assert.Equal(0, options.IndexOf(option));
    }

    [Fact]
    public void Create_EmptyCode_DefaultsToChina()
    {
        var options = ITunesRegionOptions.Create("   ");

        Assert.Equal("CN — China", options.Single(o => o.Code == "CN").Display);
        Assert.DoesNotContain(options, o => o.Display == "");
    }

    [Fact]
    public void Create_MatchesEnglishNameAcrossCultures()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                if (region.TwoLetterISORegionName.Length == 2)
                    expected.TryAdd(region.TwoLetterISORegionName.ToUpperInvariant(), region.EnglishName);
            }
            catch (ArgumentException)
            {
            }
        }

        var options = ITunesRegionOptions.Create("CN");
        foreach (var option in options)
        {
            if (!expected.TryGetValue(option.Code, out var englishName)) continue;
            Assert.Equal($"{option.Code} — {englishName}", option.Display);
        }
    }
}
