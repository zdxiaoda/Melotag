namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Edit;
using Melotag.Core.Models;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>批量编辑：选字段 + 选操作，实时预览哪些文件会被改成什么，确认后只改内存。</summary>
public partial class BatchEditDialog : ModalView
{
    private readonly IReadOnlyList<TrackRowViewModel> _rows = [];
    private bool _refreshing;

    public BatchEditDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public BatchEditDialog(IReadOnlyList<TrackRowViewModel> rows)
    {
        InitializeComponent();
        HookNarrowMode();

        _rows = rows;
        ScopeText.Text = Localizer.F("BatchEdit.Scope", rows.Count);

        FieldCombo.ItemsSource = BatchEdit.EditableFields
            .Select(field => Localizer.T($"Field.{field}"))
            .ToList();
        FieldCombo.SelectedIndex = 0;

        KindCombo.ItemsSource = new[]
        {
            Localizer.T("BatchEdit.Kind.SetValue"),
            Localizer.T("BatchEdit.Kind.AddAffix"),
            Localizer.T("BatchEdit.Kind.ReplaceText"),
        };
        KindCombo.SelectedIndex = 0;

        Refresh();
    }

    /// <summary>确认后的操作；取消或没有任何文件会变化时为 null。</summary>
    public BatchEditOperation? Operation { get; private set; }

    private FieldKey Field => BatchEdit.EditableFields[Math.Max(0, FieldCombo.SelectedIndex)];

    private BatchEditKind Kind => (BatchEditKind)Math.Clamp(KindCombo.SelectedIndex, 0, 2);

    private void OnFieldChanged(object? sender, SelectionChangedEventArgs e) => Refresh();

    private void OnKindChanged(object? sender, SelectionChangedEventArgs e) => Refresh();

    private void OnTextChanged(object? sender, TextChangedEventArgs e) => Refresh();

    private void OnMatchCaseChanged(object? sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            Operation = null;
            ApplyButton.IsEnabled = false;
            PreviewList.ItemsSource = null;
            Message.Text = "";
            PreviewHeader.Text = Localizer.T("BatchEdit.Preview");

            // 数值字段只有「设为固定值」有意义，其余操作直接禁用。
            var numeric = BatchEdit.IsNumeric(Field);
            KindCombo.IsEnabled = !numeric;
            if (numeric) KindCombo.SelectedIndex = 0;

            var kind = Kind;
            SetValuePanel.IsVisible = kind == BatchEditKind.SetValue;
            AffixPanel.IsVisible = kind == BatchEditKind.AddAffix;
            ReplacePanel.IsVisible = kind == BatchEditKind.ReplaceText;

            if (!TryBuildOperation(out var operation, out var error))
            {
                Message.Text = error;
                return;
            }

            var changes = new List<string>();
            foreach (var row in _rows)
            {
                var current = row.GetFieldText(Field);
                var next = BatchEdit.Apply(current, operation);
                if (string.Equals(current, next, StringComparison.Ordinal)) continue;

                changes.Add($"{row.FileName}：{current ?? "—"} → {next ?? "—"}");
            }

            PreviewHeader.Text = Localizer.F("BatchEdit.PreviewCount", changes.Count, _rows.Count);
            PreviewList.ItemsSource = changes.Take(200).ToList();

            if (changes.Count == 0)
            {
                Message.Text = Localizer.T("BatchEdit.NoChange");
                return;
            }

            Operation = operation;
            ApplyButton.IsEnabled = true;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private bool TryBuildOperation(out BatchEditOperation operation, out string error)
    {
        operation = null!;
        error = "";

        switch (Kind)
        {
            case BatchEditKind.SetValue:
                var value = ValueBox.Text ?? "";
                if (BatchEdit.IsNumeric(Field) &&
                    value.Trim().Length > 0 &&
                    !uint.TryParse(value.Trim(), out _))
                {
                    error = Localizer.T("BatchEdit.InvalidNumber");
                    return false;
                }

                operation = new BatchEditOperation(Field, BatchEditKind.SetValue, value);
                return true;

            case BatchEditKind.AddAffix:
                var prefix = PrefixBox.Text ?? "";
                var suffix = SuffixBox.Text ?? "";
                if (prefix.Length == 0 && suffix.Length == 0)
                {
                    error = Localizer.T("BatchEdit.NeedAffix");
                    return false;
                }

                operation = new BatchEditOperation(Field, BatchEditKind.AddAffix, prefix, suffix);
                return true;

            default:
                var find = FindBox.Text ?? "";
                if (find.Length == 0)
                {
                    error = Localizer.T("BatchEdit.NeedFind");
                    return false;
                }

                operation = new BatchEditOperation(
                    Field, BatchEditKind.ReplaceText, find, ReplaceBox.Text ?? "", MatchCaseCheck.IsChecked == true);
                return true;
        }
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        if (Operation is null) return;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
