namespace Melotag.UI.Dialogs;

using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>保存前预览：列出未保存的行与字段级差异，确认后只写回勾选的行。</summary>
public partial class SavePreviewDialog : ModalView
{
    private readonly List<SavePreviewRow> _rows = [];

    public SavePreviewDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public SavePreviewDialog(IReadOnlyList<TrackRowViewModel> rows) : this()
    {
        _rows.AddRange(rows.Select(row => new SavePreviewRow(row)));
        RowList.ItemsSource = _rows;
        Summary.Text = Localizer.F("SavePreview.Summary", _rows.Count);
    }

    /// <summary>确认保存的行。</summary>
    public IReadOnlyList<TrackRowViewModel> SelectedRows =>
        _rows.Where(row => row.IsChecked).Select(row => row.Row).ToList();

    private void OnSelectAll(object? sender, RoutedEventArgs e) => SetAll(true);

    private void OnSelectNone(object? sender, RoutedEventArgs e) => SetAll(false);

    private void SetAll(bool value)
    {
        foreach (var row in _rows) row.IsChecked = value;
    }

    private void OnSave(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}

/// <summary>预览里的一行：勾选状态 + 文件名 + 差异文本。</summary>
public sealed partial class SavePreviewRow : ObservableObject
{
    private const int MaxValueLength = 120;

    [ObservableProperty] private bool isChecked = true;

    public SavePreviewRow(TrackRowViewModel row)
    {
        Row = row;
        FileName = row.FileName;

        var changes = row.DirtyFields()
            .Select(change => $"{Localizer.T($"Field.{change.Field}")}: {Show(change.Saved)} → {Show(change.Current)}")
            .ToList();

        if (row.PicturesDirty) changes.Insert(0, Localizer.T("SavePreview.CoverChanged"));

        Changes = changes;
    }

    public TrackRowViewModel Row { get; }

    public string FileName { get; }

    public IReadOnlyList<string> Changes { get; }

    private static string Show(string? value)
    {
        if (string.IsNullOrEmpty(value)) return Localizer.T("SavePreview.Empty");

        var flat = value.ReplaceLineEndings(" ⏎ ");
        return flat.Length <= MaxValueLength ? flat : flat[..MaxValueLength] + "…";
    }
}
