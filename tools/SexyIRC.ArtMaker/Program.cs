using System.Globalization;
using SexyIRC.ArtMaker;
using SkiaSharp;

// Artwork helpers for the app icon and the README images (no ImageMagick/Pillow needed):
//   ico <source.png> <out.ico>                       16, 32, 48 and 256 px PNG-embedded Windows icon
//   png <source.png> <out.png> <size>                square resize
//   tile <source.png> <out.png> <size> <x> <y> <side> <radius> <padding>
//                                                    crops the square tile at x,y (side, corner radius in source
//                                                    px) to a <size> px image with transparent corners, the tile
//                                                    inset by <padding> px on each side
//   svgtext <font.ttf> <size> <x> <y> <text>         SVG path data of the text set in that font (baseline at x,y),
//                                                    so the README SVGs render the same without the font installed

static SKBitmap Resize(SKBitmap source, int size)
{
    var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    using var canvas = new SKCanvas(target);
    using var image = SKImage.FromBitmap(source);
    using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
    canvas.DrawImage(image, new SKRect(0, 0, size, size), paint);
    return target;
}

static byte[] EncodePng(SKBitmap bitmap)
{
    using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

switch (args)
{
    case ["ico", var source, var output]:
    {
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException($"cannot read {source}");
        var images = new List<(int, byte[])>();
        foreach (int size in new[] { 16, 32, 48, 256 })
        {
            using var scaled = Resize(bitmap, size);
            images.Add((size, EncodePng(scaled)));
        }
        using (var stream = File.Create(output)) IcoEncoder.Encode(stream, images);
        Console.WriteLine($"{output}: {images.Count} images");
        return 0;
    }
    case ["png", var source, var output, var sizeText]:
    {
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException($"cannot read {source}");
        using var scaled = Resize(bitmap, int.Parse(sizeText, CultureInfo.InvariantCulture));
        File.WriteAllBytes(output, EncodePng(scaled));
        return 0;
    }
    case ["tile", var source, var output, var sizeText, var xText, var yText, var sideText, var radiusText, var padText]:
    {
        float F(string t) => float.Parse(t, CultureInfo.InvariantCulture);
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException($"cannot read {source}");
        int size = int.Parse(sizeText, CultureInfo.InvariantCulture);
        float pad = F(padText), side = F(sideText);
        var dest = new SKRect(pad, pad, size - pad, size - pad);
        float radius = F(radiusText) * dest.Width / side;
        using var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(bitmap))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
        {
            canvas.Clear(SKColors.Transparent);
            using var clip = new SKRoundRect(dest, radius);
            canvas.ClipRoundRect(clip, SKClipOperation.Intersect, antialias: true);
            canvas.DrawImage(image, new SKRect(F(xText), F(yText), F(xText) + side, F(yText) + side), dest, paint);
        }
        File.WriteAllBytes(output, EncodePng(target));
        return 0;
    }
    case ["svgtext", var fontFile, var sizeText, var xText, var yText, var text]:
    {
        using var typeface = SKTypeface.FromFile(fontFile) ?? throw new InvalidDataException($"cannot read {fontFile}");
        using var paint = new SKPaint { Typeface = typeface, TextSize = float.Parse(sizeText, CultureInfo.InvariantCulture), IsAntialias = true };
        float x = float.Parse(xText, CultureInfo.InvariantCulture), y = float.Parse(yText, CultureInfo.InvariantCulture);
        using var path = paint.GetTextPath(text, x, y);
        Console.WriteLine(path.ToSvgPathData());
        Console.Error.WriteLine($"advance {paint.MeasureText(text).ToString(CultureInfo.InvariantCulture)}");
        return 0;
    }
    default:
        Console.Error.WriteLine("usage: ico <source.png> <out.ico> | png <source.png> <out.png> <size> | tile <source.png> <out.png> <size> <x> <y> <side> <radius> <padding> | svgtext <font.ttf> <size> <x> <y> <text>");
        return 2;
}
