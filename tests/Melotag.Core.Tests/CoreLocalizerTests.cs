using System.Globalization;
using Melotag.Core.Localization;
using Melotag.Core.Rename;

namespace Melotag.Core.Tests;

public sealed class CoreLocalizerTests
{
    [Theory]
    [InlineData("zh-CN", "模板不能为空")]
    [InlineData("en-US", "The template cannot be empty")]
    [InlineData("ja-JP", "テンプレートを入力してください")]
    public void DescribeUsesCurrentUiCulture(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(expected, RenameService.Describe(PatternError.Empty));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TraditionalChineseUsesConvertedFallback()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hant");
            Assert.Equal("樣板不能為空", CoreLocalizer.T("Rename.Pattern.Empty"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
