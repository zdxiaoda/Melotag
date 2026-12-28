namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Models;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>
/// 乱码修复：列出每个字段在各种编码下的重读结果，默认「不修改」，
/// 由用户决定采用哪一个。这里不做任何自动判断。
/// </summary>
public partial class MojibakeDialog : ModalView
{
    private readonly IReadOnlyList<MojibakeItemViewModel> _items = [];

    public MojibakeDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public MojibakeDialog(IReadOnlyList<MojibakeItemViewModel> items)
    {
        InitializeComponent();
        HookNarrowMode();

        _items = items;
        ScopeText.Text = Localizer.F("Mojibake.Scope", items.Count);
        ItemList.ItemsSource = items;

        var encodings = items
            .SelectMany(item => item.Encodings)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var options = new List<string> { Localizer.T("Mojibake.UniformNone") };
        options.AddRange(encodings);
        EncodingCombo.ItemsSource = options;
        EncodingCombo.SelectedIndex = 0;
    }

    /// <summary>确认后要写入的字段值；取消时为空。</summary>
    public IReadOnlyList<(TrackRowViewModel Row, FieldKey Field, string Value)> Edits { get; private set; } = [];

    private void OnEncodingChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (EncodingCombo.SelectedIndex <= 0)
        {
            // 「统一不修改」需要真正把所有行重置回不修改，而不是保留之前选过的编码。
            foreach (var item in _items)
                item.SelectedIndex = 0;
            Message.Text = "";
            return;
        }
        if (EncodingCombo.SelectedItem is not string encoding) return;

        var applied = 0;
        foreach (var item in _items)
            if (item.SelectEncoding(encoding)) applied++;

        Message.Text = Localizer.F("Mojibake.UniformApplied", encoding, applied, _items.Count);
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        var edits = _items
            .Where(item => item.SelectedValue is not null)
            .Select(item => (item.Row, item.Field, item.SelectedValue!))
            .ToList();

        if (edits.Count == 0)
        {
            Message.Text = Localizer.T("Mojibake.NothingSelected");
            return;
        }

        Edits = edits;
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
