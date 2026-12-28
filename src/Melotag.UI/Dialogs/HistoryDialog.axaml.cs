namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using Melotag.UI.Localization;

public partial class HistoryDialog : ModalView
{
    private sealed record HistoryRow(HistoryEntry Entry)
    {
        public string CreatedText => Entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
        public string Title => Entry.Tags.Title ?? "";
        public string Artist => Entry.Tags.Artist ?? "";
        public string Album => Entry.Tags.Album ?? "";
        public string Serial => Entry.Serial;
    }

    private readonly IHistoryStore? _store;
    private readonly string? _path;
    private readonly Func<HistoryEntry, Task<bool>>? _restore;
    private bool _restoring;

    public HistoryDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public HistoryDialog(IHistoryStore store, string path, Func<HistoryEntry, Task<bool>> restore)
    {
        _store = store;
        _path = path;
        _restore = restore;

        InitializeComponent();
        HookNarrowMode();

        Header.Text = path;
        Loaded += (_, _) => _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (_store is null || _path is null) return;

        var path = _path;
        var entries = await Task.Run(() => _store.GetHistory(path));
        var rows = entries.Select(e => new HistoryRow(e)).ToList();
        HistoryList.ItemsSource = rows;
        if (rows.Count > 0) HistoryList.SelectedItem = rows[0];
        Status.Text = rows.Count == 0
            ? Localizer.T("History.NoRecords")
            : Localizer.F("History.Count", rows.Count);
    }

    private async void OnRestore(object? sender, RoutedEventArgs e)
    {
        if (_restoring) return;
        if (HistoryList.SelectedItem is not HistoryRow row)
        {
            Status.Text = Localizer.T("History.SelectRecord");
            return;
        }

        if (_restore is null) return;
        _restoring = true;
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            var ok = await _restore(row.Entry);
            Status.Text = Localizer.T(ok ? "History.Restored" : "History.RestoreFailed");
        }
        finally
        {
            _restoring = false;
            if (sender is Button restoreButton) restoreButton.IsEnabled = true;
        }
    }

    private async void OnClear(object? sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        await Task.Run(_store.ClearAll);
        await ReloadAsync();
        Status.Text = Localizer.T("History.Cleared");
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
