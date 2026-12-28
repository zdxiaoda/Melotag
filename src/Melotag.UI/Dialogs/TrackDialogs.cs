namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Melotag.Core.Models;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

/// <summary>桌面与移动端共用的对话框流程，避免两个 Shell 各写一份。</summary>
public static class TrackDialogs
{
    /// <summary>有批量流程占用写入门闩时给出提示并拒绝打开会改动行的模态流程。</summary>
    private static bool RejectWhenBusy(MainWindowViewModel vm)
    {
        if (!vm.IsBusy) return false;

        vm.StatusText = Localizer.T("Status.Busy");
        return true;
    }

    public static async Task ShowBatchEditAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.EmptyList");
            return;
        }

        if (RejectWhenBusy(vm)) return;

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

        if (RejectWhenBusy(vm)) return;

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
        if (RejectWhenBusy(vm)) return;

        IReadOnlyList<MojibakeItemViewModel> items;
        try
        {
            vm.StatusText = Localizer.T("Status.MojibakeScanning");
            items = await vm.ScanMojibakeAsync(rows);
        }
        catch (Exception ex)
        {
            vm.StatusText = Localizer.F("Status.MojibakeScanFailed", ex.Message);
            return;
        }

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

        if (RejectWhenBusy(vm)) return;

        var dialog = new AutoMatchDialog(vm.Settings, vm.Search.Sources, rows.Count);
        if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.AutoMatch"), 860, 720) is not true ||
            dialog.Options is not { } options)
            return;

        vm.Settings.Search.AutoApplyThreshold = options.Threshold;
        vm.SaveSettings();

        var runTask = vm.AutoMatchAsync(rows, options);
        var backgrounded = false;
        if (vm.Progress.IsActive)
        {
            var result = await ShowProgressDialogAsync(owner, vm);
            if (vm.Progress.IsActive && result is not ProgressDialogResult.Completed)
            {
                backgrounded = true;
                NotifyMovedToBackground(vm);
            }
        }

        await runTask;

        // 有低置信度候选时直接把确认队列弹出来，避免用户只看到状态栏「待确认」却不知道去哪确认。
        // 已转入后台的任务不强行打断用户，完成时发系统通知，待确认项可稍后从状态栏打开。
        if (!backgrounded && vm.HasReviewQueue)
            await ShowMatchReviewAsync(owner, vm);
    }

    /// <summary>从状态栏进度胶囊重新打开前台进度弹窗。</summary>
    public static async Task ShowProgressAsync(TopLevel? owner, MainWindowViewModel vm)
    {
        if (!vm.Progress.IsActive) return;

        var result = await ShowProgressDialogAsync(owner, vm);
        if (vm.Progress.IsActive && result is not ProgressDialogResult.Completed)
            NotifyMovedToBackground(vm);
    }

    private static async Task<object?> ShowProgressDialogAsync(TopLevel? owner, MainWindowViewModel vm)
    {
        if (!vm.Progress.IsActive || vm.Progress.IsDialogOpen) return ProgressDialogResult.Completed;

        vm.Progress.IsDialogOpen = true;
        var dialog = new ProgressDialog(vm.Progress);
        try
        {
            return await ModalHost.ShowAsync(owner, dialog, vm.Progress.Title, 580, 400);
        }
        finally
        {
            if (vm.Progress.IsActive)
                vm.Progress.IsDialogOpen = false;
        }
    }

    private static void NotifyMovedToBackground(MainWindowViewModel vm) =>
        vm.Notify(
            Localizer.T("Notify.AutoMatchBackgroundedTitle"),
            Localizer.T("Notify.AutoMatchBackgroundedMessage"),
            PlatformNotificationSeverity.Info);

    /// <summary>打开低置信度候选的确认队列。</summary>
    public static async Task ShowMatchReviewAsync(TopLevel? owner, MainWindowViewModel vm)
    {
        if (RejectWhenBusy(vm)) return;

        await ModalHost.ShowAsync(owner, new MatchReviewDialog(vm), Localizer.T("Dialog.MatchReview"), 900, 680);
    }

    /// <summary>专辑匹配：按目录分组挑发行版，把曲目映射回文件后整组写回。</summary>
    public static async Task ShowAlbumMatchAsync(
        TopLevel? owner, MainWindowViewModel vm, IReadOnlyList<TrackRowViewModel> rows)
    {
        var editable = rows
            .Where(r => r.Status is not (TrackStatus.Failed or TrackStatus.Skipped))
            .ToList();
        if (editable.Count == 0)
        {
            vm.StatusText = Localizer.T("Status.NoMatchFiles");
            return;
        }

        if (RejectWhenBusy(vm)) return;

        var dialog = new AlbumMatchDialog(vm, editable);
        await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.AlbumMatch"), 920, 720);
    }

    /// <summary>全部保存：开启「保存前预览」时先列出差异字段，勾选后只保存勾选行；关闭预览则不保存。</summary>
    public static async Task SaveAllWithPreviewAsync(TopLevel? owner, MainWindowViewModel vm)
    {
        if (RejectWhenBusy(vm)) return;

        if (vm.Settings.Writing.PreviewBeforeSave && vm.HasUnsavedChanges)
        {
            var dialog = new SavePreviewDialog(vm.UnsavedRows);
            if (await ModalHost.ShowAsync(owner, dialog, Localizer.T("Dialog.SavePreview"), 760, 620) is not true) return;

            var selected = dialog.SelectedRows;
            if (selected.Count > 0) await vm.SaveSelectedRowsAsync(selected);
            return;
        }

        await vm.SaveAllAsync();
    }
}
