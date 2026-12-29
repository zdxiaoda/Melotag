namespace Melotag.Branding;

using System.Runtime.InteropServices;
using SkiaSharp;

/// <summary>
/// 生成 Melotag 品牌资源。图形按归一化坐标（0..1）用有向距离场描边，
/// 所以同一份几何可以无损地输出 16px 到 1024px。
/// </summary>
internal static class Program
{
    // 品牌多色渐变：珊瑚粉 → 橙 → 明黄 → 薄荷绿 → 天青 → 紫，与 App.axaml 的 BrandGradientBrush 保持一致。
    private static readonly (double Offset, double R, double G, double B)[] GradientStops =
    [
        (0.00, 0xFF, 0x4D, 0x8D), // #FF4D8D
        (0.20, 0xFF, 0x8A, 0x3D), // #FF8A3D
        (0.42, 0xFF, 0xD9, 0x3D), // #FFD93D
        (0.62, 0x3D, 0xDC, 0x97), // #3DDC97
        (0.82, 0x2E, 0xC5, 0xF5), // #2EC5F5
        (1.00, 0x7B, 0x5C, 0xFF), // #7B5CFF
    ];

    private static int Main(string[] args)
    {
        var mode = args.Length > 0 ? args[0] : "emit";
        var target = args.Length > 1 ? args[1] : ".";

        switch (mode)
        {
            case "sheet":
                RenderSheet(target);
                break;
            case "emit":
                Emit(target);
                break;
            case "msix":
                RenderMsix(target);
                break;
            default:
                Console.Error.WriteLine("用法: Melotag.Branding [emit|sheet|msix] <output-dir>");
                return 1;
        }

        return 0;
    }

    // ---------- 图形定义 ----------

    private enum Variant
    {
        Bars,
        BarsWithHole,
        WaveWithHole,
    }

    private readonly record struct Shape(double R, double G, double B, double A);

    private static Shape RenderPixel(double x, double y, int size, Variant variant)
    {
        // 圆角方块底板
        var tile = Coverage(RoundRect(x, y, 0.5, 0.5, 0.478, 0.478, 0.215), size);

        // 标签孔：直接打穿底板（像行李牌的穿孔）
        if (variant != Variant.Bars)
            tile *= 1 - Coverage(Circle(x, y, 0.226, 0.232, 0.058), size);

        if (tile <= 0) return default;

        var t = Math.Clamp((x * 0.45 + y * 0.55 - 0.09) / 0.82, 0, 1);
        var (gr, gg, gb) = SampleGradient(t);
        var result = new Shape(gr / 255, gg / 255, gb / 255, tile);

        if (variant == Variant.WaveWithHole)
        {
            var wave = Waveform(x, y);
            return wave > 0 ? Over(new Shape(1, 1, 1, wave), result) : result;
        }

        var mark = BarsCoverage(x, y, 0, size);
        return mark > 0 ? Over(new Shape(1, 1, 1, mark), result) : result;
    }

    private static double BarsCoverage(double x, double y, double expand, int size) =>
        Math.Max(
            Math.Max(
                Coverage(RoundRect(x, y, 0.354, 0.575, 0.054 + expand, 0.165 + expand, 0.054 + expand), size),
                Coverage(RoundRect(x, y, 0.525, 0.575, 0.054 + expand, 0.275 + expand, 0.054 + expand), size)),
            Coverage(RoundRect(x, y, 0.696, 0.575, 0.054 + expand, 0.208 + expand, 0.054 + expand), size));

    private static (double R, double G, double B) SampleGradient(double t)
    {
        t = Math.Clamp(t, 0, 1);
        for (var i = 0; i < GradientStops.Length - 1; i++)
        {
            var a = GradientStops[i];
            var b = GradientStops[i + 1];
            if (t > b.Offset) continue;

            var k = (t - a.Offset) / (b.Offset - a.Offset);
            return (
                a.R + (b.R - a.R) * k,
                a.G + (b.G - a.G) * k,
                a.B + (b.B - a.B) * k);
        }

        var last = GradientStops[^1];
        return (last.R, last.G, last.B);
    }

    private static double Waveform(double x, double y)
    {
        double[] xs = [0.238, 0.322, 0.386, 0.452, 0.518, 0.588, 0.654, 0.739];
        double[] ys = [0.575, 0.575, 0.452, 0.668, 0.408, 0.622, 0.5, 0.5];
        var best = double.MaxValue;
        for (var i = 0; i < xs.Length - 1; i++)
            best = Math.Min(best, Segment(x, y, xs[i], ys[i], xs[i + 1], ys[i + 1]));
        return best <= 0.036 ? 1 : 0;
    }

