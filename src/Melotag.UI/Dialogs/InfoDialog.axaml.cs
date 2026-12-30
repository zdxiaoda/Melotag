namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;

/// <summary>通用信息浮层：关于、提示等只需要一段内容的场景。</summary>
public partial class InfoDialog : ModalView
{
    public InfoDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public InfoDialog(string title, Control content)
    {
        InitializeComponent();
        HookNarrowMode();
        TitleText.Text = title;
        Body.Content = content;
    }

    public Control? FooterAction
    {
        get => FooterActionHost.Content as Control;
        set
        {
            FooterActionHost.Content = value;
            FooterActionHost.IsVisible = value is not null;
            if (value is null)
            {
                if (!CloseButton.Classes.Contains("accent")) CloseButton.Classes.Add("accent");
            }
            else
            {
                CloseButton.Classes.Remove("accent");
            }
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(true);
}
