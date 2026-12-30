namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Abstractions;
using Melotag.Core.Models;
using Melotag.UI.Localization;

public sealed record HistoryRow(HistoryEntry Entry)
{
    public string CreatedText => Entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
    public string Title => Entry.Tags.Title ?? "";
    public string Artist => Entry.Tags.Artist ?? "";
    public string Album => Entry.Tags.Album ?? "";
    public string Serial => Entry.Serial;
}

public partial class HistoryDialog : ModalView
{
    private readonly IHistoryStore? _store;
    private readonly string? _path;
    private readonly Func<HistoryEntry, Task<string?>>? _restore;
    private bool _restoring;
    private bool _clearing;

    public HistoryDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public HistoryDialog(IHistoryStore store, string path, Func<HistoryEntry, Task<string?>> restore)
    {
        _store = store;
        _path = path;
        _restore = restore;

        InitializeComponent();
        HookNarrowMode();

        Header.Text = path;
        Loaded += (_, _) => _ = ReloadAsync();
    }

    private async Task<bool> ReloadAsync()
    {
        if (_store is null || _path is null) return false;

        try
        {
            var path = _path;
            var entries = await Task.Run(() => _store.GetHistory(path));
            var rows = entries.Select(e => new HistoryRow(e)).ToList();
            HistoryList.ItemsSource = rows;
            if (rows.Count > 0) HistoryList.SelectedItem = rows[0];
            Status.Text = rows.Count == 0
                ? Localizer.T("History.NoRecords")
                : Localizer.F("History.Count", rows.Count);
            return true;
        }
        catch (Exception ex)
        {
            Status.Text = Localizer.F("History.LoadFailed", ex.Message);
            return false;
        }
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
            var error = await _restore(row.Entry);
            Status.Text = error is null
                ? Localizer.T("History.Restored")
                : Localizer.F("History.RestoreFailed", error);
        }
        finally
        {
            _restoring = false;
            if (sender is Button restoreButton) restoreButton.IsEnabled = true;
        }
    }

    private async void OnClear(object? sender, RoutedEventArgs e)
    {
        if (_store is null || _clearing) return;

        var confirm = new ConfirmDialog(
            Localizer.T("Dialog.ClearHistoryConfirm"),
            Localizer.T("History.ClearConfirmMessage"),
            Localizer.T("Button.ClearAll"),
            destructive: true);
        if (await ModalHost.ShowAsync(TopLevel.GetTopLevel(this), confirm, Localizer.T("Dialog.ClearHistoryConfirm"), 480, 280) is not true)
            return;

        _clearing = true;
        if (sender is Button clearButton) clearButton.IsEnabled = false;
        try
        {
            await Task.Run(_store.ClearAll);
            if (await ReloadAsync())
                Status.Text = Localizer.T("History.Cleared");
        }
        catch (Exception ex)
        {
            Status.Text = Localizer.F("History.ClearFailed", ex.Message);
        }
        finally
        {
            _clearing = false;
            if (sender is Button button) button.IsEnabled = true;
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
