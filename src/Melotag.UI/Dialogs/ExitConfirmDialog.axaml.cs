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
        if (narrow)
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*");
            ButtonsGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            ButtonsGrid.RowSpacing = 8;
            Grid.SetColumn(CancelButton, 0);
            Grid.SetRow(CancelButton, 0);
            Grid.SetColumn(WithoutSaveButton, 0);
            Grid.SetRow(WithoutSaveButton, 1);
            Grid.SetColumn(SaveButton, 0);
            Grid.SetRow(SaveButton, 2);
        }
        else
        {
            ButtonsGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto");
            ButtonsGrid.RowDefinitions = new RowDefinitions("Auto");
            ButtonsGrid.RowSpacing = 0;
            Grid.SetColumn(CancelButton, 1);
            Grid.SetRow(CancelButton, 0);
            Grid.SetColumn(WithoutSaveButton, 2);
            Grid.SetRow(WithoutSaveButton, 0);
            Grid.SetColumn(SaveButton, 3);
            Grid.SetRow(SaveButton, 0);
        }
    }

    public ExitConfirmDialog(int unsavedCount) : this()
    {
        MessageText.Text = Localizer.F("Exit.UnsavedMessage", unsavedCount);
    }

    private void OnSaveAndExit(object? sender, RoutedEventArgs e) => Close(ExitChoice.SaveAndExit);

    private void OnExitWithoutSave(object? sender, RoutedEventArgs e) => Close(ExitChoice.ExitWithoutSave);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(ExitChoice.Cancel);
}
