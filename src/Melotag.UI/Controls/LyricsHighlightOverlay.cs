namespace Melotag.UI.Controls;

using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Melotag.Core.Lyrics;

/// <summary>在歌词编辑器上叠加半透明底色，标出 LRC 时间戳位置。</summary>
public sealed partial class LyricsHighlightOverlay : Control
{
    public static readonly StyledProperty<TextBox?> TargetProperty =
        AvaloniaProperty.Register<LyricsHighlightOverlay, TextBox?>(nameof(Target));

    [GeneratedRegex(LrcDocument.TimeTokenPattern, RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    private TextBox? _hookedEditor;
    private TextPresenter? _presenter;
    private ScrollViewer? _scroller;

    public LyricsHighlightOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public TextBox? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetProperty)
        {
            HookEditor(change.GetOldValue<TextBox?>(), change.GetNewValue<TextBox?>());
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookEditor(null, Target);
        Dispatcher.UIThread.Post(FindVisuals, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        HookEditor(Target, null);
    }

    private void HookEditor(TextBox? oldEditor, TextBox? newEditor)
    {
        if (ReferenceEquals(oldEditor, newEditor)) return;

        if (_hookedEditor is { } previous)
        {
            previous.TextChanged -= OnEditorChanged;
            previous.PropertyChanged -= OnEditorPropertyChanged;
            previous.SizeChanged -= OnEditorSizeChanged;
            previous.AttachedToVisualTree -= OnEditorAttached;
        }

        _hookedEditor = newEditor;
        if (newEditor is not null)
        {
            newEditor.TextChanged += OnEditorChanged;
            newEditor.PropertyChanged += OnEditorPropertyChanged;
            newEditor.SizeChanged += OnEditorSizeChanged;
            newEditor.AttachedToVisualTree += OnEditorAttached;
        }

        FindVisuals();
        InvalidateVisual();
    }

    private void OnEditorAttached(object? sender, VisualTreeAttachmentEventArgs e) =>
        Dispatcher.UIThread.Post(FindVisuals, DispatcherPriority.Loaded);

    private void OnEditorChanged(object? sender, RoutedEventArgs e) => InvalidateVisual();

    private void OnEditorSizeChanged(object? sender, SizeChangedEventArgs e) => InvalidateVisual();

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty ||
            e.Property == TextBox.TextWrappingProperty ||
            e.Property == TextBox.FontSizeProperty ||
            e.Property == TextBox.FontFamilyProperty)
            InvalidateVisual();

        // 模板重套（切换主题等）后 TextPresenter/ScrollViewer 会替换，重新绑定。
        if (_presenter is null || !_presenter.IsAttachedToVisualTree())
            FindVisuals();
    }

    private void FindVisuals()
    {
        if (_scroller is not null)
            _scroller.ScrollChanged -= OnScrollerScrollChanged;
        _scroller = null;
        _presenter = null;

        if (_hookedEditor is not { } editor)
        {
            InvalidateVisual();
            return;
        }

        _presenter = editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        _scroller = editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_scroller is not null)
            _scroller.ScrollChanged += OnScrollerScrollChanged;
        InvalidateVisual();
    }

    private void OnScrollerScrollChanged(object? sender, ScrollChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_presenter is not { Text.Length: > 0 } presenter) return;

        var text = presenter.Text!;
        var layout = presenter.TextLayout;
        var brush = HighlightBrush();
        foreach (Match match in TimestampRegex().Matches(text))
        {
            foreach (var rect in layout.HitTestTextRange(match.Index, match.Length))
            {
                if (presenter.TranslatePoint(rect.TopLeft, this) is not { } origin) continue;
                context.FillRectangle(brush, new Rect(origin, rect.Size));
            }
        }
    }

    private static IBrush HighlightBrush()
    {
        var color = Color.FromArgb(46, 110, 96, 220);
        if (Application.Current?.TryFindResource("SystemAccentColor", out var resource) == true &&
            resource is Color accent)
            color = Color.FromArgb(44, accent.R, accent.G, accent.B);
        return new SolidColorBrush(color);
    }
}
