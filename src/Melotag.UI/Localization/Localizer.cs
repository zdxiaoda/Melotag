namespace Melotag.UI.Localization;

using System.ComponentModel;
using System.Globalization;
using System.Resources;
using Melotag.Core.Services;

/// <summary>
/// 简中 / 繁中 / 英 / 日资源入口。XAML 通过 <see cref="TrExtension"/> 绑定
/// <see cref="LocalizedString.Value"/>，代码通过 <see cref="T"/> / <see cref="F"/> 取文案。
/// 繁中（zh-Hant）不维护独立 resx，读取简中资源后经 OpenCC 运行时转换。
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("Melotag.UI.Localization.Strings", typeof(Localizer).Assembly);

    // 在首次 SetLanguage 改写 CurrentUICulture 之前固化系统语言，供“自动”选项使用。
    private static readonly string SystemLanguage = DetectSystemLanguage(CultureInfo.CurrentUICulture);

    public static Localizer Instance { get; } = new();

    private readonly Dictionary<string, LocalizedString> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly Lock _sync = new();
    private readonly ChineseConversionService _chinese = new();
    private CultureInfo _culture = CultureInfo.GetCultureInfo("zh-Hans");

    /// <summary>
    /// 纯品牌 key 不做简繁转换：品牌名的字形由随包子集字体提供。
    /// 含品牌名的混合文案在转换前会保护品牌 token，只转换其余文字。
    /// </summary>
    private static readonly HashSet<string> UnconvertedKeys = new(StringComparer.Ordinal)
    {
        "App.Name",
        "App.ShortName",
    };

    private const string BrandZhToken = "\uE000";
    private const string BrandEnToken = "\uE001";

    private Localizer()
    {
    }

    public string this[string key]
    {
        get
        {
            lock (_sync)
            {
                if (_cache.TryGetValue(key, out var cached)) return cached;

                var culture = _culture.Name == "zh-Hant"
                    ? CultureInfo.GetCultureInfo("zh-Hans")
                    : _culture;
                var value = Resources.GetString(key, culture) ?? key;
                if (_culture.Name == "zh-Hant" && !UnconvertedKeys.Contains(key))
                    value = ConvertTraditionalPreservingBrand(value);

                _cache[key] = value;
                return value;
            }
        }
    }

    private string ConvertTraditionalPreservingBrand(string value)
    {
        if (!value.Contains("音签", StringComparison.Ordinal) &&
            !value.Contains("Melotag", StringComparison.Ordinal))
            return _chinese.ToTraditional(value);

        var protectedText = value
            .Replace("音签", BrandZhToken, StringComparison.Ordinal)
            .Replace("Melotag", BrandEnToken, StringComparison.Ordinal);
        return _chinese.ToTraditional(protectedText)
            .Replace(BrandZhToken, "音签", StringComparison.Ordinal)
            .Replace(BrandEnToken, "Melotag", StringComparison.Ordinal);
    }

    public string CurrentLanguage => _culture.Name;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    /// <summary>取得某个 key 的可观察字符串，供 XAML 绑定并随语言切换刷新。</summary>
    public LocalizedString Get(string key)
    {
        lock (_strings)
        {
            if (!_strings.TryGetValue(key, out var value))
            {
                value = new LocalizedString(key);
                _strings[key] = value;
            }

            return value;
        }
    }

    public static string T(string key) => Instance[key];

    public static string F(string key) => Instance[key];

    public static string F(string key, object? arg0) =>
        string.Format(Instance._culture, Instance[key], arg0);

    public static string F(string key, object? arg0, object? arg1) =>
        string.Format(Instance._culture, Instance[key], arg0, arg1);

    public static string F(string key, params object?[] args)
    {
        var format = Instance[key];
        return args.Length == 0 ? format : string.Format(Instance._culture, format, args);
    }

    public static string SourceName(string id, string fallback)
    {
        var key = $"Source.{id}";
        var value = Instance[key];
        return value == key ? fallback : value;
    }

    /// <summary>把设置值解析成受支持的语言代码（zh-Hans / ja / en）。</summary>
    public static string ResolveLanguage(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting) || setting.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return SystemLanguage;

        return Normalize(setting);
    }

    public void SetLanguage(string language)
    {
        var normalized = ResolveLanguage(language);
        LocalizedString[] strings;
        lock (_sync)
        {
            _culture = normalized switch
            {
                "zh-Hans" => CultureInfo.GetCultureInfo("zh-Hans"),
                "zh-Hant" => CultureInfo.GetCultureInfo("zh-Hant"),
                "ja" => CultureInfo.GetCultureInfo("ja"),
                _ => CultureInfo.GetCultureInfo("en"),
            };

            _cache.Clear();
            CultureInfo.CurrentUICulture = _culture;

            lock (_strings)
            {
                strings = [.. _strings.Values];
            }
        }

        foreach (var value in strings)
            value.Refresh();

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        LanguageChanged?.Invoke();
    }

    private static string DetectSystemLanguage(CultureInfo culture) =>
        IsHant(culture.Name)
            ? "zh-Hant"
            : culture.TwoLetterISOLanguageName switch
            {
                "zh" => "zh-Hans",
                "ja" => "ja",
                _ => "en",
            };

    private static string Normalize(string setting)
    {
        if (IsHant(setting)) return "zh-Hant";
        if (setting.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-Hans";
        if (setting.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "ja";
        return "en";
    }

    /// <summary>繁中相关的语言/地区标记（zh-Hant、zh-TW、zh-HK、zh-MO 及旧式 zh-CHT）。</summary>
    private static bool IsHant(string name) =>
        name.StartsWith("zh-hant", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("zh-tw", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("zh-hk", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("zh-mo", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("zh-cht", StringComparison.OrdinalIgnoreCase);
}

/// <summary>单个资源 key 的可观察值；语言切换时刷新 <see cref="Value"/>。</summary>
public sealed class LocalizedString : INotifyPropertyChanged
{
    internal LocalizedString(string key) => Key = key;

    public string Key { get; }

    public string Value => Localizer.Instance[Key];

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
}
