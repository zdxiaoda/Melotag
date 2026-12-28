namespace Melotag.UI.Dialogs;

using Avalonia.Interactivity;

/// <summary>通用确认对话框：Confirm / Cancel，返回 true / false。</summary>
public partial class ConfirmDialog : ModalView
{
    public ConfirmDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public ConfirmDialog(string title, string message, string confirmLabel) : this()
    {
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmLabel;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
