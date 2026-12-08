namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Melotag.UI.Localization;
using Melotag.UI.ViewModels;

/// <summary>桌面与移动端共用的对话框流程，避免两个 Shell 各写一份。</summary>
public static class TrackDialogs
{
    public static async Task ShowBatchEditAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.EmptyList");
            return;
        }

        var dialog = new BatchEditDialog(rows);
        if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.BatchEdit"), 780, 640) is not true ||
            dialog.Operation is not { } operation)
            return;

        vm.ApplyBatchEdit(rows, operation);
    }

    public static async Task ShowHealthAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.EmptyList");
            return;
        }

        var dialog = new HealthDialog(vm, rows);
        if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.Health"), 900, 680) is not true) return;

        if (dialog.OpenMojibake)
        {
            await ShowMojibakeAsync(owner, vm, rows);
            return;
        }

        if (dialog.AutoMatchRows is { Count: > 0 } autoRows)
            await ShowAutoMatchAsync(owner, vm, autoRows);
    }

    public static async Task ShowMojibakeAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        var items = vm.ScanMojibake(rows);
        if (items.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.NoMojibake");
            return;
        }

        var dialog = new MojibakeDialog(items);
        if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.Mojibake"), 900, 640) is not true) return;

        if (dialog.Edits.Count > 0)
            vm.ApplyFieldEdits(dialog.Edits);
    }

    public static async Task ShowAutoMatchAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.NoMatchFiles");
            return;
        }

        var dialog = new AutoMatchDialog(vm.Settings, vm.Search.Sources, rows.Count);
        if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.AutoMatch"), 860, 720) is true &&
            dialog.Options is { } options)
            await vm.AutoMatchAsync(rows, options);
    }
}
