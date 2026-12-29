namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.UI.Localization;

public enum ExitChoice
{
    Cancel,
    SaveAndExit,
    ExitWithoutSave,
}

/// <summary>退出前的未保存确认：保存并退出 / 不保存退出 / 取消。</summary>
public partial class ExitConfirmDialog : ModalView
{
    public ExitConfirmDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    protected override void OnNarrowChanged(bool narrow)
    {
        // 窄屏也保持三个操作横向排布；列宽均分并在样式里收紧内边距，
        // 较长语言文案由按钮内 TextBlock 自动换行。
        ButtonsGrid.RowDefinitions = new RowDefinitions("Auto");
        if (narrow)
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*,*,*");
            ButtonsGrid.ColumnSpacing = 6;
            Grid.SetColumn(CancelButton, 0);
            Grid.SetColumn(WithoutSaveButton, 1);
            Grid.SetColumn(SaveButton, 2);
        }
        else
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto");
            ButtonsGrid.ColumnSpacing = 8;
            Grid.SetColumn(CancelButton, 1);
            Grid.SetColumn(WithoutSaveButton, 2);
            Grid.SetColumn(SaveButton, 3);
        }

        Grid.SetRow(CancelButton, 0);
        Grid.SetRow(WithoutSaveButton, 0);
        Grid.SetRow(SaveButton, 0);
    }

    public ExitConfirmDialog(int unsavedCount) : this()
    {
        MessageText.Text = Localizer.F("Exit.UnsavedMessage", unsavedCount);
    }

    private void OnSaveAndExit(object? sender, RoutedEventArgs e) => Close(ExitChoice.SaveAndExit);

    private void OnExitWithoutSave(object? sender, RoutedEventArgs e) => Close(ExitChoice.ExitWithoutSave);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(ExitChoice.Cancel);
}
