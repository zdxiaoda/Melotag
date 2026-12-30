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

    public ConfirmDialog(string title, string message, string confirmLabel, bool destructive = false) : this()
    {
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmLabel;
        if (destructive)
        {
            ConfirmButton.Classes.Add("destructive");
            ConfirmButton.Classes.Remove("accent");
        }
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
