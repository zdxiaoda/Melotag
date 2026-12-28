namespace Melotag.Core.Localization;

using System.Globalization;
using System.Resources;
using Melotag.Core.Services;

public static class CoreLocalizer
{
    private static readonly ResourceManager Resources =
        new("Melotag.Core.Localization.CoreStrings", typeof(CoreLocalizer).Assembly);

    private static readonly ChineseConversionService Chinese = new();

    public static string T(string key)
    {
        var culture = CultureInfo.CurrentUICulture;
        var value = Resources.GetString(key, culture) ?? key;
        return IsTraditionalChinese(culture) ? Chinese.ToTraditional(value) : value;
    }

    public static string F(string key) => T(key);

    public static string F(string key, object arg0) =>
        string.Format(CultureInfo.CurrentUICulture, T(key), arg0);

    public static string F(string key, object arg0, object arg1) =>
        string.Format(CultureInfo.CurrentUICulture, T(key), arg0, arg1);

    public static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentUICulture, T(key), args);

    internal static bool IsTraditionalChinese(CultureInfo culture) =>
        culture.Name.StartsWith("zh-hant", StringComparison.OrdinalIgnoreCase) ||
        culture.Name.StartsWith("zh-tw", StringComparison.OrdinalIgnoreCase) ||
        culture.Name.StartsWith("zh-hk", StringComparison.OrdinalIgnoreCase) ||
        culture.Name.StartsWith("zh-mo", StringComparison.OrdinalIgnoreCase) ||
        culture.Name.StartsWith("zh-cht", StringComparison.OrdinalIgnoreCase);
}
