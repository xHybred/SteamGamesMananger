using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Sgm.Core.Artwork;

public static class IcoWriter
{
    private const int Size = 256;
    private const int HeaderSize = 6 + 16;

    public static byte[] Encode(Bitmap source)
    {
        var png = EncodePng(source, Size);
        var ico = new byte[HeaderSize + png.Length];
        ico[2] = 1;                                                       // type: icon
        ico[4] = 1;                                                       // image count; width and height stay 0 for 256
        ico[10] = 1;                                                      // planes
        ico[12] = 32;                                                     // bits per pixel
        BitConverter.TryWriteBytes(ico.AsSpan(14), png.Length);
        BitConverter.TryWriteBytes(ico.AsSpan(18), HeaderSize);
        png.CopyTo(ico, HeaderSize);
        return ico;
    }

    private static byte[] EncodePng(Bitmap source, int size)
    {
        using var resized = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(source, 0, 0, size, size);
        }
        using var ms = new MemoryStream();
        resized.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
