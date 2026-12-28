namespace Melotag.UI.Controls;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

/// <summary>
/// 界面图标：所有 Icons.axaml 里的几何都画在统一的 24×24 网格上。
/// 不用 Shape/Path 的 Stretch（它按各自几何包围盒缩放，会让不同图标大小和垂直位置不一致），
/// 而是固定把 24×24 视口等比缩放并居中绘制；描边粗细保持样式里指定的最终像素值。
/// </summary>
public sealed class IconGlyph : Control
{
    private const double ViewBoxSize = 24;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<IconGlyph, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<IconGlyph, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<IconGlyph, double>(nameof(StrokeThickness), 1d);

    public static readonly StyledProperty<PenLineCap> StrokeLineCapProperty =
        AvaloniaProperty.Register<IconGlyph, PenLineCap>(nameof(StrokeLineCap));

    public static readonly StyledProperty<PenLineJoin> StrokeJoinProperty =
        AvaloniaProperty.Register<IconGlyph, PenLineJoin>(nameof(StrokeJoin));

    public static readonly StyledProperty<double> StrokeMiterLimitProperty =
        AvaloniaProperty.Register<IconGlyph, double>(nameof(StrokeMiterLimit), 10d);

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<IconGlyph, IBrush?>(nameof(Fill));

    /// <summary>保留给历史 XAML/样式里的 Setter；图标始终按 24×24 视口等比缩放。</summary>
    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<IconGlyph, Stretch>(nameof(Stretch), Stretch.Uniform);

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public PenLineCap StrokeLineCap
    {
        get => GetValue(StrokeLineCapProperty);
        set => SetValue(StrokeLineCapProperty, value);
    }

    public PenLineJoin StrokeJoin
    {
        get => GetValue(StrokeJoinProperty);
        set => SetValue(StrokeJoinProperty, value);
    }

    public double StrokeMiterLimit
    {
        get => GetValue(StrokeMiterLimitProperty);
        set => SetValue(StrokeMiterLimitProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Stretch Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsNaN(Width) ? ViewBoxSize : Width;
        var height = double.IsNaN(Height) ? ViewBoxSize : Height;
        return new Size(width, height);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty ||
            change.Property == StrokeProperty ||
            change.Property == StrokeThicknessProperty ||
            change.Property == StrokeLineCapProperty ||
            change.Property == StrokeJoinProperty ||
            change.Property == StrokeMiterLimitProperty ||
            change.Property == FillProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } geometry) return;

        var width = Bounds.Width;
        var height = Bounds.Height;
        var size = Math.Min(width, height);
        if (size <= 0) return;

        var scale = size / ViewBoxSize;
        var offsetX = (width - size) / 2;
        var offsetY = (height - size) / 2;

        using var translation = context.PushTransform(Matrix.CreateTranslation(offsetX, offsetY));
        using var scaling = context.PushTransform(Matrix.CreateScale(scale, scale));

        IPen? pen = null;
        if (Stroke is { } stroke)
        {
            // 描边粗细按最终像素保持，避免图标在 30px 容器里线条跟着变粗。
            var thickness = StrokeThickness / scale;
            pen = new Pen(stroke, thickness, null, StrokeLineCap, StrokeJoin, StrokeMiterLimit);
        }

        context.DrawGeometry(Fill, pen, geometry);
    }
}
