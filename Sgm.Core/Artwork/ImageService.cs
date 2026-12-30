using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Sgm.Core.Artwork;

/// <summary>
/// Image loading, resizing, compositing and saving (System.Drawing) for the
/// artwork pipeline.
/// </summary>
public static class ImageService
{
    public static readonly Size GridSize = new(600, 900);
    public static readonly Size HeroSize = new(1920, 620);
    public static readonly Size WideSize = new(920, 430);
    public const int IconSize = 256;

    private const long JpegQuality = 90;
    private const int MaxLogoWidth = 1024;

    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static byte[]? Read(string source)
    {
        try
        {
            return File.Exists(source) ? File.ReadAllBytes(source) : WebClient.Get(source);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Load an image from a URL or a local file path (store caches).</summary>
    public static Bitmap? Download(string source) => Read(source) is { } bytes ? Decode(bytes) : null;

    public static Bitmap? Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0]))
            return DecodeWithWic(bytes); // GDI+ can't read PNG-compressed icons
        try
        {
            // The bitmap reads from the stream for as long as it lives.
            return new Bitmap(new MemoryStream(bytes));
        }
        catch (ArgumentException)
        {
            return DecodeWithWic(bytes);
        }
    }

    private static Bitmap? DecodeWithWic(byte[] bytes)
    {
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth)!;
            var source = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var output = new Bitmap(source.PixelWidth, source.PixelHeight, PixelFormat.Format32bppArgb);
            var data = output.LockBits(new Rectangle(Point.Empty, output.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            source.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * data.Height, data.Stride);
            output.UnlockBits(data);
            return output;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException
                                       or ArgumentException or COMException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    public static byte[]? Encode(string kind, byte[] source)
    {
        using var img = Decode(source);
        if (img == null)
            return null;
        if (kind is ArtKinds.Cover or ArtKinds.Hero or ArtKinds.Wide
            && img.RawFormat.Equals(ImageFormat.Jpeg) && img.Size == SizeOf(kind))
            return source;
        return Encode(kind, img);
    }

    public static byte[]? Encode(string kind, Bitmap img)
    {
        try
        {
            switch (kind)
            {
                case ArtKinds.Logo:
                    using (var trimmed = TrimTransparent(img))
                        return EncodePng(trimmed);
                case ArtKinds.Icon:
                    using (var square = CoverResize(img, new Size(IconSize, IconSize)))
                        return IcoWriter.Encode(square);
                default:
                    using (var resized = CoverResize(img, SizeOf(kind)))
                        return EncodeJpg(resized);
            }
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException)
        {
            return null;
        }
    }

    private static Size SizeOf(string kind) => kind switch
    {
        ArtKinds.Cover => GridSize,
        ArtKinds.Hero => HeroSize,
        ArtKinds.Wide => WideSize,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Kind has no fixed size"),
    };

    /// <summary>Center-crop to the target aspect ratio, then high-quality resize.</summary>
    public static Bitmap CoverResize(Bitmap img, Size size)
    {
        var scale = Math.Max((double)size.Width / img.Width, (double)size.Height / img.Height);
        var scaledW = (int)Math.Round(img.Width * scale);
        var scaledH = (int)Math.Round(img.Height * scale);
        var x = Math.Max(0, (scaledW - size.Width) / 2);
        var y = Math.Max(0, (scaledH - size.Height) / 2);

        var output = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(output);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        // Without mirroring, the filter blends the outermost pixels with transparency.
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(img, new Rectangle(-x, -y, scaledW, scaledH), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, edges);
        return output;
    }

    public static byte[] EncodeJpg(Bitmap img, long quality = JpegQuality)
    {
        using var flat = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat))
        {
            g.Clear(Color.Black);
            g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
        }
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        using var ms = new MemoryStream();
        flat.Save(ms, JpegCodec, parameters);
        return ms.ToArray();
    }

    private static byte[] EncodePng(Bitmap img)
    {
        using var ms = new MemoryStream();
        if (img.Width > MaxLogoWidth)
        {
            using var resized = CoverResize(img,
                new Size(MaxLogoWidth, Math.Max(1, (int)Math.Round((double)img.Height * MaxLogoWidth / img.Width))));
            resized.Save(ms, ImageFormat.Png);
        }
        else
        {
            img.Save(ms, ImageFormat.Png);
        }
        return ms.ToArray();
    }

    /// <summary>Crop a logo to its visible pixels so padding never pushes the mark off-center.</summary>
    public static Bitmap TrimTransparent(Bitmap img)
    {
        var all = new Rectangle(Point.Empty, img.Size);
        var bounds = VisibleBounds(img);
        return img.Clone(bounds.IsEmpty ? all : bounds, PixelFormat.Format32bppArgb);
    }

    private static Rectangle VisibleBounds(Bitmap img)
    {
        var data = img.LockBits(new Rectangle(Point.Empty, img.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[img.Width];
            int left = img.Width, top = -1, right = -1, bottom = -1;
            for (var y = 0; y < img.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                // The top byte of each ARGB value is its alpha.
                var first = Array.FindIndex(row, p => (p & unchecked((int)0xFF000000)) != 0);
                if (first < 0)
                    continue;
                left = Math.Min(left, first);
                right = Math.Max(right, Array.FindLastIndex(row, p => (p & unchecked((int)0xFF000000)) != 0));
                if (top < 0)
                    top = y;
                bottom = y;
            }
            return bottom < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }
        finally
        {
            img.UnlockBits(data);
        }
    }

    /// <summary>Center-crop to a square so icons never come out stretched.</summary>
    public static Bitmap SquareCrop(Bitmap img)
    {
        var side = Math.Min(img.Width, img.Height);
        var x = (img.Width - side) / 2;
        var y = (img.Height - side) / 2;
        var square = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(square);
        g.DrawImage(img, new Rectangle(0, 0, side, side), new Rectangle(x, y, side, side), GraphicsUnit.Pixel);
        return square;
    }

    /// <summary>Square logo centered over a dimmed, blurred splash (or a flat dark field).</summary>
    public static Bitmap ComposeSquareCover(Bitmap square, Bitmap? backdrop, Size size)
    {
        var baseImg = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(baseImg))
        {
            if (backdrop != null)
            {
                using var resized = CoverResize(backdrop, size);
                using var blurred = GaussianBlur(resized, 14);
                g.DrawImage(blurred, 0, 0);
                using var dim = new SolidBrush(Color.FromArgb(128, 0, 0, 0));
                g.FillRectangle(dim, 0, 0, size.Width, size.Height);
            }
            else
            {
                g.Clear(Color.FromArgb(27, 40, 56));
            }

            var side = (int)Math.Round(size.Width * 0.8);
            using var mark = SquareCrop(square);
            using var scaled = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            using (var mg = Graphics.FromImage(scaled))
            {
                mg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                mg.DrawImage(mark, 0, 0, side, side);
            }
            g.DrawImage(scaled, new Point((size.Width - side) / 2, (size.Height - side) / 2));
        }
        return baseImg;
    }

    /// <summary>Approximate a Gaussian blur by compositing progressively smaller, offset copies.</summary>
    public static Bitmap GaussianBlur(Bitmap img, int radius)
    {
        var output = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(output);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // Downscale + upscale is a cheap stand-in for a true Gaussian blur.
        var factor = Math.Max(2, radius / 2);
        var w = Math.Max(1, img.Width / factor);
        var h = Math.Max(1, img.Height / factor);
        using var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var sg = Graphics.FromImage(small))
        {
            sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
            sg.DrawImage(img, 0, 0, w, h);
        }
        g.DrawImage(small, 0, 0, img.Width, img.Height);
        return output;
    }
}