    private static double Segment(double px, double py, double ax, double ay, double bx, double by)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var len2 = dx * dx + dy * dy;
        var t = len2 <= 1e-12 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1);
        var cx = ax + dx * t;
        var cy = ay + dy * t;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy)) - 0.036;
    }

    /// <summary>有向距离场 → 覆盖度；sdf 以归一化单位表示，乘尺寸换算成像素。</summary>
    private static double Coverage(double sdf, int size) =>
        Math.Clamp(0.5 - sdf * size, 0, 1);

    private static double Circle(double x, double y, double cx, double cy, double r)
    {
        var dx = x - cx;
        var dy = y - cy;
        return Math.Sqrt(dx * dx + dy * dy) - r;
    }

    private static double RoundRect(double px, double py, double cx, double cy, double hw, double hh, double r)
    {
        var qx = Math.Abs(px - cx) - (hw - r);
        var qy = Math.Abs(py - cy) - (hh - r);
        var ax = Math.Max(qx, 0);
        var ay = Math.Max(qy, 0);
        return Math.Sqrt(ax * ax + ay * ay) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    private static Shape Over(Shape src, Shape dst)
    {
        var a = src.A + dst.A * (1 - src.A);
        if (a <= 0) return default;
        return new Shape(
            (src.R * src.A + dst.R * dst.A * (1 - src.A)) / a,
            (src.G * src.A + dst.G * dst.A * (1 - src.A)) / a,
            (src.B * src.A + dst.B * dst.A * (1 - src.A)) / a,
            a);
    }

    // ---------- 渲染 ----------

    private static SKBitmap Render(int size, Variant variant)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        var pixels = new byte[size * size * 4];
        const int samples = 3;
        var offsets = new double[samples];

        for (var i = 0; i < samples; i++)
            offsets[i] = (i + 0.5) / samples;

        for (var py = 0; py < size; py++)
        {
            for (var px = 0; px < size; px++)
            {
                double r = 0, g = 0, b = 0, a = 0;
                foreach (var oy in offsets)
                {
                    foreach (var ox in offsets)
                    {
                        var s = RenderPixel((px + ox) / size, (py + oy) / size, size, variant);
                        r += s.R * s.A;
                        g += s.G * s.A;
                        b += s.B * s.A;
                        a += s.A;
                    }
                }

                var n = samples * samples;
                var alpha = a / n;
                var index = (py * size + px) * 4;
                if (alpha <= 0)
                {
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = pixels[index + 3] = 0;
                    continue;
                }

                pixels[index] = (byte)Math.Clamp(r / a * 255, 0, 255);
                pixels[index + 1] = (byte)Math.Clamp(g / a * 255, 0, 255);
                pixels[index + 2] = (byte)Math.Clamp(b / a * 255, 0, 255);
                pixels[index + 3] = (byte)(alpha * 255);
            }
        }

        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        return bitmap;
    }

    /// <summary>
    /// Android 12 启动画面图标：288dp 画布只显示中心 192dp 圆形区域。
    /// 圆角牌最远点距中心约为自身边长的 0.587，160dp 图形放在 288dp 画布内不会裁切。
    /// </summary>
    private static SKBitmap RenderSplashIcon(int size)
    {
        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            const double logoFraction = 160.0 / 288.0;
            var logoSize = Math.Max(1, (int)Math.Round(size * logoFraction));
            using var logo = Render(logoSize, Variant.BarsWithHole);
            using var image = SKImage.FromBitmap(logo);
            canvas.DrawImage(image, (size - logoSize) / 2f, (size - logoSize) / 2f,
                SKSamplingOptions.Default, null);
            canvas.Flush();
        }

        return bitmap;
    }

    private static byte[] EncodePng(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void RenderSheet(string directory)
    {
        Directory.CreateDirectory(directory);
        var variants = new[]
        {
            (Variant.Bars, "a-bars"),
            (Variant.BarsWithHole, "b-hole"),
            (Variant.WaveWithHole, "c-wave"),
        };

        const int cell = 240;
        const int gap = 28;
        const int small = 32;
        var width = gap + variants.Length * (cell + gap);
        var height = gap + cell + 24 + small + 24 + 16 + gap;

        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(246, 246, 248));

        for (var i = 0; i < variants.Length; i++)
        {
            var x = gap + i * (cell + gap);
            using (var big = Render(cell, variants[i].Item1))
            using (var image = SKImage.FromBitmap(big))
                canvas.DrawImage(image, x, gap, SKSamplingOptions.Default, null);

            using (var smallImage = Render(small, variants[i].Item1))
            using (var image = SKImage.FromBitmap(smallImage))
                canvas.DrawImage(image, x, gap + cell + 24, SKSamplingOptions.Default, null);

            using (var tiny = Render(16, variants[i].Item1))
            using (var image = SKImage.FromBitmap(tiny))
                canvas.DrawImage(image, x + small + 12, gap + cell + 24 + 8, SKSamplingOptions.Default, null);
        }

        canvas.Flush();
        using var snapshot = surface.Snapshot();
        var path = Path.Combine(directory, "variants.png");
        using (var data = snapshot.Encode(SKEncodedImageFormat.Png, 100))
        using (var stream = File.Create(path))
            data.SaveTo(stream);

        Console.WriteLine(path);
    }

    // ---------- 输出 ----------

    private static void Emit(string root)
    {
        const Variant variant = Variant.BarsWithHole;
        var uiAssets = Path.Combine(root, "src", "Melotag.UI", "Assets");
        var docs = Path.Combine(root, "docs", "branding");
        Directory.CreateDirectory(uiAssets);
        Directory.CreateDirectory(docs);

        using (var logo = Render(512, variant))
            File.WriteAllBytes(Path.Combine(docs, "melotag-logo.png"), EncodePng(logo));

        using (var logo = Render(256, variant))
        {
            var png = EncodePng(logo);
            File.WriteAllBytes(Path.Combine(uiAssets, "melotag-logo.png"), png);

            // Android 启动图标与桌面 LOGO 保持同一版本。
            var android = Path.Combine(root, "src", "Melotag.Android");
            if (Directory.Exists(android))
            {
                File.WriteAllBytes(Path.Combine(android, "Icon.png"), png);

                // Android 12+ 启动画面图标按 288dp 画布绘制、只显示中心 192dp 圆形安全区；
                // 按 xxxhdpi（4x）输出，圆角牌完整落在安全圆内。
                var splashDir = Path.Combine(android, "Resources", "drawable-xxxhdpi");
                Directory.CreateDirectory(splashDir);
                using var splash = RenderSplashIcon(1152);
                File.WriteAllBytes(Path.Combine(splashDir, "splash_icon.png"), EncodePng(splash));
            }
        }

        // 系统托盘图标：只在窗口隐藏时显示，按 32px 渲染即可（高分屏由系统缩放）。
        using (var tray = Render(32, variant))
            File.WriteAllBytes(Path.Combine(uiAssets, "melotag-tray.png"), EncodePng(tray));

        int[] icoSizes = [16, 24, 32, 48, 64, 128, 256];
        var frames = new List<(int Size, byte[] Png)>();
        foreach (var size in icoSizes)
        {
            using var image = Render(size, variant);
            frames.Add((size, EncodePng(image)));
        }

        File.WriteAllBytes(Path.Combine(uiAssets, "Melotag.ico"), BuildIco(frames));
        Console.WriteLine($"logo + ico written to {uiAssets}");
        Console.WriteLine($"pinup written to {docs}");
    }

    private static void RenderMsix(string directory)
    {
        const Variant variant = Variant.BarsWithHole;
        Directory.CreateDirectory(directory);

        (int Size, string Name)[] squares =
        [
            (44, "Square44x44Logo.png"),
            (50, "StoreLogo.png"),
            (71, "Square71x71Logo.png"),
            (150, "Square150x150Logo.png"),
            (310, "Square310x310Logo.png"),
        ];

        foreach (var (size, name) in squares)
        {
            using var bitmap = Render(size, variant);
            File.WriteAllBytes(Path.Combine(directory, name), EncodePng(bitmap));
        }

        using (var surface = SKSurface.Create(new SKImageInfo(310, 150)))
        {
            using (var paint = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(310, 150),
                    GradientStops.Select(s => new SKColor((byte)s.R, (byte)s.G, (byte)s.B)).ToArray(),
                    GradientStops.Select(s => (float)s.Offset).ToArray(),
                    SKShaderTileMode.Clamp),
            })
            {
                surface.Canvas.DrawRect(new SKRect(0, 0, 310, 150), paint);
            }

            using var logo = Render(150, variant);
            using var image = SKImage.FromBitmap(logo);
            surface.Canvas.DrawImage(image, (310 - 150) / 2f, 0, SKSamplingOptions.Default, null);
            surface.Canvas.Flush();
            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(Path.Combine(directory, "Wide310x150Logo.png"));
            data.SaveTo(stream);
        }

        Console.WriteLine($"MSIX assets written to {directory}");
    }

    private static byte[] BuildIco(IReadOnlyList<(int Size, byte[] Png)> frames)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);

        writer.Write((ushort)0);              // reserved
        writer.Write((ushort)1);              // type: icon
        writer.Write((ushort)frames.Count);   // image count

        var offset = 6 + frames.Count * 16;
        foreach (var (size, png) in frames)
        {
            writer.Write((byte)(size >= 256 ? 0 : size)); // width
            writer.Write((byte)(size >= 256 ? 0 : size)); // height
            writer.Write((byte)0);            // palette
            writer.Write((byte)0);            // reserved
            writer.Write((ushort)1);          // color planes
            writer.Write((ushort)32);         // bits per pixel
            writer.Write(png.Length);
            writer.Write(offset);
            offset += png.Length;
        }

        foreach (var (_, png) in frames)
            writer.Write(png);

        writer.Flush();
        return output.ToArray();
    }
}
