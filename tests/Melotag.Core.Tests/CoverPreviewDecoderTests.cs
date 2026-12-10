namespace Melotag.Core.Tests;

using Avalonia;
using Melotag.UI.Media;
using SkiaSharp;

public class CoverPreviewDecoderTests
{
    /// <summary>预览位图有尺寸上限，但状态栏读取的必须是编码后的真实尺寸。</summary>
    [Fact]
    public void GetPixelSize_ReturnsEncodedDimensions()
    {
        using var bitmap = new SKBitmap(1200, 800);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);

        var size = CoverPreviewDecoder.GetPixelSize(data.ToArray());

        Assert.Equal(new PixelSize(1200, 800), size);
    }
}
