namespace Melotag.UI.Controls;

using Avalonia;
using Avalonia.Controls;

/// <summary>把 <see cref="TrackColumns"/> 的列 id 附加到 TableViewColumn 上，便于代码查找与持久化。</summary>
public sealed class TableViewColumnTag
{
    public static readonly AttachedProperty<string?> IdProperty =
        AvaloniaProperty.RegisterAttached<TableViewColumnTag, TableViewColumn, string?>("Id");

    public static string? GetId(TableViewColumn column) => column.GetValue(IdProperty);

    public static void SetId(TableViewColumn column, string? value) => column.SetValue(IdProperty, value);
}
