using System.Globalization;
using SexyIRC.GifMaker;
using SkiaSharp;

// Builds a looping animated GIF from PNG frames (no ffmpeg/ImageMagick needed):
//   gifmaker <out.gif> [--width <px>] [--delay <ms>] <frame.png[=ms]>...
// Frames are scaled to --width (keeping the aspect ratio of the first frame), quantized to their own 256-color
// palette and shown for --delay ms (default 900) unless the frame names its own time with "=ms".

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: gifmaker <out.gif> [--width <px>] [--delay <ms>] <frame.png[=ms]>...");
    return 2;
}

string output = args[0];
int? width = null;
int delay = 900;
var inputs = new List<(string Path, int Delay)>();
for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--width": width = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--delay": delay = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        default:
            int eq = args[i].LastIndexOf('=');
            inputs.Add(eq > 0
                ? (args[i][..eq], int.Parse(args[i][(eq + 1)..], CultureInfo.InvariantCulture))
                : (args[i], delay));
            break;
    }
}

int outWidth = 0, outHeight = 0;
var frames = new List<GifFrame>();
foreach (var (path, ms) in inputs)
{
    using var source = SKBitmap.Decode(path) ?? throw new InvalidDataException($"cannot read {path}");
    if (frames.Count == 0)
    {
        outWidth = width ?? source.Width;
        outHeight = (int)Math.Round(source.Height * (double)outWidth / source.Width);
    }
    var info = new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul);
    using var scaled = new SKBitmap(info);
    using (var canvas = new SKCanvas(scaled))
    using (var image = SKImage.FromBitmap(source))
    using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
    {
        canvas.Clear(SKColors.Black);
        canvas.DrawImage(image, new SKRect(0, 0, outWidth, outHeight), paint);
    }
    var bytes = scaled.GetPixelSpan();
    var pixels = new Rgb[outWidth * outHeight];
    for (int p = 0; p < pixels.Length; p++) pixels[p] = new Rgb(bytes[p * 4], bytes[p * 4 + 1], bytes[p * 4 + 2]);
    frames.Add(GifFrame.FromPixels(pixels, ms));
}

using (var stream = File.Create(output)) GifEncoder.Encode(stream, outWidth, outHeight, frames);
Console.WriteLine($"{output}: {frames.Count} frames, {outWidth}x{outHeight}, {new FileInfo(output).Length / 1024} KB");
return 0;
