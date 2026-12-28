namespace Melotag.UI.Dialogs;

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Melotag.UI.ViewModels;

public enum ProgressDialogResult
{
    Completed,
    Background,
}

/// <summary>批量匹配/抓取的前台进度弹窗。关闭或点「后台运行」不会取消任务，只收起窗口。</summary>
public partial class ProgressDialog : ModalView
{
    private OperationProgressViewModel? _progress;

    public ProgressDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public ProgressDialog(OperationProgressViewModel progress) : this()
    {
        _progress = progress;
        DataContext = progress;
        progress.PropertyChanged += OnProgressChanged;
        AttachedToVisualTree += OnAttached;
    }

    protected override void OnNarrowChanged(bool narrow)
    {
        if (narrow)
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*");
            ButtonsGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
            ButtonsGrid.RowSpacing = 8;
            Grid.SetColumn(CancelButton, 0);
            Grid.SetRow(CancelButton, 0);
            Grid.SetColumn(BackgroundButton, 0);
            Grid.SetRow(BackgroundButton, 1);
        }
        else
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
            ButtonsGrid.RowDefinitions = new RowDefinitions("Auto");
            ButtonsGrid.RowSpacing = 0;
            Grid.SetColumn(CancelButton, 1);
            Grid.SetRow(CancelButton, 0);
            Grid.SetColumn(BackgroundButton, 2);
            Grid.SetRow(BackgroundButton, 0);
        }
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_progress is { IsActive: false })
            Dispatcher.UIThread.Post(() => Close(ProgressDialogResult.Completed));
    }

    private void OnProgressChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OperationProgressViewModel.IsActive) &&
            _progress is { IsActive: false })
            Close(ProgressDialogResult.Completed);
    }

    private void OnBackground(object? sender, RoutedEventArgs e) => Close(ProgressDialogResult.Background);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        AttachedToVisualTree -= OnAttached;
        if (_progress is not null)
        {
            _progress.PropertyChanged -= OnProgressChanged;
            _progress = null;
        }
        base.OnDetachedFromVisualTree(e);
    }
}
