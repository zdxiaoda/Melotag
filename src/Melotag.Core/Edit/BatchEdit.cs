namespace Melotag.Core.Edit;

using System.Globalization;
using Melotag.Core.Models;

public enum BatchEditKind
{
    /// <summary>把字段统一设为固定值（空值表示清空）。</summary>
    SetValue,

    /// <summary>在现有值前后拼接文本。</summary>
    AddAffix,

    /// <summary>在字段内查找并替换文本。</summary>
    ReplaceText,
}

/// <summary>
/// 一次批量编辑。字段含义随 <see cref="Kind"/> 变化：
/// <see cref="BatchEditKind.SetValue"/> 用 <see cref="Value"/>；
/// <see cref="BatchEditKind.AddAffix"/> 用 <see cref="Value"/> 作前缀、<see cref="Replacement"/> 作后缀；
/// <see cref="BatchEditKind.ReplaceText"/> 用 <see cref="Value"/> 查找、<see cref="Replacement"/> 替换。
/// </summary>
public sealed record BatchEditOperation(
    FieldKey Field,
    BatchEditKind Kind,
    string? Value = null,
    string? Replacement = null,
    bool MatchCase = false);

public static class BatchEdit
{
    /// <summary>
    /// 可批量编辑的字段。Lyricist 既不读也不写，歌词是多行文本，都不参与批量编辑。
    /// </summary>
    public static IReadOnlyList<FieldKey> EditableFields { get; } =
    [
        FieldKey.Title, FieldKey.Artist, FieldKey.Album, FieldKey.AlbumArtist,
        FieldKey.Year, FieldKey.Track, FieldKey.Disc,
        FieldKey.Genre, FieldKey.Comment, FieldKey.Composer,
    ];

    public static bool IsNumeric(FieldKey field) =>
        field is FieldKey.Year or FieldKey.Track or FieldKey.Disc;

    /// <summary>
    /// 计算某个字段应用操作后的文本；null 表示清空。
    /// 数值字段只支持 <see cref="BatchEditKind.SetValue"/>；不合法的组合是编程错误，直接抛异常。
    /// </summary>
    public static string? Apply(string? current, BatchEditOperation operation)
    {
        if (!EditableFields.Contains(operation.Field))
            throw new ArgumentException($"Field is not batch editable: {operation.Field}", nameof(operation));

        if (IsNumeric(operation.Field))
        {
            if (operation.Kind != BatchEditKind.SetValue)
                throw new ArgumentException(
                    $"Numeric field only supports {nameof(BatchEditKind.SetValue)}: {operation.Field}", nameof(operation));

            var text = operation.Value?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                throw new ArgumentException($"Not a valid number: {text}", nameof(operation));

            return number.ToString(CultureInfo.InvariantCulture);
        }

        switch (operation.Kind)
        {
            case BatchEditKind.SetValue:
                return TrackTags.Normalize(operation.Value);

            case BatchEditKind.AddAffix:
                if (string.IsNullOrEmpty(operation.Value) && string.IsNullOrEmpty(operation.Replacement))
                    throw new ArgumentException("Prefix and suffix are both empty.", nameof(operation));

                // 空字段保持为空：给没有值的行凭空造出「前缀+后缀」几乎总是噪声。
                if (string.IsNullOrWhiteSpace(current)) return current;

                return TrackTags.Normalize((operation.Value ?? "") + current + (operation.Replacement ?? ""));

            case BatchEditKind.ReplaceText:
                if (string.IsNullOrEmpty(operation.Value))
                    throw new ArgumentException("Find text is empty.", nameof(operation));
                if (current is null) return null;

                var comparison = operation.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                return TrackTags.Normalize(
                    current.Replace(operation.Value, operation.Replacement ?? "", comparison));

            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }
}
